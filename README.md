# OpenBee

Agente desktop em C# (.NET 9, Windows Forms runtime) com execução de tarefas visuais, tools locais e integração opcional com Telegram.

## Requisitos

- Windows
- .NET SDK 9.0+

## Configuração

Edite `Visonia.Agent/appsettings.json`:

- `Agent.ApiKey`: chave do provedor compatível OpenAI
- `Agent.ApiBaseUrl`: endpoint base da API
- `Agent.Model`: modelo a ser usado

Telegram (opcional):

- `Agent.TelegramBotEnabled`: `true` para ativar
- `Agent.TelegramBotToken`: token do BotFather
- `Agent.TelegramAllowedChatId`: chat id permitido (recomendado para restringir acesso)

Também é possível usar variáveis de ambiente:

- `OPENAI_API_KEY` ou `GEMINI_API_KEY`
- `OPENAI_BASE_URL`
- `OPENAI_MODEL`
- `TELEGRAM_BOT_ENABLED`
- `TELEGRAM_BOT_TOKEN`
- `TELEGRAM_ALLOWED_CHAT_ID`

## Build e Run

```bash
dotnet build .\Visonia.Agent\Visonia.Agent.csproj
dotnet run --project .\Visonia.Agent\Visonia.Agent.csproj
```

## Comandos Telegram

- `/start` ou `/help`
- `/status`
- `/screenshot`
- Qualquer texto livre: vira tarefa para o agente
