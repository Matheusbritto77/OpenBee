using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenBee.Agent.Configuration;

namespace OpenBee.Agent.Services;

public sealed class WebControlPanelService : IAsyncDisposable
{
    private readonly AgentOptions _options;
    private readonly string _settingsPath;
    private readonly string _agentMarkdownPath;
    private readonly Func<object> _statusFactory;
    private readonly Func<byte[]> _screenshotFactory;
    private readonly HttpListener _listener = new();
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private Task? _serverTask;
    private CancellationTokenSource? _serverCts;

    public WebControlPanelService(
        AgentOptions options,
        string settingsPath,
        Func<object> statusFactory,
        Func<byte[]> screenshotFactory)
    {
        _options = options;
        _settingsPath = settingsPath;
        _agentMarkdownPath = Path.Combine(Path.GetDirectoryName(settingsPath) ?? AppContext.BaseDirectory, ".agent", "agent.md");
        _statusFactory = statusFactory;
        _screenshotFactory = screenshotFactory;
    }

    public string BaseUrl => $"http://{_options.WebPanelHost}:{_options.WebPanelPort}/";

    public void Start(CancellationToken appCancellationToken)
    {
        if (!_options.WebPanelEnabled || _serverTask is not null)
        {
            return;
        }

        var prefix = $"http://{_options.WebPanelHost}:{_options.WebPanelPort}/";
        _listener.Prefixes.Add(prefix);
        _listener.Start();

        _serverCts = CancellationTokenSource.CreateLinkedTokenSource(appCancellationToken);
        _serverTask = Task.Run(() => RunServerAsync(_serverCts.Token), _serverCts.Token);

        TerminalUi.WriteInfo($"Painel Web ativo em: {prefix}");
        if (_options.WebPanelOpenBrowserOnStart)
        {
            TryOpenBrowser(prefix);
        }
    }

    private async Task RunServerAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext? context = null;
            try
            {
                context = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleRequestAsync(context, cancellationToken), cancellationToken);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                TerminalUi.WriteWarning($"Painel Web: erro no listener ({ex.Message}).");
                await Task.Delay(250, cancellationToken);
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath?.TrimEnd('/').ToLowerInvariant() ?? "/";
            if (string.IsNullOrEmpty(path))
            {
                path = "/";
            }

            if (path == "/" && context.Request.HttpMethod == "GET")
            {
                await WriteHtmlAsync(context.Response, BuildPageHtml());
                return;
            }

            if (path == "/api/status" && context.Request.HttpMethod == "GET")
            {
                await WriteJsonAsync(context.Response, new { ok = true, data = _statusFactory() });
                return;
            }

            if (path == "/api/config" && context.Request.HttpMethod == "GET")
            {
                var config = await LoadConfigDocumentAsync(cancellationToken);
                await WriteJsonAsync(context.Response, new { ok = true, data = config });
                return;
            }

            if (path == "/api/config" && context.Request.HttpMethod == "PUT")
            {
                var body = await ReadBodyAsync(context.Request, cancellationToken);
                await SaveConfigAsync(body, cancellationToken);
                await WriteJsonAsync(context.Response, new { ok = true, message = "Configuração salva com sucesso. Algumas opções exigem reinício." });
                return;
            }

