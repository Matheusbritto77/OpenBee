namespace OpenBee.Agent.Configuration;

public sealed class AgentOptions
{
    // Auth Config.
    public string AuthMode { get; set; } = "api_key";
    public string CodexCliExecutable { get; set; } = string.Empty;
    public bool CodexOAuthEnabled { get; set; } = false;
    public string CodexOAuthClientId { get; set; } = string.Empty;
    public string CodexOAuthAuthorizeUrl { get; set; } = string.Empty;
    public string CodexOAuthTokenUrl { get; set; } = string.Empty;
    public string CodexOAuthScopes { get; set; } = "openid profile offline_access";
    public int CodexOAuthRedirectPort { get; set; } = 8765;
    public int CodexOAuthTimeoutSeconds { get; set; } = 180;
    public string CodexOAuthTokenStorePath { get; set; } = ".data/codex_oauth_token.json";

    public string ApiKey { get; set; } = string.Empty;
    public string ApiBaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta/openai";
    public string Model { get; set; } = "gemini-2.5-flash-preview-09-2025";
    public string Mission { get; set; } = "Operar o desktop com precisão para concluir tarefas solicitadas.";
    public int FrameIntervalMs { get; set; } = 120;
    public int FrameMaxWidth { get; set; } = 1920;
    public int FrameQuality { get; set; } = 92;
    public int LoopDelayMs { get; set; } = 700;
    public int MaxToolCallsPerTurn { get; set; } = 8;
    public int MaxTurnsPerSession { get; set; } = 300;
    public int HttpTimeoutSeconds { get; set; } = 45;
    public int MaxActionsPerMinute { get; set; } = 40;
    public bool VerboseModelText { get; set; } = true;
    public int MouseMoveDurationMs { get; set; } = 180;
    public int MouseSettleMs { get; set; } = 50;
    public int DragHoldMs { get; set; } = 60;
    public bool AllowDangerousHotkeys { get; set; } = false;
    public int MaxTypedCharacters { get; set; } = 250;
    public bool WebPanelEnabled { get; set; } = true;
    public string WebPanelHost { get; set; } = "127.0.0.1";
    public int WebPanelPort { get; set; } = 5089;
    public bool WebPanelOpenBrowserOnStart { get; set; } = false;
    public string WebPanelTitle { get; set; } = "OpenBee Control Panel";
    
    // MoltBot Node Config
    public bool MoltBotEnabled { get; set; } = false;
    public string MoltBotUrl { get; set; } = "wss://vocabulario.online";
    public string MoltBotToken { get; set; } = "";
    public string MoltBotPassword { get; set; } = "";
    public string MoltBotNodeId { get; set; } = "openbee-node-" + Environment.MachineName.ToLower();
    public string MoltBotDisplayName { get; set; } = "OpenBee Agent (" + Environment.MachineName + ")";

    // Telegram Bot Config
    public bool TelegramBotEnabled { get; set; } = false;
    public string TelegramBotToken { get; set; } = "";
    public string TelegramAllowedChatId { get; set; } = "";

    // Memory Config
    public bool MemoryEnabled { get; set; } = true;
    public string MemoryDatabasePath { get; set; } = ".data/memory.db";
    public int MemoryShortMaxMessages { get; set; } = 16;
    public int MemoryShortMaxApproxTokens { get; set; } = 1200;
    public int MemoryTopK { get; set; } = 5;
    public int MemoryContextTokenBudget { get; set; } = 2000;
    public int MemorySummaryEveryMessages { get; set; } = 24;
    public int MemoryTtlDays { get; set; } = 60;
    public double MemoryMinScore { get; set; } = 0.18;
    public double MemoryDedupSimilarity { get; set; } = 0.96;
    public string MemoryEmbeddingModel { get; set; } = "";

    // Learning / Procedural Memory Config.
    public bool LearningEnabled { get; set; } = true;
    public string LearningDatabasePath { get; set; } = ".data/learning.db";
    public string LearningEvidencePath { get; set; } = ".data/learning/evidence";
    public int LearningBaseFps { get; set; } = 2;
    public int LearningBurstFps { get; set; } = 8;
    public int LearningBurstDurationMs { get; set; } = 2500;
    public double LearningKeyframeMinHashDistance { get; set; } = 0.06;
    public int LearningMaxKeyframesPerSession { get; set; } = 120;
    public bool LearningAutoSynthesizeOnStop { get; set; } = true;
    public int LearningSynthesisMaxFrames { get; set; } = 8;
    public int ProceduralMemoryTopK { get; set; } = 3;
    public double ProceduralMemoryMinScore { get; set; } = 0.22;
    public double ProceduralConfidenceDefault { get; set; } = 0.58;
}

