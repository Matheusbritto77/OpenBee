# OpenBee

Agente desktop em C# (.NET 9, Windows) para automação visual com mouse/teclado/visão, memória conversacional, memória procedural de aprendizado e integração opcional com Telegram.

## Requisitos

- Windows 10/11
- .NET SDK 9.x

Download do .NET 9 SDK:
- https://dotnet.microsoft.com/download/dotnet/9.0

Verificar instalação:

```powershell
dotnet --version
```

## Build e execução

```powershell
dotnet restore .\Visonia.Agent\Visonia.Agent.csproj
dotnet build .\Visonia.Agent\Visonia.Agent.csproj
dotnet run --project .\Visonia.Agent\Visonia.Agent.csproj
```

## Principais funcionalidades

- Execução de tarefas desktop com tools (`mouse_*`, `keyboard_*`, `vision_*`, `wait`, `finish_task`).
- Suporte a autenticação por `api_key`, `codex_oauth2` e `codex_cli`.
- Bridge com Codex CLI (login automático via `codex login status` e `codex login --device-auth`).
- Memória conversacional com SQLite.
- Modo aprendizado (`aprender on/off`) com captura de evidências e síntese de memória procedural.
- Telegram bot com worker paralelo para `/screenshot` (não bloqueia enquanto tarefa longa está rodando).
- Scroll aprimorado com estabilização de direção para evitar zigue-zague.

## Auth modes

O campo `Agent.AuthMode` aceita:

- `api_key`: usa `ApiKey`/variáveis de ambiente.
- `codex_oauth2`: usa OAuth2 configurável.
- `codex_cli`: usa sessão da CLI `codex`.

Regra de validação: não pode misturar `ApiKey` com modos `codex_oauth2`/`codex_cli` ao mesmo tempo.

## Exemplos de configuração

### Codex CLI (OpenAI)

```json
{
  "Agent": {
    "AuthMode": "codex_cli",
    "ApiBaseUrl": "https://api.openai.com/v1",
    "Model": "gpt-5.3-codex",
    "CodexCliExecutable": "C:\\caminho\\para\\codex.exe"
  }
}
```

### Gemini (API compatível OpenAI)

```json
{
  "Agent": {
    "AuthMode": "api_key",
    "ApiKey": "SUA_GEMINI_API_KEY",
    "ApiBaseUrl": "https://generativelanguage.googleapis.com/v1beta/openai",
    "Model": "gemini-2.5-flash-preview-09-2025"
  }
}
```

## Schema do `appsettings.json` (Agent)

### Núcleo

- `AuthMode`: `api_key|codex_oauth2|codex_cli`.
- `ApiKey`: chave API (vazio quando usar `codex_cli`).
- `ApiBaseUrl`: URL base da API.
- `Model`: modelo ativo.
- `Mission`: missão padrão.
- `HttpTimeoutSeconds`: timeout HTTP.
- `MaxTurnsPerSession`: máximo de iterações da tarefa.
- `LoopDelayMs`: delay entre turnos.
- `VerboseModelText`: exibe planejamento textual no terminal.

### Captura e input

- `FrameIntervalMs`, `FrameMaxWidth`, `FrameQuality`.
- `MouseMoveDurationMs`, `MouseSettleMs`, `DragHoldMs`.
- `MaxTypedCharacters`.
- `AllowDangerousHotkeys`.
- `MaxActionsPerMinute`: `0` desativa rate-limit.
- `MaxToolCallsPerTurn`: `0` = sem limite por turno.

### Codex OAuth2

- `CodexOAuthEnabled`
- `CodexOAuthClientId`
- `CodexOAuthAuthorizeUrl`
- `CodexOAuthTokenUrl`
- `CodexOAuthScopes`
- `CodexOAuthRedirectPort`
- `CodexOAuthTimeoutSeconds`
- `CodexOAuthTokenStorePath`

### Codex CLI

- `CodexCliExecutable`: caminho explícito do binário (opcional, recomendado no Windows).

### Telegram

- `TelegramBotEnabled`
- `TelegramBotToken`
- `TelegramAllowedChatId`

Comandos Telegram:

- `/start` ou `/help`
- `/status`
- `/screenshot`
- texto livre: vira tarefa para o agente

### Memória conversacional

- `MemoryEnabled`
- `MemoryDatabasePath`
- `MemoryShortMaxMessages`
- `MemoryShortMaxApproxTokens`
- `MemoryTopK`
- `MemoryContextTokenBudget`
- `MemorySummaryEveryMessages`
- `MemoryTtlDays`
- `MemoryMinScore`
- `MemoryDedupSimilarity`
- `MemoryEmbeddingModel`

### Aprendizado procedural

- `LearningEnabled`
- `LearningDatabasePath`
- `LearningEvidencePath`
- `LearningBaseFps`
- `LearningBurstFps`
- `LearningBurstDurationMs`
- `LearningKeyframeMinHashDistance`
- `LearningMaxKeyframesPerSession`
- `LearningAutoSynthesizeOnStop`
- `LearningSynthesisMaxFrames`
- `ProceduralMemoryTopK`
- `ProceduralMemoryMinScore`
- `ProceduralConfidenceDefault`

## Comandos de aprendizado no terminal

- `aprender on`
- `aprender off`
- `aprender status`
- `aprender listar [limite]`
- `aprender reforcar <id> [nota]`
- `aprender corrigir <id> <correcao>`
- `aprender remover <id> [motivo]`

## Variáveis de ambiente suportadas

- `OPENBEE_AUTH_MODE`
- `OPENAI_API_KEY`, `GEMINI_API_KEY`
- `OPENAI_BASE_URL`, `OPENAI_MODEL`
- `CODEX_CLI_EXECUTABLE`
- `CODEX_OAUTH_ENABLED`
- `CODEX_OAUTH_CLIENT_ID`
- `CODEX_OAUTH_AUTHORIZE_URL`
- `CODEX_OAUTH_TOKEN_URL`
- `CODEX_OAUTH_SCOPES`
- `CODEX_OAUTH_REDIRECT_PORT`
- `CODEX_OAUTH_TIMEOUT_SECONDS`
- `CODEX_OAUTH_TOKEN_STORE_PATH`
- `TELEGRAM_BOT_ENABLED`
- `TELEGRAM_BOT_TOKEN`
- `TELEGRAM_ALLOWED_CHAT_ID`
- `MEMORY_ENABLED`
- `MEMORY_DATABASE_PATH`
- `MEMORY_EMBEDDING_MODEL`
- `LEARNING_ENABLED`
- `LEARNING_DATABASE_PATH`
- `LEARNING_EVIDENCE_PATH`
- `LEARNING_BASE_FPS`
- `LEARNING_BURST_FPS`
- `LEARNING_BURST_DURATION_MS`
- `LEARNING_KEYFRAME_MIN_HASH_DISTANCE`
- `LEARNING_MAX_KEYFRAMES_PER_SESSION`
- `LEARNING_AUTO_SYNTHESIZE_ON_STOP`
- `LEARNING_SYNTHESIS_MAX_FRAMES`
- `PROCEDURAL_MEMORY_TOP_K`
- `PROCEDURAL_MEMORY_MIN_SCORE`
- `PROCEDURAL_CONFIDENCE_DEFAULT`