            if (path == "/api/screenshot" && context.Request.HttpMethod == "GET")
            {
                var bytes = _screenshotFactory();
                context.Response.StatusCode = 200;
                context.Response.ContentType = "image/png";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes, cancellationToken);
                context.Response.Close();
                return;
            }

            if (path == "/api/agent-md" && context.Request.HttpMethod == "GET")
            {
                var content = await LoadAgentMarkdownAsync(cancellationToken);
                await WriteJsonAsync(context.Response, new { ok = true, content });
                return;
            }

            if (path == "/api/agent-md" && context.Request.HttpMethod == "PUT")
            {
                var body = await ReadBodyAsync(context.Request, cancellationToken);
                await SaveAgentMarkdownAsync(body, cancellationToken);
                await WriteJsonAsync(context.Response, new { ok = true, message = "agent.md salvo com sucesso." });
                return;
            }

            context.Response.StatusCode = 404;
            await WriteJsonAsync(context.Response, new { ok = false, error = "Rota não encontrada." });
        }
        catch (Exception ex)
        {
            context.Response.StatusCode = 500;
            await WriteJsonAsync(context.Response, new { ok = false, error = ex.Message });
        }
    }

    private async Task<JsonElement> LoadConfigDocumentAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_settingsPath))
        {
            return JsonSerializer.SerializeToElement(new { Agent = _options }, _jsonOptions);
        }

        await using var stream = File.OpenRead(_settingsPath);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return doc.RootElement.Clone();
    }

    private async Task SaveConfigAsync(string body, CancellationToken cancellationToken)
    {
        var incomingNode = JsonNode.Parse(body) as JsonObject;
        if (incomingNode is null || incomingNode["Agent"] is not JsonObject incomingAgent)
        {
            throw new InvalidOperationException("Payload inválido. Esperado objeto raiz com chave Agent.");
        }

        JsonObject currentRoot;
        if (File.Exists(_settingsPath))
        {
            var currentText = await File.ReadAllTextAsync(_settingsPath, cancellationToken);
            currentRoot = JsonNode.Parse(currentText) as JsonObject ?? new JsonObject();
        }
        else
        {
            currentRoot = new JsonObject();
        }

        var currentAgent = currentRoot["Agent"] as JsonObject ?? new JsonObject();
        foreach (var item in incomingAgent)
        {
            currentAgent[item.Key] = item.Value?.DeepClone();
        }

        currentRoot["Agent"] = currentAgent;
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        await File.WriteAllTextAsync(_settingsPath, currentRoot.ToJsonString(_jsonOptions), cancellationToken);
    }

    private async Task<string> LoadAgentMarkdownAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_agentMarkdownPath))
        {
            return string.Empty;
        }

        return await File.ReadAllTextAsync(_agentMarkdownPath, cancellationToken);
    }

    private async Task SaveAgentMarkdownAsync(string body, CancellationToken cancellationToken)
    {
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("content", out var contentNode) || contentNode.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException("Payload inválido. Esperado JSON com campo string 'content'.");
        }

        var content = contentNode.GetString() ?? string.Empty;
        var folder = Path.GetDirectoryName(_agentMarkdownPath);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            Directory.CreateDirectory(folder);
        }

        await File.WriteAllTextAsync(_agentMarkdownPath, content, cancellationToken);
    }

    private static async Task<string> ReadBodyAsync(HttpListenerRequest request, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private async Task WriteJsonAsync(HttpListenerResponse response, object payload)
    {
        response.ContentType = "application/json; charset=utf-8";
        var json = JsonSerializer.Serialize(payload, _jsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    private static async Task WriteHtmlAsync(HttpListenerResponse response, string html)
    {
        response.ContentType = "text/html; charset=utf-8";
        var bytes = Encoding.UTF8.GetBytes(html);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    private static void TryOpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private string BuildPageHtml()
    {
        var title = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(_options.WebPanelTitle) ? "OpenBee Control Panel" : _options.WebPanelTitle);
        var htmlTemplate = """
<!doctype html>
<html lang="pt-BR">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width,initial-scale=1" />
  <title>__TITLE__</title>
  <style>
    :root { --bg:#06090f; --bg2:#0b1320; --card:#0f1727; --ink:#e5f0ff; --muted:#8ca2bf; --line:#1f3148; --accent:#00d084; --accent2:#22d3ee; --warn:#f59e0b; }
    * { box-sizing:border-box; }
    body{
      margin:0;
      font-family:Consolas, "Cascadia Code", "JetBrains Mono", monospace;
      color:var(--ink);
      background:
        radial-gradient(1200px 500px at 10% -5%, rgba(34,211,238,.18), transparent 60%),
        radial-gradient(900px 400px at 100% 0%, rgba(0,208,132,.14), transparent 55%),
        linear-gradient(180deg,var(--bg),var(--bg2));
      min-height:100vh;
    }
    .wrap{ max-width:1240px; margin:0 auto; padding:18px; }
    .head{
      display:flex; gap:12px; align-items:center; justify-content:space-between; margin-bottom:12px;
      background:linear-gradient(180deg,rgba(15,23,39,.95),rgba(12,21,35,.95));
      border:1px solid var(--line); border-radius:14px; padding:14px;
      box-shadow:0 14px 34px rgba(0,0,0,.35);
    }
    h1{ margin:0; font-size:22px; letter-spacing:.2px; }
    .sub{ color:var(--muted); font-size:12px; }
    .sub::before{ content:"> "; color:var(--accent2); }
    .tabs{ display:flex; gap:8px; margin-bottom:14px; flex-wrap:wrap; }
    .tab{
      border:1px solid var(--line);
      background:rgba(15,23,39,.82);
      color:#c8daf0;
      padding:10px 14px; border-radius:11px; cursor:pointer; font-weight:700;
      font-family:inherit;
    }
    .tab::before{ content:"$ "; color:var(--accent2); }
    .tab.active{
      background:linear-gradient(90deg,rgba(0,208,132,.2),rgba(34,211,238,.2));
      color:#fff; border-color:rgba(34,211,238,.55);
      box-shadow:0 0 0 1px rgba(34,211,238,.25) inset;
    }
    .grid{ display:grid; grid-template-columns:repeat(12,1fr); gap:12px; }
    .card{
      background:linear-gradient(180deg,rgba(15,23,39,.95),rgba(12,21,35,.95));
      border:1px solid var(--line); border-radius:14px; padding:14px;
      box-shadow:0 10px 26px rgba(0,0,0,.32);
      position:relative;
    }
    .card::before{
      content:"";
      position:absolute; left:14px; right:14px; top:0;
      height:2px; background:linear-gradient(90deg,var(--accent),var(--accent2));
      opacity:.5;
    }
    .span4{ grid-column:span 4; } .span6{ grid-column:span 6; } .span8{ grid-column:span 8; } .span12{ grid-column:span 12; }
    .k{ color:var(--muted); font-size:12px; margin-bottom:4px; text-transform:uppercase; letter-spacing:.4px; }
    .k::before{ content:"# "; color:var(--accent2); }
    .v{ font-size:20px; font-weight:700; color:#eaf4ff; }
    .row{ display:grid; grid-template-columns:1fr 1fr; gap:10px; } @media(max-width:880px){ .span4,.span6,.span8,.span12{ grid-column:span 12; } .row{grid-template-columns:1fr;} }
    label{ display:block; font-size:12px; color:#c8daf0; margin-bottom:4px; font-weight:700; text-transform:uppercase; letter-spacing:.35px; }
    input,select,textarea{
      width:100%;
      border:1px solid var(--line);
      border-radius:10px;
      padding:10px;
      background:#0b1523;
      color:#e7f1ff;
      font-family:inherit;
      outline:none;
    }
    input:focus,select:focus,textarea:focus{
      border-color:rgba(34,211,238,.85);
      box-shadow:0 0 0 3px rgba(34,211,238,.16);
    }
    textarea{ min-height:72px; resize:vertical; }
    .switch{ display:flex; align-items:center; gap:8px; min-height:42px; padding:8px 10px; border:1px solid var(--line); border-radius:10px; background:#0b1523; }
    .switch input{ width:18px; height:18px; accent-color:var(--accent); }
    .btns{ display:flex; gap:8px; flex-wrap:wrap; }
    button{
      border:1px solid var(--line); border-radius:10px; padding:10px 14px; font-weight:700; cursor:pointer;
      font-family:inherit; letter-spacing:.2px;
    }
    .primary{ background:linear-gradient(90deg,#10b981,#06b6d4); color:#05121f; border-color:transparent; }
    .ghost{ background:#0b1523; color:#d9e7f8; }
    .ok{ color:#34d399; font-weight:700; } .err{ color:#f87171; font-weight:700; } .hidden{ display:none; }
    .preview{ width:100%; border-radius:12px; border:1px solid var(--line); background:#02070e; }
    code{ color:#a7f3d0; }
  </style>
</head>
<body>
  <div class="wrap">
    <div class="head">
      <div><h1>__TITLE__</h1><div class="sub">Painel simplificado para configurar e monitorar o OpenBee</div></div>
      <div class="btns"><button class="ghost" id="refreshStatusBtn">Atualizar status</button><button class="ghost" id="refreshShotBtn">Atualizar screenshot</button></div>
    </div>
    <div class="tabs">
      <button class="tab active" data-tab="dash">Dashboard</button>
      <button class="tab" data-tab="config">Configurações</button>
      <button class="tab" data-tab="agentmd">Agent.md</button>
    </div>

    <section id="dash" class="tabpane">
      <div class="grid">
        <div class="card span4"><div class="k">Modelo</div><div class="v" id="stModel">-</div></div>
        <div class="card span4"><div class="k">Auth Mode</div><div class="v" id="stAuth">-</div></div>
        <div class="card span4"><div class="k">Status</div><div class="v" id="stRun">-</div></div>
        <div class="card span6"><div class="k">Processo</div><div id="stProc">-</div></div>
        <div class="card span6"><div class="k">Missão</div><div id="stMission">-</div></div>
        <div class="card span12">
          <div class="k">Screenshot atual</div>
          <img id="shot" class="preview" alt="screenshot" />
        </div>
      </div>
    </section>

    <section id="config" class="tabpane hidden">
      <div class="card">
        <div class="row">
          <div><label>Auth Mode</label><select id="authMode"><option value="api_key">API Key</option><option value="codex_cli">Codex CLI</option><option value="codex_oauth2">Codex OAuth2</option></select></div>
          <div><label>Modelo</label><input id="model" /></div>
          <div><label>Missão</label><textarea id="mission"></textarea></div>
          <div><label>Base URL API</label><input id="apiBaseUrl" /></div>
          <div><label>API Key (somente auth api_key)</label><input id="apiKey" /></div>
          <div><label>Caminho Codex CLI</label><input id="codexCliExecutable" placeholder="C:\\caminho\\codex.exe" /></div>
          <div><label>Web host</label><input id="webPanelHost" /></div>
          <div><label>Web port</label><input id="webPanelPort" type="number" /></div>
          <div class="switch"><input id="webPanelEnabled" type="checkbox" /><label for="webPanelEnabled">Painel web ativo</label></div>
          <div class="switch"><input id="telegramEnabled" type="checkbox" /><label for="telegramEnabled">Telegram ativo</label></div>
          <div><label>Telegram token</label><input id="telegramToken" /></div>
          <div><label>Telegram Chat ID permitido</label><input id="telegramChat" /></div>
          <div class="switch"><input id="learningEnabled" type="checkbox" /><label for="learningEnabled">Modo aprendizado ativo</label></div>
          <div class="switch"><input id="allowDangerousHotkeys" type="checkbox" /><label for="allowDangerousHotkeys">Permitir hotkeys perigosas</label></div>
          <div><label>MaxToolCallsPerTurn (0 = sem limite)</label><input id="maxToolCalls" type="number" /></div>
          <div><label>MaxActionsPerMinute (0 = sem limite)</label><input id="maxActions" type="number" /></div>
        </div>
        <div class="btns" style="margin-top:12px;">
          <button class="primary" id="saveBtn">Salvar configurações</button>
          <button class="ghost" id="reloadBtn">Recarregar do arquivo</button>
        </div>
        <div id="saveMsg" style="margin-top:10px;"></div>
      </div>
    </section>

    <section id="agentmd" class="tabpane hidden">
      <div class="card">
        <div class="k">Arquivo editável: <code>.agent/agent.md</code></div>
        <label>Conteúdo do agent.md</label>
        <textarea id="agentMdText" style="min-height:380px;font-family:Consolas,monospace;"></textarea>
        <div class="btns" style="margin-top:12px;">
          <button class="primary" id="saveAgentMdBtn">Salvar agent.md</button>
          <button class="ghost" id="reloadAgentMdBtn">Recarregar</button>
        </div>
        <div id="agentMdMsg" style="margin-top:10px;"></div>
      </div>
    </section>
  </div>
<script>
const tabs = document.querySelectorAll('.tab');
const panes = document.querySelectorAll('.tabpane');
tabs.forEach(t => t.onclick = () => { tabs.forEach(x => x.classList.remove('active')); t.classList.add('active'); const id=t.dataset.tab; panes.forEach(p => p.classList.toggle('hidden', p.id !== id)); });

async function jget(url){ const r=await fetch(url); if(!r.ok) throw new Error('HTTP '+r.status); return r.json(); }
async function jput(url,obj){ const r=await fetch(url,{method:'PUT',headers:{'content-type':'application/json'},body:JSON.stringify(obj)}); return r.json(); }

function setTxt(id,v){ document.getElementById(id).textContent = v ?? '-'; }
function setVal(id,v){ const el=document.getElementById(id); if(el){ el.value = v ?? ''; } }
function setChk(id,v){ const el=document.getElementById(id); if(el){ el.checked = !!v; } }

async function loadStatus(){
  const res = await jget('/api/status');
  const d = res.data || {};
  setTxt('stModel', d.model || '-');
  setTxt('stAuth', d.authMode || '-');
  setTxt('stRun', d.isBusy ? 'Executando tarefa' : 'Aguardando comando');
  setTxt('stProc', `${d.processName||'OpenBee'} | PID ${d.processId||'-'} | uptime ${d.uptime||'-'}`);
  setTxt('stMission', d.mission || '-');
}

async function loadConfig(){
  const res = await jget('/api/config');
  const a = (res.data || {}).Agent || {};
  setVal('authMode', a.AuthMode);
  setVal('model', a.Model);
  setVal('mission', a.Mission);
  setVal('apiBaseUrl', a.ApiBaseUrl);
  setVal('apiKey', a.ApiKey);
  setVal('codexCliExecutable', a.CodexCliExecutable);
  setVal('webPanelHost', a.WebPanelHost);
  setVal('webPanelPort', a.WebPanelPort);
  setChk('webPanelEnabled', a.WebPanelEnabled);
  setChk('telegramEnabled', a.TelegramBotEnabled);
  setVal('telegramToken', a.TelegramBotToken);
  setVal('telegramChat', a.TelegramAllowedChatId);
  setChk('learningEnabled', a.LearningEnabled);
  setChk('allowDangerousHotkeys', a.AllowDangerousHotkeys);
  setVal('maxToolCalls', a.MaxToolCallsPerTurn);
  setVal('maxActions', a.MaxActionsPerMinute);
}

async function saveConfig(){
  const payload = { Agent: {
    AuthMode: document.getElementById('authMode').value,
    Model: document.getElementById('model').value,
    Mission: document.getElementById('mission').value,
    ApiBaseUrl: document.getElementById('apiBaseUrl').value,
    ApiKey: document.getElementById('apiKey').value,
    CodexCliExecutable: document.getElementById('codexCliExecutable').value,
    WebPanelHost: document.getElementById('webPanelHost').value,
    WebPanelPort: Number(document.getElementById('webPanelPort').value || 5089),
    WebPanelEnabled: document.getElementById('webPanelEnabled').checked,
    TelegramBotEnabled: document.getElementById('telegramEnabled').checked,
    TelegramBotToken: document.getElementById('telegramToken').value,
    TelegramAllowedChatId: document.getElementById('telegramChat').value,
    LearningEnabled: document.getElementById('learningEnabled').checked,
    AllowDangerousHotkeys: document.getElementById('allowDangerousHotkeys').checked,
    MaxToolCallsPerTurn: Number(document.getElementById('maxToolCalls').value || 0),
    MaxActionsPerMinute: Number(document.getElementById('maxActions').value || 0)
  }};
  const msg=document.getElementById('saveMsg');
  try{
    const res = await jput('/api/config', payload);
    msg.className='ok'; msg.textContent = res.message || 'Salvo.';
  }catch(e){
    msg.className='err'; msg.textContent = e.message;
  }
}

async function loadAgentMd(){
  const msg=document.getElementById('agentMdMsg');
  try{
    const res = await jget('/api/agent-md');
    document.getElementById('agentMdText').value = res.content || '';
    msg.className='ok'; msg.textContent = 'agent.md carregado.';
  }catch(e){
    msg.className='err'; msg.textContent = e.message;
  }
}

async function saveAgentMd(){
  const msg=document.getElementById('agentMdMsg');
  try{
    const content = document.getElementById('agentMdText').value || '';
    const res = await jput('/api/agent-md',{ content });
    msg.className='ok'; msg.textContent = res.message || 'Salvo.';
  }catch(e){
    msg.className='err'; msg.textContent = e.message;
  }
}

function refreshShot(){ document.getElementById('shot').src = '/api/screenshot?t=' + Date.now(); }

document.getElementById('saveBtn').onclick = saveConfig;
document.getElementById('reloadBtn').onclick = loadConfig;
document.getElementById('saveAgentMdBtn').onclick = saveAgentMd;
document.getElementById('reloadAgentMdBtn').onclick = loadAgentMd;
document.getElementById('refreshStatusBtn').onclick = loadStatus;
document.getElementById('refreshShotBtn').onclick = refreshShot;

loadStatus(); loadConfig(); loadAgentMd(); refreshShot();
</script>
</body>
</html>
""";
        return htmlTemplate.Replace("__TITLE__", title, StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _serverCts?.Cancel();
            _listener.Stop();
            _listener.Close();
            if (_serverTask is not null)
            {
                await _serverTask;
            }
        }
        catch
        {
        }
        finally
        {
            _serverCts?.Dispose();
        }
    }
}
