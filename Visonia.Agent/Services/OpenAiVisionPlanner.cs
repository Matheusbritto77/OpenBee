using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OpenBee.Agent.Configuration;
using OpenBee.Agent.Models;

namespace OpenBee.Agent.Services;

public sealed class OpenAiVisionPlanner
{
    private const string PlanSchemaJson = """
    {
      "type": "object",
      "additionalProperties": false,
      "properties": {
        "action": {
          "type": "string",
          "enum": ["move", "click", "double_click", "scroll", "type", "hotkey", "wait", "noop"]
        },
        "target": {
          "anyOf": [
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "x": { "type": "number", "minimum": 0, "maximum": 1 },
                "y": { "type": "number", "minimum": 0, "maximum": 1 },
                "hint": { "type": "string" }
              },
              "required": ["x", "y"]
            },
            { "type": "null" }
          ]
        },
        "text": { "type": ["string", "null"] },
        "keys": {
          "type": ["array", "null"],
          "maxItems": 6,
          "items": { "type": "string" }
        },
        "scroll_delta": { "type": ["integer", "null"] },
        "wait_ms": {
          "type": ["integer", "null"],
          "minimum": 50,
          "maximum": 5000
        },
        "confidence": { "type": "number", "minimum": 0, "maximum": 1 },
        "reason": { "type": "string", "maxLength": 300 }
      },
      "required": ["action", "target", "text", "keys", "scroll_delta", "wait_ms", "confidence", "reason"]
    }
    """;

    private const string VerificationSchemaJson = """
    {
      "type": "object",
      "additionalProperties": false,
      "properties": {
        "status": {
          "type": "string",
          "enum": ["on_target", "adjust", "uncertain"]
        },
        "target": {
          "anyOf": [
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "x": { "type": "number", "minimum": 0, "maximum": 1 },
                "y": { "type": "number", "minimum": 0, "maximum": 1 },
                "hint": { "type": "string" }
              },
              "required": ["x", "y"]
            },
            { "type": "null" }
          ]
        },
        "reason": { "type": "string", "maxLength": 180 }
      },
      "required": ["status", "target", "reason"]
    }
    """;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly AgentOptions _options;
    private readonly string _endpoint;

    public OpenAiVisionPlanner(HttpClient httpClient, AgentOptions options)
    {
        _httpClient = httpClient;
        _options = options;
        _endpoint = $"{options.ApiBaseUrl.TrimEnd('/')}/responses";
    }

