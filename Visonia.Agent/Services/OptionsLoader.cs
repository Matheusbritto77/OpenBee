using System.Text.Json;
using OpenBee.Agent.Configuration;

namespace OpenBee.Agent.Services;

public static class OptionsLoader
{
    public static AgentOptions Load(string baseDirectory)
    {
        var options = new AgentOptions();
        var settingsPath = Path.Combine(baseDirectory, "appsettings.json");

        if (File.Exists(settingsPath))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (document.RootElement.TryGetProperty("Agent", out var agentNode))
            {
                ApplyJsonValues(agentNode, options);
            }
        }

        ApplyEnvironmentOverrides(options);

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new InvalidOperationException("Defina OPENAI_API_KEY ou Agent.ApiKey no appsettings.json.");
        }

        return options;
    }

    private static void ApplyJsonValues(JsonElement node, AgentOptions options)
    {
        options.ApiKey = ReadString(node, nameof(options.ApiKey), options.ApiKey);
        options.ApiBaseUrl = ReadString(node, nameof(options.ApiBaseUrl), options.ApiBaseUrl);
        options.Model = ReadString(node, nameof(options.Model), options.Model);
        options.Mission = ReadString(node, nameof(options.Mission), options.Mission);
        options.FrameIntervalMs = ReadInt(node, nameof(options.FrameIntervalMs), options.FrameIntervalMs);
        options.FrameMaxWidth = ReadInt(node, nameof(options.FrameMaxWidth), options.FrameMaxWidth);
        options.FrameQuality = ReadInt(node, nameof(options.FrameQuality), options.FrameQuality);
        options.LoopDelayMs = ReadInt(node, nameof(options.LoopDelayMs), options.LoopDelayMs);
        options.MaxToolCallsPerTurn = ReadInt(node, nameof(options.MaxToolCallsPerTurn), options.MaxToolCallsPerTurn);
        options.MaxTurnsPerSession = ReadInt(node, nameof(options.MaxTurnsPerSession), options.MaxTurnsPerSession);
        options.HttpTimeoutSeconds = ReadInt(node, nameof(options.HttpTimeoutSeconds), options.HttpTimeoutSeconds);
        options.MaxActionsPerMinute = ReadInt(node, nameof(options.MaxActionsPerMinute), options.MaxActionsPerMinute);
        options.VerboseModelText = ReadBool(node, nameof(options.VerboseModelText), options.VerboseModelText);
        options.MouseMoveDurationMs = ReadInt(node, nameof(options.MouseMoveDurationMs), options.MouseMoveDurationMs);
        options.MouseSettleMs = ReadInt(node, nameof(options.MouseSettleMs), options.MouseSettleMs);
        options.DragHoldMs = ReadInt(node, nameof(options.DragHoldMs), options.DragHoldMs);
        options.AllowDangerousHotkeys = ReadBool(node, nameof(options.AllowDangerousHotkeys), options.AllowDangerousHotkeys);
        options.MaxTypedCharacters = ReadInt(node, nameof(options.MaxTypedCharacters), options.MaxTypedCharacters);
        options.MoltBotEnabled = ReadBool(node, nameof(options.MoltBotEnabled), options.MoltBotEnabled);
        options.MoltBotUrl = ReadString(node, nameof(options.MoltBotUrl), options.MoltBotUrl);
        options.MoltBotToken = ReadString(node, nameof(options.MoltBotToken), options.MoltBotToken);
        options.MoltBotPassword = ReadString(node, nameof(options.MoltBotPassword), options.MoltBotPassword);
        options.MoltBotNodeId = ReadString(node, nameof(options.MoltBotNodeId), options.MoltBotNodeId);
        options.MoltBotDisplayName = ReadString(node, nameof(options.MoltBotDisplayName), options.MoltBotDisplayName);
        options.TelegramBotEnabled = ReadBool(node, nameof(options.TelegramBotEnabled), options.TelegramBotEnabled);
        options.TelegramBotToken = ReadString(node, nameof(options.TelegramBotToken), options.TelegramBotToken);
        options.TelegramAllowedChatId = ReadString(node, nameof(options.TelegramAllowedChatId), options.TelegramAllowedChatId);
    }

    private static void ApplyEnvironmentOverrides(AgentOptions options)
    {
        var apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        var geminiApiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        var model = Environment.GetEnvironmentVariable("OPENAI_MODEL");
        var apiBase = Environment.GetEnvironmentVariable("OPENAI_BASE_URL");
        var moltBotEnabled = Environment.GetEnvironmentVariable("MOLTBOT_ENABLED");
        var moltBotUrl = Environment.GetEnvironmentVariable("MOLTBOT_URL");
        var moltBotToken = Environment.GetEnvironmentVariable("MOLTBOT_TOKEN");
        var moltBotPassword = Environment.GetEnvironmentVariable("MOLTBOT_PASSWORD");
        var moltBotNodeId = Environment.GetEnvironmentVariable("MOLTBOT_NODE_ID");
        var moltBotDisplayName = Environment.GetEnvironmentVariable("MOLTBOT_DISPLAY_NAME");
        var telegramBotEnabled = Environment.GetEnvironmentVariable("TELEGRAM_BOT_ENABLED");
        var telegramBotToken = Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN");
        var telegramAllowedChatId = Environment.GetEnvironmentVariable("TELEGRAM_ALLOWED_CHAT_ID");

        if (!string.IsNullOrWhiteSpace(geminiApiKey))
        {
            options.ApiKey = geminiApiKey.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(apiKey))
        {
            options.ApiKey = apiKey.Trim();
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            options.Model = model.Trim();
        }

        if (!string.IsNullOrWhiteSpace(apiBase))
        {
            options.ApiBaseUrl = apiBase.Trim();
        }

        if (!string.IsNullOrWhiteSpace(moltBotEnabled) && bool.TryParse(moltBotEnabled, out var enabled))
        {
            options.MoltBotEnabled = enabled;
        }

        if (!string.IsNullOrWhiteSpace(moltBotUrl))
        {
            options.MoltBotUrl = moltBotUrl.Trim();
        }

        if (!string.IsNullOrWhiteSpace(moltBotToken))
        {
            options.MoltBotToken = moltBotToken.Trim();
        }

        if (!string.IsNullOrWhiteSpace(moltBotPassword))
        {
            options.MoltBotPassword = moltBotPassword.Trim();
        }

        if (!string.IsNullOrWhiteSpace(moltBotNodeId))
        {
            options.MoltBotNodeId = moltBotNodeId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(moltBotDisplayName))
        {
            options.MoltBotDisplayName = moltBotDisplayName.Trim();
        }

        if (!string.IsNullOrWhiteSpace(telegramBotEnabled) && bool.TryParse(telegramBotEnabled, out var enabledTelegram))
        {
            options.TelegramBotEnabled = enabledTelegram;
        }

        if (!string.IsNullOrWhiteSpace(telegramBotToken))
        {
            options.TelegramBotToken = telegramBotToken.Trim();
        }

        if (!string.IsNullOrWhiteSpace(telegramAllowedChatId))
        {
            options.TelegramAllowedChatId = telegramAllowedChatId.Trim();
        }
    }

    private static string ReadString(JsonElement node, string propertyName, string fallback)
    {
        if (node.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String)
        {
            var content = value.GetString();
            return string.IsNullOrWhiteSpace(content) ? fallback : content.Trim();
        }

        return fallback;
    }

    private static int ReadInt(JsonElement node, string propertyName, int fallback)
    {
        if (node.TryGetProperty(propertyName, out var value))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parsed))
            {
                return parsed;
            }

            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out parsed))
            {
                return parsed;
            }
        }

        return fallback;
    }

    private static bool ReadBool(JsonElement node, string propertyName, bool fallback)
    {
        if (node.TryGetProperty(propertyName, out var value))
        {
            if (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False)
            {
                return value.GetBoolean();
            }

            if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed))
            {
                return parsed;
            }
        }

        return fallback;
    }
}
