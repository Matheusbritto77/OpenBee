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

    public string RenderForModel(int maxMessages = 12, int maxTotalChars = 4000)
    {
        if (_messages.Count == 0)
        {
            return "Sem historico anterior.";
        }

        var selected = _messages.TakeLast(Math.Max(1, maxMessages)).ToArray();
        var lines = selected
            .Select(message => $"{message.Role}: {message.Text}")
            .ToList();

        var output = string.Join(Environment.NewLine, lines);
        if (output.Length <= maxTotalChars)
        {
            return output;
        }

        return output[^maxTotalChars..];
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

        if (_messages.Count > 50)
        {
            _messages.RemoveAt(0);
        }
    }
}

public sealed class ConversationMessage
{
    public required string Role { get; init; }
    public required string Text { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
}
