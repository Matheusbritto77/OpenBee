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
        ValidateAuthConfiguration(options);

        return options;
    }

    private static void ApplyJsonValues(JsonElement node, AgentOptions options)
    {
        options.AuthMode = ReadString(node, nameof(options.AuthMode), options.AuthMode);
        options.CodexCliExecutable = ReadString(node, nameof(options.CodexCliExecutable), options.CodexCliExecutable);
        options.CodexOAuthEnabled = ReadBool(node, nameof(options.CodexOAuthEnabled), options.CodexOAuthEnabled);
        options.CodexOAuthClientId = ReadString(node, nameof(options.CodexOAuthClientId), options.CodexOAuthClientId);
        options.CodexOAuthAuthorizeUrl = ReadString(node, nameof(options.CodexOAuthAuthorizeUrl), options.CodexOAuthAuthorizeUrl);
        options.CodexOAuthTokenUrl = ReadString(node, nameof(options.CodexOAuthTokenUrl), options.CodexOAuthTokenUrl);
        options.CodexOAuthScopes = ReadString(node, nameof(options.CodexOAuthScopes), options.CodexOAuthScopes);
        options.CodexOAuthRedirectPort = ReadInt(node, nameof(options.CodexOAuthRedirectPort), options.CodexOAuthRedirectPort);
        options.CodexOAuthTimeoutSeconds = ReadInt(node, nameof(options.CodexOAuthTimeoutSeconds), options.CodexOAuthTimeoutSeconds);
        options.CodexOAuthTokenStorePath = ReadString(node, nameof(options.CodexOAuthTokenStorePath), options.CodexOAuthTokenStorePath);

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
        options.WebPanelEnabled = ReadBool(node, nameof(options.WebPanelEnabled), options.WebPanelEnabled);
        options.WebPanelHost = ReadString(node, nameof(options.WebPanelHost), options.WebPanelHost);
        options.WebPanelPort = ReadInt(node, nameof(options.WebPanelPort), options.WebPanelPort);
        options.WebPanelOpenBrowserOnStart = ReadBool(node, nameof(options.WebPanelOpenBrowserOnStart), options.WebPanelOpenBrowserOnStart);
        options.WebPanelTitle = ReadString(node, nameof(options.WebPanelTitle), options.WebPanelTitle);
        options.MoltBotEnabled = ReadBool(node, nameof(options.MoltBotEnabled), options.MoltBotEnabled);
        options.MoltBotUrl = ReadString(node, nameof(options.MoltBotUrl), options.MoltBotUrl);
        options.MoltBotToken = ReadString(node, nameof(options.MoltBotToken), options.MoltBotToken);
        options.MoltBotPassword = ReadString(node, nameof(options.MoltBotPassword), options.MoltBotPassword);
        options.MoltBotNodeId = ReadString(node, nameof(options.MoltBotNodeId), options.MoltBotNodeId);
        options.MoltBotDisplayName = ReadString(node, nameof(options.MoltBotDisplayName), options.MoltBotDisplayName);
        options.TelegramBotEnabled = ReadBool(node, nameof(options.TelegramBotEnabled), options.TelegramBotEnabled);
        options.TelegramBotToken = ReadString(node, nameof(options.TelegramBotToken), options.TelegramBotToken);
        options.TelegramAllowedChatId = ReadString(node, nameof(options.TelegramAllowedChatId), options.TelegramAllowedChatId);
        options.MemoryEnabled = ReadBool(node, nameof(options.MemoryEnabled), options.MemoryEnabled);
        options.MemoryDatabasePath = ReadString(node, nameof(options.MemoryDatabasePath), options.MemoryDatabasePath);
        options.MemoryShortMaxMessages = ReadInt(node, nameof(options.MemoryShortMaxMessages), options.MemoryShortMaxMessages);
        options.MemoryShortMaxApproxTokens = ReadInt(node, nameof(options.MemoryShortMaxApproxTokens), options.MemoryShortMaxApproxTokens);
        options.MemoryTopK = ReadInt(node, nameof(options.MemoryTopK), options.MemoryTopK);
        options.MemoryContextTokenBudget = ReadInt(node, nameof(options.MemoryContextTokenBudget), options.MemoryContextTokenBudget);
        options.MemorySummaryEveryMessages = ReadInt(node, nameof(options.MemorySummaryEveryMessages), options.MemorySummaryEveryMessages);
        options.MemoryTtlDays = ReadInt(node, nameof(options.MemoryTtlDays), options.MemoryTtlDays);
        options.MemoryMinScore = ReadDouble(node, nameof(options.MemoryMinScore), options.MemoryMinScore);
        options.MemoryDedupSimilarity = ReadDouble(node, nameof(options.MemoryDedupSimilarity), options.MemoryDedupSimilarity);
        options.MemoryEmbeddingModel = ReadString(node, nameof(options.MemoryEmbeddingModel), options.MemoryEmbeddingModel);
        options.LearningEnabled = ReadBool(node, nameof(options.LearningEnabled), options.LearningEnabled);
        options.LearningDatabasePath = ReadString(node, nameof(options.LearningDatabasePath), options.LearningDatabasePath);
        options.LearningEvidencePath = ReadString(node, nameof(options.LearningEvidencePath), options.LearningEvidencePath);
        options.LearningBaseFps = ReadInt(node, nameof(options.LearningBaseFps), options.LearningBaseFps);
        options.LearningBurstFps = ReadInt(node, nameof(options.LearningBurstFps), options.LearningBurstFps);
        options.LearningBurstDurationMs = ReadInt(node, nameof(options.LearningBurstDurationMs), options.LearningBurstDurationMs);
        options.LearningKeyframeMinHashDistance = ReadDouble(node, nameof(options.LearningKeyframeMinHashDistance), options.LearningKeyframeMinHashDistance);
        options.LearningMaxKeyframesPerSession = ReadInt(node, nameof(options.LearningMaxKeyframesPerSession), options.LearningMaxKeyframesPerSession);
        options.LearningAutoSynthesizeOnStop = ReadBool(node, nameof(options.LearningAutoSynthesizeOnStop), options.LearningAutoSynthesizeOnStop);
        options.LearningSynthesisMaxFrames = ReadInt(node, nameof(options.LearningSynthesisMaxFrames), options.LearningSynthesisMaxFrames);
        options.ProceduralMemoryTopK = ReadInt(node, nameof(options.ProceduralMemoryTopK), options.ProceduralMemoryTopK);
        options.ProceduralMemoryMinScore = ReadDouble(node, nameof(options.ProceduralMemoryMinScore), options.ProceduralMemoryMinScore);
        options.ProceduralConfidenceDefault = ReadDouble(node, nameof(options.ProceduralConfidenceDefault), options.ProceduralConfidenceDefault);
    }

    private static void ApplyEnvironmentOverrides(AgentOptions options)
    {
        var apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        var geminiApiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        var authMode = Environment.GetEnvironmentVariable("OPENBEE_AUTH_MODE");
        var codexCliExecutable = Environment.GetEnvironmentVariable("CODEX_CLI_EXECUTABLE");
        var codexOAuthEnabled = Environment.GetEnvironmentVariable("CODEX_OAUTH_ENABLED");
        var codexOAuthClientId = Environment.GetEnvironmentVariable("CODEX_OAUTH_CLIENT_ID");
        var codexOAuthAuthorizeUrl = Environment.GetEnvironmentVariable("CODEX_OAUTH_AUTHORIZE_URL");
        var codexOAuthTokenUrl = Environment.GetEnvironmentVariable("CODEX_OAUTH_TOKEN_URL");
        var codexOAuthScopes = Environment.GetEnvironmentVariable("CODEX_OAUTH_SCOPES");
        var codexOAuthRedirectPort = Environment.GetEnvironmentVariable("CODEX_OAUTH_REDIRECT_PORT");
        var codexOAuthTimeoutSeconds = Environment.GetEnvironmentVariable("CODEX_OAUTH_TIMEOUT_SECONDS");
        var codexOAuthTokenStorePath = Environment.GetEnvironmentVariable("CODEX_OAUTH_TOKEN_STORE_PATH");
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
        var memoryEnabled = Environment.GetEnvironmentVariable("MEMORY_ENABLED");
        var memoryDatabasePath = Environment.GetEnvironmentVariable("MEMORY_DATABASE_PATH");
        var memoryEmbeddingModel = Environment.GetEnvironmentVariable("MEMORY_EMBEDDING_MODEL");
        var webPanelEnabled = Environment.GetEnvironmentVariable("WEB_PANEL_ENABLED");
        var webPanelHost = Environment.GetEnvironmentVariable("WEB_PANEL_HOST");
        var webPanelPort = Environment.GetEnvironmentVariable("WEB_PANEL_PORT");
        var webPanelOpenBrowserOnStart = Environment.GetEnvironmentVariable("WEB_PANEL_OPEN_BROWSER_ON_START");
        var webPanelTitle = Environment.GetEnvironmentVariable("WEB_PANEL_TITLE");
        var learningEnabled = Environment.GetEnvironmentVariable("LEARNING_ENABLED");
        var learningDatabasePath = Environment.GetEnvironmentVariable("LEARNING_DATABASE_PATH");
        var learningEvidencePath = Environment.GetEnvironmentVariable("LEARNING_EVIDENCE_PATH");
        var learningBaseFps = Environment.GetEnvironmentVariable("LEARNING_BASE_FPS");
        var learningBurstFps = Environment.GetEnvironmentVariable("LEARNING_BURST_FPS");
        var learningBurstDurationMs = Environment.GetEnvironmentVariable("LEARNING_BURST_DURATION_MS");
        var learningKeyframeMinHashDistance = Environment.GetEnvironmentVariable("LEARNING_KEYFRAME_MIN_HASH_DISTANCE");
        var learningMaxKeyframesPerSession = Environment.GetEnvironmentVariable("LEARNING_MAX_KEYFRAMES_PER_SESSION");
        var learningAutoSynthesizeOnStop = Environment.GetEnvironmentVariable("LEARNING_AUTO_SYNTHESIZE_ON_STOP");
        var learningSynthesisMaxFrames = Environment.GetEnvironmentVariable("LEARNING_SYNTHESIS_MAX_FRAMES");
        var proceduralMemoryTopK = Environment.GetEnvironmentVariable("PROCEDURAL_MEMORY_TOP_K");
        var proceduralMemoryMinScore = Environment.GetEnvironmentVariable("PROCEDURAL_MEMORY_MIN_SCORE");
        var proceduralConfidenceDefault = Environment.GetEnvironmentVariable("PROCEDURAL_CONFIDENCE_DEFAULT");

        if (!string.IsNullOrWhiteSpace(authMode))
        {
            options.AuthMode = authMode.Trim();
        }

        if (!string.IsNullOrWhiteSpace(codexCliExecutable))
        {
            options.CodexCliExecutable = codexCliExecutable.Trim();
        }

        if (!string.IsNullOrWhiteSpace(codexOAuthEnabled) && bool.TryParse(codexOAuthEnabled, out var parsedCodexOAuthEnabled))
        {
            options.CodexOAuthEnabled = parsedCodexOAuthEnabled;
        }

        if (!string.IsNullOrWhiteSpace(codexOAuthClientId))
        {
            options.CodexOAuthClientId = codexOAuthClientId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(codexOAuthAuthorizeUrl))
        {
            options.CodexOAuthAuthorizeUrl = codexOAuthAuthorizeUrl.Trim();
        }

        if (!string.IsNullOrWhiteSpace(codexOAuthTokenUrl))
        {
            options.CodexOAuthTokenUrl = codexOAuthTokenUrl.Trim();
        }

        if (!string.IsNullOrWhiteSpace(codexOAuthScopes))
        {
            options.CodexOAuthScopes = codexOAuthScopes.Trim();
        }

        if (!string.IsNullOrWhiteSpace(codexOAuthRedirectPort) && int.TryParse(codexOAuthRedirectPort, out var parsedCodexOAuthRedirectPort))
        {
            options.CodexOAuthRedirectPort = parsedCodexOAuthRedirectPort;
        }

        if (!string.IsNullOrWhiteSpace(codexOAuthTimeoutSeconds) && int.TryParse(codexOAuthTimeoutSeconds, out var parsedCodexOAuthTimeoutSeconds))
        {
            options.CodexOAuthTimeoutSeconds = parsedCodexOAuthTimeoutSeconds;
        }

        if (!string.IsNullOrWhiteSpace(codexOAuthTokenStorePath))
        {
            options.CodexOAuthTokenStorePath = codexOAuthTokenStorePath.Trim();
        }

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

        if (!string.IsNullOrWhiteSpace(memoryEnabled) && bool.TryParse(memoryEnabled, out var enabledMemory))
        {
            options.MemoryEnabled = enabledMemory;
        }

        if (!string.IsNullOrWhiteSpace(memoryDatabasePath))
        {
            options.MemoryDatabasePath = memoryDatabasePath.Trim();
        }

        if (!string.IsNullOrWhiteSpace(memoryEmbeddingModel))
        {
            options.MemoryEmbeddingModel = memoryEmbeddingModel.Trim();
        }

        if (!string.IsNullOrWhiteSpace(webPanelEnabled) && bool.TryParse(webPanelEnabled, out var parsedWebPanelEnabled))
        {
            options.WebPanelEnabled = parsedWebPanelEnabled;
        }

        if (!string.IsNullOrWhiteSpace(webPanelHost))
        {
            options.WebPanelHost = webPanelHost.Trim();
        }

        if (!string.IsNullOrWhiteSpace(webPanelPort) && int.TryParse(webPanelPort, out var parsedWebPanelPort))
        {
            options.WebPanelPort = parsedWebPanelPort;
        }

        if (!string.IsNullOrWhiteSpace(webPanelOpenBrowserOnStart)
            && bool.TryParse(webPanelOpenBrowserOnStart, out var parsedWebPanelOpenBrowserOnStart))
        {
            options.WebPanelOpenBrowserOnStart = parsedWebPanelOpenBrowserOnStart;
        }

        if (!string.IsNullOrWhiteSpace(webPanelTitle))
        {
            options.WebPanelTitle = webPanelTitle.Trim();
        }

        if (!string.IsNullOrWhiteSpace(learningEnabled) && bool.TryParse(learningEnabled, out var enabledLearning))
        {
            options.LearningEnabled = enabledLearning;
        }

        if (!string.IsNullOrWhiteSpace(learningDatabasePath))
        {
            options.LearningDatabasePath = learningDatabasePath.Trim();
        }

        if (!string.IsNullOrWhiteSpace(learningEvidencePath))
        {
            options.LearningEvidencePath = learningEvidencePath.Trim();
        }

        if (!string.IsNullOrWhiteSpace(learningBaseFps) && int.TryParse(learningBaseFps, out var parsedLearningBaseFps))
        {
            options.LearningBaseFps = parsedLearningBaseFps;
        }

        if (!string.IsNullOrWhiteSpace(learningBurstFps) && int.TryParse(learningBurstFps, out var parsedLearningBurstFps))
        {
            options.LearningBurstFps = parsedLearningBurstFps;
        }

        if (!string.IsNullOrWhiteSpace(learningBurstDurationMs) && int.TryParse(learningBurstDurationMs, out var parsedLearningBurstDurationMs))
        {
            options.LearningBurstDurationMs = parsedLearningBurstDurationMs;
        }

        if (!string.IsNullOrWhiteSpace(learningKeyframeMinHashDistance)
            && double.TryParse(learningKeyframeMinHashDistance, out var parsedLearningKeyframeMinHashDistance))
        {
            options.LearningKeyframeMinHashDistance = parsedLearningKeyframeMinHashDistance;
        }

        if (!string.IsNullOrWhiteSpace(learningMaxKeyframesPerSession)
            && int.TryParse(learningMaxKeyframesPerSession, out var parsedLearningMaxKeyframesPerSession))
        {
            options.LearningMaxKeyframesPerSession = parsedLearningMaxKeyframesPerSession;
        }

        if (!string.IsNullOrWhiteSpace(learningAutoSynthesizeOnStop)
            && bool.TryParse(learningAutoSynthesizeOnStop, out var parsedLearningAutoSynthesizeOnStop))
        {
            options.LearningAutoSynthesizeOnStop = parsedLearningAutoSynthesizeOnStop;
        }

        if (!string.IsNullOrWhiteSpace(learningSynthesisMaxFrames)
            && int.TryParse(learningSynthesisMaxFrames, out var parsedLearningSynthesisMaxFrames))
        {
            options.LearningSynthesisMaxFrames = parsedLearningSynthesisMaxFrames;
        }

        if (!string.IsNullOrWhiteSpace(proceduralMemoryTopK) && int.TryParse(proceduralMemoryTopK, out var parsedProceduralMemoryTopK))
        {
            options.ProceduralMemoryTopK = parsedProceduralMemoryTopK;
        }

        if (!string.IsNullOrWhiteSpace(proceduralMemoryMinScore)
            && double.TryParse(proceduralMemoryMinScore, out var parsedProceduralMemoryMinScore))
        {
            options.ProceduralMemoryMinScore = parsedProceduralMemoryMinScore;
        }

        if (!string.IsNullOrWhiteSpace(proceduralConfidenceDefault)
            && double.TryParse(proceduralConfidenceDefault, out var parsedProceduralConfidenceDefault))
        {
            options.ProceduralConfidenceDefault = parsedProceduralConfidenceDefault;
        }
    }

    private static void ValidateAuthConfiguration(AgentOptions options)
    {
        var authMode = (options.AuthMode ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(authMode))
        {
            authMode = options.CodexOAuthEnabled ? "codex_oauth2" : "api_key";
        }

        options.AuthMode = authMode;

        var hasApiKey = !string.IsNullOrWhiteSpace(options.ApiKey);
        var hasCodexOAuth = options.CodexOAuthEnabled || authMode == "codex_oauth2";
        var hasCodexCli = authMode == "codex_cli";

        if (hasApiKey && (hasCodexOAuth || hasCodexCli))
        {
            throw new InvalidOperationException(
                "Conflito: ApiKey e modo Codex ativos ao mesmo tempo. " +
                "Defina apenas um em Agent.AuthMode ('api_key', 'codex_oauth2' ou 'codex_cli') no appsettings.json.");
        }

        if (authMode is not ("api_key" or "codex_oauth2" or "codex_cli"))
        {
            throw new InvalidOperationException(
                $"Agent.AuthMode invalido: '{options.AuthMode}'. Use 'api_key', 'codex_oauth2' ou 'codex_cli'.");
        }

        if (authMode == "api_key")
        {
            options.CodexOAuthEnabled = false;
            if (string.IsNullOrWhiteSpace(options.ApiKey))
            {
                throw new InvalidOperationException("Defina OPENAI_API_KEY/GEMINI_API_KEY ou Agent.ApiKey para AuthMode='api_key'.");
            }

            return;
        }

        if (authMode == "codex_cli")
        {
            options.CodexOAuthEnabled = false;
            options.ApiKey = string.Empty;
            return;
        }

        options.CodexOAuthEnabled = true;

        if (string.IsNullOrWhiteSpace(options.CodexOAuthClientId)
            || string.IsNullOrWhiteSpace(options.CodexOAuthAuthorizeUrl)
            || string.IsNullOrWhiteSpace(options.CodexOAuthTokenUrl))
        {
            throw new InvalidOperationException(
                "AuthMode='codex_oauth2' requer Agent.CodexOAuthClientId, Agent.CodexOAuthAuthorizeUrl e Agent.CodexOAuthTokenUrl.");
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

    private static double ReadDouble(JsonElement node, string propertyName, double fallback)
    {
        if (node.TryGetProperty(propertyName, out var value))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var parsed))
            {
                return parsed;
            }

            if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), out parsed))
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