    public async Task<VisionPlan> PlanNextActionAsync(ScreenFrame frame, AgentRuntimeState state, CancellationToken cancellationToken)
    {
        var payload = new
        {
            model = _options.Model,
            temperature = 0.1,
            input = new object[]
            {
                new
                {
                    role = "system",
                    content = new object[]
                    {
                        new { type = "input_text", text = BuildPlanningSystemPrompt() }
                    }
                },
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "input_text", text = BuildPlanningUserPrompt(frame, state) },
                        new { type = "input_image", image_url = frame.ToDataUrl() }
                    }
                }
            },
            text = new
            {
                format = new
                {
                    type = "json_schema",
                    name = "desktop_action",
                    schema = JsonSerializer.Deserialize<JsonElement>(PlanSchemaJson),
                    strict = true
                }
            }
        };

        try
        {
            var response = await SendAsync(payload, cancellationToken);
            if (!TryExtractOutputText(response, out var outputText))
            {
                return VisionPlan.Noop("sem output_text no retorno do modelo");
            }

            var plan = ParsePlan(outputText);
            return plan ?? VisionPlan.Noop("json de ação inválido");
        }
        catch (Exception ex)
        {
            return VisionPlan.Noop($"erro no planner: {Trim(ex.Message, 160)}");
        }
    }

    public async Task<ClickVerification> VerifyClickAsync(ScreenFrame frame, VisionPlan originalPlan, CancellationToken cancellationToken)
    {
        var (cursorX, cursorY) = frame.CursorNormalized();
        var payload = new
        {
            model = _options.Model,
            temperature = 0.0,
            input = new object[]
            {
                new
                {
                    role = "system",
                    content = new object[]
                    {
                        new { type = "input_text", text = BuildVerificationSystemPrompt() }
                    }
                },
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new
                        {
                            type = "input_text",
                            text = $$"""
                            Acao original: {{originalPlan.NormalizedAction}}
                            Razao da acao: {{originalPlan.Reason}}
                            Cursor atual normalizado:
                            - x: {{cursorX:F4}}
                            - y: {{cursorY:F4}}

                            Se o cursor estiver no alvo correto, status="on_target".
                            Se precisar ajuste curto, status="adjust" e retorne target.
                            Se estiver confuso, status="uncertain".
                            """
                        },
                        new { type = "input_image", image_url = frame.ToDataUrl() }
                    }
                }
            },
            text = new
            {
                format = new
                {
                    type = "json_schema",
                    name = "click_verification",
                    schema = JsonSerializer.Deserialize<JsonElement>(VerificationSchemaJson),
                    strict = true
                }
            }
        };

        try
        {
            var response = await SendAsync(payload, cancellationToken);
            if (!TryExtractOutputText(response, out var outputText))
            {
                return ClickVerification.Uncertain("sem output_text na verificação");
            }

            var parsed = JsonSerializer.Deserialize<ClickVerification>(StripMarkdownFences(outputText), SerializerOptions);
            if (parsed is null)
            {
                return ClickVerification.Uncertain("resposta de verificação vazia");
            }

            parsed.Status = string.IsNullOrWhiteSpace(parsed.Status) ? "uncertain" : parsed.Status.Trim().ToLowerInvariant();
            parsed.Reason = string.IsNullOrWhiteSpace(parsed.Reason) ? "sem justificativa" : parsed.Reason.Trim();
            return parsed;
        }
        catch (Exception ex)
        {
            return ClickVerification.Uncertain($"falha na verificação: {Trim(ex.Message, 160)}");
        }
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
            throw new InvalidOperationException($"API retornou {(int)response.StatusCode}: {Trim(body, 220)}");
        }

        return body;
    }

    private VisionPlan? ParsePlan(string rawOutput)
    {
        var plan = JsonSerializer.Deserialize<VisionPlan>(StripMarkdownFences(rawOutput), SerializerOptions);
        if (plan is null)
        {
            return null;
        }

        plan.Action = string.IsNullOrWhiteSpace(plan.Action) ? "noop" : plan.Action.Trim().ToLowerInvariant();
        plan.Reason = string.IsNullOrWhiteSpace(plan.Reason) ? "sem justificativa" : plan.Reason.Trim();
        plan.Confidence = Math.Clamp(plan.Confidence, 0, 1);
        return plan;
    }

    private string BuildPlanningSystemPrompt()
    {
        return $$"""
        Voce e um agente de automacao visual que controla um desktop Windows real.
        Missao atual: {{_options.Mission}}

        Regras obrigatorias:
        - Retorne apenas JSON valido no schema.
        - Coordenadas sempre normalizadas [0..1] na imagem recebida.
        - Se houver duvida, prefira "move" ao inves de "click".
        - Para clique com baixa certeza, use "wait" ou "noop".
        - Evite atalhos perigosos e texto desnecessario.
        - Uma unica acao por frame.
        """;
    }

    private static string BuildPlanningUserPrompt(ScreenFrame frame, AgentRuntimeState state)
    {
        var (cursorX, cursorY) = frame.CursorNormalized();
        return $$"""
        Contexto do frame:
        - tamanho_frame: {{frame.FrameWidth}}x{{frame.FrameHeight}}
        - tamanho_original: {{frame.SourceWidth}}x{{frame.SourceHeight}}
        - cursor_normalizado: x={{cursorX:F4}}, y={{cursorY:F4}}
        - iteracao: {{state.Iteration}}
        - ultima_acao: {{state.LastAction}}
        - ultimo_motivo: {{state.LastReason}}

        Escolha a proxima acao unica para aproximar a missao com precisao.
        """;
    }

    private static string BuildVerificationSystemPrompt()
    {
        return """
        Voce valida a precisao de clique em interface grafica.
        Responda apenas JSON no schema.
        status:
        - on_target: cursor ja esta no alvo correto
        - adjust: precisa mover um pouco, retorne target x/y
        - uncertain: nao da para garantir
        """;
    }

    private static bool TryExtractOutputText(string body, out string outputText)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (root.TryGetProperty("output_text", out var directText))
        {
            if (directText.ValueKind == JsonValueKind.String)
            {
                outputText = directText.GetString() ?? string.Empty;
                return true;
            }

            if (directText.ValueKind == JsonValueKind.Array)
            {
                var chunk = directText.EnumerateArray().FirstOrDefault();
                if (chunk.ValueKind == JsonValueKind.String)
                {
                    outputText = chunk.GetString() ?? string.Empty;
                    return true;
                }
            }
        }

        if (root.TryGetProperty("output", out var outputNode) && outputNode.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in outputNode.EnumerateArray())
            {
                if (!item.TryGetProperty("content", out var contentNode) || contentNode.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var contentItem in contentNode.EnumerateArray())
                {
                    if (contentItem.TryGetProperty("text", out var textNode) && textNode.ValueKind == JsonValueKind.String)
                    {
                        outputText = textNode.GetString() ?? string.Empty;
                        return true;
                    }

                    if (contentItem.TryGetProperty("json", out var jsonNode))
                    {
                        outputText = jsonNode.GetRawText();
                        return true;
                    }
                }
            }
        }

        outputText = string.Empty;
        return false;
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

    private static string Trim(string value, int max)
    {
        return value.Length <= max ? value : value[..max];
    }
}
