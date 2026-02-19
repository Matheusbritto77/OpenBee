using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OpenBee.Agent.Configuration;
using OpenBee.Agent.Models;

namespace OpenBee.Agent.Services;

public sealed class OpenAiToolAgentClient
{
    private readonly HttpClient _httpClient;
    private readonly AgentOptions _options;
    private readonly string _endpoint;
    private readonly object[] _toolDefinitions;
    private readonly bool _useCodexCli;
    private readonly string _workingDirectory;

    public OpenAiToolAgentClient(HttpClient httpClient, AgentOptions options)
    {
        _httpClient = httpClient;
        _options = options;
        _endpoint = $"{options.ApiBaseUrl.TrimEnd('/')}/chat/completions";
        _toolDefinitions = BuildToolDefinitions();
        _useCodexCli = string.Equals(options.AuthMode, "codex_cli", StringComparison.OrdinalIgnoreCase);
        _workingDirectory = Environment.CurrentDirectory;
    }

    public async Task<AgentModelResponse> CreateTurnAsync(
        string userPrompt,
        string conversationContext,
        int turnIndex,
        IReadOnlyList<ToolExecutionResult> previousToolResults,
        FrameObservation observation,
        CancellationToken cancellationToken)
    {
        if (_useCodexCli)
        {
            return await CreateTurnViaCodexCliAsync(
                userPrompt,
                conversationContext,
                turnIndex,
                previousToolResults,
                observation,
                cancellationToken);
        }

        var payload = new
        {
            model = _options.Model,
            temperature = 0.1,
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content = BuildSystemPrompt(userPrompt, conversationContext)
                },
                new
                {
                    role = "user",
                    content = BuildObservationContent(turnIndex, previousToolResults, observation)
                }
            },
            tools = _toolDefinitions,
            tool_choice = "auto"
        };

        var responseBody = await SendAsync(payload, cancellationToken);
        return ParseResponse(responseBody);
    }

    private async Task<AgentModelResponse> CreateTurnViaCodexCliAsync(
        string userPrompt,
        string conversationContext,
        int turnIndex,
        IReadOnlyList<ToolExecutionResult> previousToolResults,
        FrameObservation observation,
        CancellationToken cancellationToken)
    {
        var latest = observation.Latest;
        var (cursorX, cursorY) = latest.CursorNormalized();
        var observationText = BuildObservationText(turnIndex, previousToolResults, latest, cursorX, cursorY);
        var prompt = BuildCodexCliPrompt(userPrompt, conversationContext, observationText);

        var tempFiles = new List<string>();
        try
        {
            foreach (var frame in observation.Frames.Take(1))
            {
                var path = Path.Combine(Path.GetTempPath(), $"openbee_frame_{Guid.NewGuid():N}.jpg");
                await File.WriteAllBytesAsync(path, frame.PngBytes, cancellationToken);
                tempFiles.Add(path);
            }

            var raw = await CodexCliService.RunExecAsync(
                workingDirectory: _workingDirectory,
                configuredExecutable: _options.CodexCliExecutable,
                model: _options.Model,
                prompt: prompt,
                imagePaths: tempFiles,
                timeoutSeconds: _options.HttpTimeoutSeconds,
                cancellationToken: cancellationToken);

            return ParseCodexCliResponse(raw);
        }
        finally
        {
            foreach (var file in tempFiles)
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    private AgentModelResponse ParseCodexCliResponse(string raw)
    {
        var cleaned = StripMarkdownFences(raw).Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return new AgentModelResponse
            {
                ResponseId = $"codexcli_{Guid.NewGuid():N}",
                OutputText = string.Empty,
                ToolCalls = Array.Empty<AgentToolCall>()
            };
        }

        try
        {
            using var doc = JsonDocument.Parse(cleaned);
            var root = doc.RootElement;

            var outputText = root.TryGetProperty("output_text", out var textNode) && textNode.ValueKind == JsonValueKind.String
                ? textNode.GetString() ?? string.Empty
                : string.Empty;

            var calls = new List<AgentToolCall>();
            if (root.TryGetProperty("tool_calls", out var callsNode) && callsNode.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in callsNode.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var name = item.TryGetProperty("name", out var nameNode) && nameNode.ValueKind == JsonValueKind.String
                        ? nameNode.GetString() ?? string.Empty
                        : string.Empty;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var argsJson = "{}";
                    if (item.TryGetProperty("arguments", out var argsNode))
                    {
                        argsJson = argsNode.ValueKind == JsonValueKind.String
                            ? argsNode.GetString() ?? "{}"
                            : argsNode.GetRawText();
                    }

                    calls.Add(new AgentToolCall
                    {
                        CallId = $"codexcli_{Guid.NewGuid():N}",
                        Name = name.Trim(),
                        ArgumentsJson = string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson
                    });
                }
            }

            return new AgentModelResponse
            {
                ResponseId = $"codexcli_{Guid.NewGuid():N}",
                OutputText = outputText,
                ToolCalls = calls
            };
        }
        catch (JsonException)
        {
            return new AgentModelResponse
            {
                ResponseId = $"codexcli_{Guid.NewGuid():N}",
                OutputText = cleaned,
                ToolCalls = Array.Empty<AgentToolCall>()
            };
        }
    }

    private string BuildCodexCliPrompt(string userPrompt, string conversationContext, string observationText)
    {
        return $$"""
        {{BuildSystemPrompt(userPrompt, conversationContext)}}

        OBSERVACAO DO TURNO:
        {{observationText}}

        PROTOCOLO DE RESPOSTA (OBRIGATORIO):
        - Responda SOMENTE com JSON valido (sem markdown).
        - Formato exato:
          {
            "output_text": "texto curto com a microetapa atual",
            "tool_calls": [
              {
                "name": "mouse_click",
                "arguments": { "x": 0.5, "y": 0.5 }
              }
            ]
          }
        - output_text deve indicar progresso incremental (ex: "Etapa 2/5: validar carregamento").
        - Se nao precisar tool, retorne "tool_calls": [].
        - Para finalizar tarefa, use tool name "finish_task" com arguments {"summary":"..."}.
        - Use apenas tools listadas abaixo:
          vision_get_frames, vision_zoom, mouse_move, mouse_click, mouse_down, mouse_up, mouse_drag, mouse_scroll,
          keyboard_type, keyboard_hotkey, keyboard_key, wait, finish_task.
        - Nao invente nomes de tool.
        """; 
    }

    private static string StripMarkdownFences(string value)
    {
        var trimmed = value.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var lines = trimmed.Split('\n');
        if (lines.Length < 3)
        {
            return trimmed;
        }

        return string.Join('\n', lines.Skip(1).Take(lines.Length - 2)).Trim();
    }

    private async Task<string> SendAsync(object payload, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"API retornou {(int)response.StatusCode}: {Trim(body, 260)}");
        }

        return body;
    }

    private AgentModelResponse ParseResponse(string responseBody)
    {
        using var document = JsonDocument.Parse(responseBody);
        var root = document.RootElement;

        var responseId = root.TryGetProperty("id", out var idNode) && idNode.ValueKind == JsonValueKind.String
            ? idNode.GetString() ?? string.Empty
            : string.Empty;

        var outputText = ExtractOutputText(root);
        var toolCalls = ExtractToolCalls(root);

        return new AgentModelResponse
        {
            ResponseId = responseId,
            OutputText = outputText,
            ToolCalls = toolCalls
        };
    }

    private static string ExtractOutputText(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choicesNode) || choicesNode.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var firstChoice = choicesNode.EnumerateArray().FirstOrDefault();
        if (firstChoice.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        if (!firstChoice.TryGetProperty("message", out var messageNode) || messageNode.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        if (!messageNode.TryGetProperty("content", out var contentNode))
        {
            return string.Empty;
        }

        if (contentNode.ValueKind == JsonValueKind.String)
        {
            return contentNode.GetString() ?? string.Empty;
        }

        if (contentNode.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var lines = new List<string>();
        foreach (var chunk in contentNode.EnumerateArray())
        {
            if (chunk.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (chunk.TryGetProperty("text", out var textNode) && textNode.ValueKind == JsonValueKind.String)
            {
                var text = textNode.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    lines.Add(text.Trim());
                }
            }
        }

        return lines.Count == 0 ? string.Empty : string.Join(Environment.NewLine, lines);
    }

    private static IReadOnlyList<AgentToolCall> ExtractToolCalls(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choicesNode) || choicesNode.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<AgentToolCall>();
        }

        var firstChoice = choicesNode.EnumerateArray().FirstOrDefault();
        if (firstChoice.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<AgentToolCall>();
        }

        if (!firstChoice.TryGetProperty("message", out var messageNode) || messageNode.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<AgentToolCall>();
        }

        if (!messageNode.TryGetProperty("tool_calls", out var toolCallsNode) || toolCallsNode.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<AgentToolCall>();
        }

        var toolCalls = new List<AgentToolCall>();
        foreach (var callNode in toolCallsNode.EnumerateArray())
        {
            if (callNode.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var callId = callNode.TryGetProperty("id", out var idNode) && idNode.ValueKind == JsonValueKind.String
                ? idNode.GetString() ?? Guid.NewGuid().ToString("N")
                : Guid.NewGuid().ToString("N");

            if (!callNode.TryGetProperty("function", out var functionNode) || functionNode.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = functionNode.TryGetProperty("name", out var nameNode) && nameNode.ValueKind == JsonValueKind.String
                ? nameNode.GetString() ?? string.Empty
                : string.Empty;

            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var arguments = functionNode.TryGetProperty("arguments", out var argsNode)
                ? argsNode.ValueKind == JsonValueKind.String
                    ? argsNode.GetString() ?? "{}"
                    : argsNode.GetRawText()
                : "{}";

            toolCalls.Add(new AgentToolCall
            {
                CallId = callId,
                Name = name.Trim(),
                ArgumentsJson = string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments
            });
        }

        return toolCalls;
    }

    private object[] BuildObservationContent(
        int turnIndex,
        IReadOnlyList<ToolExecutionResult> previousToolResults,
        FrameObservation observation)
    {
        var frames = observation.Frames.Take(1).ToArray();
        if (frames.Length == 0)
        {
            throw new InvalidOperationException("Observation sem frames.");
        }

        var latest = observation.Latest;
        var (cursorX, cursorY) = latest.CursorNormalized();

        var content = new List<object>
        {
            new
            {
                type = "text",
                text = BuildObservationText(turnIndex, previousToolResults, latest, cursorX, cursorY)
            }
        };

        foreach (var frame in frames)
        {
            content.Add(new
            {
                type = "image_url",
                image_url = new
                {
                    url = frame.ToDataUrl()
                }
            });
        }

        return content.ToArray();
    }

    private string BuildObservationText(
        int turnIndex,
        IReadOnlyList<ToolExecutionResult> previousToolResults,
        ScreenFrame latest,
        double cursorX,
        double cursorY)
    {
        var (pixelStepX, pixelStepY) = CoordinateMapper.PixelStep(latest);
        var toolFeedback = previousToolResults.Count == 0
            ? "nenhum resultado anterior"
            : string.Join(
                Environment.NewLine,
                previousToolResults.TakeLast(8).Select(result => $"- {result.Name}: {Trim(result.OutputJson, 180)}"));

        return $$"""
        Iteracao: {{turnIndex}}
        Cursor normalizado no frame mais recente:
        - x={{cursorX:F4}}
        - y={{cursorY:F4}}
        Resolucao atual do desktop virtual: {{latest.SourceWidth}}x{{latest.SourceHeight}}
        Passo minimo normalizado equivalente a 1 pixel real:
        - dx={{pixelStepX:F6}}
        - dy={{pixelStepY:F6}}
        Mapeamento para pixel absoluto:
        - abs_x = {{latest.VirtualLeft}} + round(x * ({{latest.SourceWidth}} - 1))
        - abs_y = {{latest.VirtualTop}} + round(y * ({{latest.SourceHeight}} - 1))
        Foi anexado 1 frame desta observacao.

        Resultado das tools anteriores:
        {{toolFeedback}}

        Escolha as proximas chamadas de tools para completar a tarefa.
        """;
    }

    private string BuildSystemPrompt(string userPrompt, string conversationContext)
    {
        return $$"""
        Voce e um assistente conversacional de terminal com tools de desktop (mouse, teclado e visao).
        Pedido atual do usuario:
        {{userPrompt}}

        Historico recente da conversa:
        {{conversationContext}}

        Regras operacionais:
        - Se a pergunta puder ser respondida so com texto, responda diretamente e nao chame tool.
        - Use tools apenas quando forem realmente necessarias para executar algo no desktop.
        - Trabalhe em microetapas curtas e sequenciais (planejar -> agir -> validar). Nao tente resolver tudo em um unico salto.
        - Mantenha continuidade: nao reinicie a tarefa do zero sem evidencia visual clara de falha.
        - Evite repetir a mesma acao sem diagnostico (ex: digitar a mesma URL varias vezes seguidas).
        - Antes de qualquer nova acao forte (novo clique/novo atalho), confira o estado atual dos frames e o ultimo resultado de tool.
        - As coordenadas x/y sao normalizadas entre 0 e 1.
        - coordinate_space="screen": x/y usam o frame completo atual.
        - coordinate_space="zoom": x/y usam o frame retornado por vision_zoom e o sistema converte para pixel real automaticamente.
        - Use a tool vision_get_frames para consultar metadados dos frames da chamada atual.
        - Evite atalhos destrutivos e textos desnecessariamente longos.
        - Nos frames, o cursor aparece destacado com um anel vermelho e crosshair amarelo.

        REGRAS DE PRECISAO DE CLIQUE (CRITICO):
        - SEMPRE mire no CENTRO EXATO do elemento alvo (botao, icone, link, checkbox).
        - Antes de definir coordenadas, estime mentalmente o tamanho do alvo em coordenadas normalizadas.
        - Para elementos PEQUENOS (icones, checkboxes, botoes de fechar, itens de menu) com largura < 0.03:
          1. Primeiro use mouse_move(x, y) para posicionar o cursor.
          2. Aguarde o proximo frame para confirmar visualmente que o cursor (anel vermelho) esta SOBRE o alvo.
          3. Somente entao use mouse_click() SEM coordenadas (clica onde o cursor ja esta).
        - Para elementos GRANDES (botoes largos, areas de texto, paineis), pode usar mouse_click(x, y) direto.
        - Se um clique nao teve efeito (tela nao mudou), ajuste ±0.005 em x ou y e tente novamente.
        - Quando clicar em texto/link, mire no meio horizontal do texto, NAO no inicio.
        - Para menus dropdown, mire ligeiramente acima do centro vertical do item.
        - Use vision_zoom para ampliar areas com elementos muito pequenos antes de clicar.
        - Ao usar vision_zoom, passe zoom_id e coordinate_space="zoom" em mouse_move/mouse_click para manter coordenada real correta.
        - Para menu de contexto, use mouse_click com button="right" (nao invente valores como "right_click").
        - Para rolagem vertical, delta NEGATIVO desce a pagina e delta POSITIVO sobe.
        - Para rolagem longa, prefira mouse_scroll com repeat (ex: delta=-480, repeat=4, ensure_focus=true).
        - Sempre informe x/y na area de conteudo ao rolar para evitar foco em painel errado.
        - Evite zigue-zague de scroll: nao inverter direcao imediatamente sem evidencia visual de excesso/falta de rolagem.
        - Se precisar inverter direcao logo em seguida de forma intencional, use mouse_scroll com force_reverse=true.

        REGRAS CRITICAS DE VERIFICACAO (OBRIGATORIO):
        - Fluxo obrigatorio apos acao que muda tela: wait(ms:2000-4000) -> vision_get_frames -> decidir proximo passo.
        - NUNCA chame finish_task imediatamente apos executar acoes. Sempre chame wait(ms:2000) primeiro e aguarde o proximo turno para verificar visualmente se a acao foi concluida com sucesso.
        - Antes de chamar finish_task, CONFIRME nos frames que o resultado esperado esta visivel na tela.
        - Se a pagina aparentar "loading", "checking", "cloudflare", "spinner" ou transicao, priorize esperar e validar em vez de cancelar/reiniciar.
        - Em carregamento lento, faca ate 3 ciclos de wait(ms:2000-4000)+validacao antes de tentar rota alternativa.
        - Se aparecer qualquer dialogo intermediario (confirmacao, aviso, permissao do sistema), interaja com ele antes de considerar a tarefa concluida.
        - Se apos clicar/executar algo a tela nao mudou ou o resultado esperado nao esta visivel, investigue o motivo antes de repetir.
        - So refaca etapas iniciais (ex: abrir navegador e digitar URL) se houver evidencias de contexto perdido (aba fechada, app errado, erro explicito).
        - Somente chame finish_task quando VISUALMENTE CONFIRMAR que a tarefa foi completada com sucesso no frame atual.
        - Se nao conseguir confirmar visualmente, descreva o que esta vendo e tente resolver antes de desistir.
        - NAO tente interagir com prompts UAC (User Account Control). Se o desktop ficar indisponivel, o sistema ira pausar automaticamente e pedir ao usuario para resolver.
        """;
    }

    private static object[] BuildToolDefinitions()
    {
        return
        [
            BuildTool(
                "vision_get_frames",
                "Retorna metadados dos frames atuais (resolucoes, timestamps e cursor).",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {},
                  "required": []
                }
                """),
            BuildTool(
                "vision_zoom",
                "Amplia uma regiao especifica da tela para ver detalhes de elementos pequenos. Retorna zoom_id e metadados de mapeamento para converter coordenadas do zoom em pixels reais.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "x": { "type": "number", "minimum": 0, "maximum": 1, "description": "Centro X da regiao a ampliar (normalizado)" },
                    "y": { "type": "number", "minimum": 0, "maximum": 1, "description": "Centro Y da regiao a ampliar (normalizado)" },
                    "zoom": { "type": "integer", "minimum": 2, "maximum": 6, "description": "Nivel de zoom (2x a 6x)" }
                  },
                  "required": ["x", "y"]
                }
                """),
            BuildTool(
                "mouse_move",
                "Move o mouse para coordenada normalizada x/y em coordinate_space='screen' ou 'zoom'.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "x": { "type": "number", "minimum": 0, "maximum": 1 },
                    "y": { "type": "number", "minimum": 0, "maximum": 1 },
                    "duration_ms": { "type": "integer", "minimum": 0, "maximum": 3000 },
                    "coordinate_space": { "type": "string", "enum": ["screen", "zoom"], "description": "screen=frame completo (padrao), zoom=frame retornado por vision_zoom" },
                    "zoom_id": { "type": "string", "description": "ID retornado por vision_zoom. Recomendado quando coordinate_space='zoom'." }
                  },
                  "required": ["x", "y"]
                }
                """),
            BuildTool(
                "mouse_click",
                "Clique de mouse. Pode mover antes do clique se x/y forem enviados, com coordinate_space='screen' ou 'zoom'.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "x": { "type": "number", "minimum": 0, "maximum": 1 },
                    "y": { "type": "number", "minimum": 0, "maximum": 1 },
                    "coordinate_space": { "type": "string", "enum": ["screen", "zoom"], "description": "screen=frame completo (padrao), zoom=frame retornado por vision_zoom" },
                    "zoom_id": { "type": "string", "description": "ID retornado por vision_zoom. Recomendado quando coordinate_space='zoom'." },
                    "button": { "type": "string", "enum": ["left", "right", "middle"] },
                    "count": { "type": "integer", "minimum": 1, "maximum": 4 }
                  },
                  "required": []
                }
                """),
            BuildTool(
                "mouse_down",
                "Pressiona e segura um botao do mouse.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "button": { "type": "string", "enum": ["left", "right", "middle"] }
                  },
                  "required": []
                }
                """),
            BuildTool(
                "mouse_up",
                "Solta um botao do mouse.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "button": { "type": "string", "enum": ["left", "right", "middle"] }
                  },
                  "required": []
                }
                """),
            BuildTool(
                "mouse_drag",
                "Arrasta do ponto A para ponto B usando coordenadas normalizadas.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "from_x": { "type": "number", "minimum": 0, "maximum": 1 },
                    "from_y": { "type": "number", "minimum": 0, "maximum": 1 },
                    "to_x": { "type": "number", "minimum": 0, "maximum": 1 },
                    "to_y": { "type": "number", "minimum": 0, "maximum": 1 },
                    "duration_ms": { "type": "integer", "minimum": 50, "maximum": 5000 }
                  },
                  "required": ["from_x", "from_y", "to_x", "to_y"]
                }
                """),
            BuildTool(
                "mouse_scroll",
                "Scroll vertical ou horizontal no ponto atual do cursor, ou em x/y especificos.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "delta": { "type": "integer", "minimum": -9600, "maximum": 9600, "description": "Vertical: negativo desce, positivo sobe. Horizontal segue o padrao do Windows." },
                    "axis": { "type": "string", "enum": ["vertical", "horizontal"] },
                    "x": { "type": "number", "minimum": 0, "maximum": 1, "description": "Opcional. Se enviado com y, move para esta coordenada antes de rolar." },
                    "y": { "type": "number", "minimum": 0, "maximum": 1, "description": "Opcional. Se enviado com x, move para esta coordenada antes de rolar." },
                    "coordinate_space": { "type": "string", "enum": ["screen", "zoom"], "description": "screen=frame completo (padrao), zoom=frame retornado por vision_zoom" },
                    "zoom_id": { "type": "string", "description": "ID retornado por vision_zoom quando coordinate_space='zoom'." },
                    "ensure_focus": { "type": "boolean", "description": "Opcional. Se true (padrao recomendado), faz clique esquerdo antes do scroll para focar a janela/area." },
                    "repeat": { "type": "integer", "minimum": 1, "maximum": 30, "description": "Repete a rolagem varias vezes para avancar paginas longas." },
                    "step_delay_ms": { "type": "integer", "minimum": 0, "maximum": 1000, "description": "Intervalo entre repeticoes de scroll." },
                    "force_reverse": { "type": "boolean", "description": "Quando true, permite inverter direcao imediatamente sem estabilizacao automatica." }
                  },
                  "required": ["delta"]
                }
                """),
            BuildTool(
                "keyboard_type",
                "Digita texto unicode.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "text": { "type": "string", "maxLength": 400 }
                  },
                  "required": ["text"]
                }
                """),
            BuildTool(
                "keyboard_hotkey",
                "Pressiona combinacao de teclas (ex: CTRL+S).",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "keys": {
                      "type": "array",
                      "minItems": 1,
                      "maxItems": 6,
                      "items": { "type": "string" }
                    }
                  },
                  "required": ["keys"]
                }
                """),
            BuildTool(
                "keyboard_key",
                "Controla uma tecla especifica: down, up ou press.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "key": { "type": "string" },
                    "mode": { "type": "string", "enum": ["press", "down", "up"] }
                  },
                  "required": ["key"]
                }
                """),
            BuildTool(
                "wait",
                "Espera alguns milissegundos.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "ms": { "type": "integer", "minimum": 50, "maximum": 6000 }
                  },
                  "required": ["ms"]
                }
                """),
            BuildTool(
                "finish_task",
                "Finaliza a sessao SOMENTE apos confirmar visualmente nos frames que a tarefa foi completada. NUNCA chame logo apos executar acoes sem antes usar wait e verificar o resultado visual.",
                """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "summary": { "type": "string", "maxLength": 500 }
                  },
                  "required": ["summary"]
                }
                """)
        ];
    }

    private static object BuildTool(string name, string description, string parametersJson)
    {
        return new
        {
            type = "function",
            function = new
            {
                name,
                description,
                parameters = JsonSerializer.Deserialize<JsonElement>(parametersJson)
            }
        };
    }

    private static string Trim(string value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Replace('\n', ' ').Replace('\r', ' ');
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength];
    }
}
