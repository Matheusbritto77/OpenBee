namespace OpenBee.Agent.Models;

public sealed class ConversationState
{
    private readonly List<ConversationMessage> _messages = new();

    public void AddUser(string text)
    {
        Add("user", text);
    }

    public void AddAssistant(string text)
    {
        Add("assistant", text);
    }

    public string RenderForModel(int maxMessages = 12, int maxTotalChars = 4000, int maxApproxTokens = 1200)
    {
        if (_messages.Count == 0)
        {
            return "Sem historico anterior.";
        }

        var selected = _messages.TakeLast(Math.Max(1, maxMessages)).ToArray();
        var lines = new List<string>();
        var usedChars = 0;
        var usedTokens = 0;

        for (var i = selected.Length - 1; i >= 0; i--)
        {
            var line = $"{selected[i].Role}: {selected[i].Text}";
            var lineChars = line.Length + Environment.NewLine.Length;
            var lineTokens = ApproximateTokens(line);
            if (lines.Count > 0 && (usedChars + lineChars > maxTotalChars || usedTokens + lineTokens > maxApproxTokens))
            {
                break;
            }

            lines.Insert(0, line);
            usedChars += lineChars;
            usedTokens += lineTokens;
        }

        if (lines.Count == 0)
        {
            var last = selected[^1];
            var fallback = $"{last.Role}: {last.Text}";
            return fallback.Length <= maxTotalChars ? fallback : fallback[^maxTotalChars..];
        }

        return string.Join(Environment.NewLine, lines);
    }

    private void Add(string role, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _messages.Add(new ConversationMessage
        {
            Role = role.Trim().ToLowerInvariant(),
            Text = text.Trim(),
            Timestamp = DateTimeOffset.UtcNow
        });

        if (_messages.Count > 250)
        {
            _messages.RemoveAt(0);
        }
    }

    private static int ApproximateTokens(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        return Math.Max(1, (int)Math.Ceiling(text.Length / 4.0));
    }
}

public sealed class ConversationMessage
{
    public required string Role { get; init; }
    public required string Text { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
}
