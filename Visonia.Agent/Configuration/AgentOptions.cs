namespace OpenBee.Agent.Configuration;

public sealed class AgentOptions
{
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
}

