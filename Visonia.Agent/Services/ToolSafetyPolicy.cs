using System.Text.Json;
using OpenBee.Agent.Configuration;

namespace OpenBee.Agent.Services;

public sealed class ToolSafetyPolicy
{
    private static readonly HashSet<string> NonActionTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "vision_get_frames",
        "vision_zoom",
        "wait",
        "finish_task"
    };

    private static readonly string[] DangerousHotkeyPatterns =
    {
        "ALT+F4",
        "CTRL+ALT+DELETE",
        "WIN+R",
        "WIN+X"
    };

    private readonly AgentOptions _options;
    private readonly Queue<DateTimeOffset> _actionTimestamps = new();

    public ToolSafetyPolicy(AgentOptions options)
    {
        _options = options;
    }

    public bool Allow(string toolName, JsonElement args, out string reason)
    {
        reason = "ok";

        if (string.Equals(toolName, "keyboard_type", StringComparison.OrdinalIgnoreCase))
        {
            var text = ReadString(args, "text");
            if (string.IsNullOrWhiteSpace(text))
            {
                reason = "texto vazio em keyboard_type";
                return false;
            }

            if (text.Length > _options.MaxTypedCharacters)
            {
                reason = $"texto acima do limite ({_options.MaxTypedCharacters})";
                return false;
            }
        }

        if (string.Equals(toolName, "keyboard_hotkey", StringComparison.OrdinalIgnoreCase) && !_options.AllowDangerousHotkeys)
        {
            var keys = ReadStringArray(args, "keys");
            if (LooksDangerousHotkey(keys))
            {
                reason = "atalho perigoso bloqueado";
                return false;
            }
        }

        if (!NonActionTools.Contains(toolName))
        {
            var now = DateTimeOffset.UtcNow;
            CleanupOldActions(now);

            if (_options.MaxActionsPerMinute > 0 && _actionTimestamps.Count >= _options.MaxActionsPerMinute)
            {
                reason = "limite de acoes por minuto atingido";
                return false;
            }

            _actionTimestamps.Enqueue(now);
        }

        return true;
    }

    private void CleanupOldActions(DateTimeOffset now)
    {
        while (_actionTimestamps.TryPeek(out var oldest))
        {
            if ((now - oldest).TotalSeconds <= 60)
            {
                break;
            }

            _actionTimestamps.Dequeue();
        }
    }

    private static bool LooksDangerousHotkey(IEnumerable<string> keys)
    {
        var tokens = keys
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim().ToUpperInvariant())
            .ToArray();

        if (tokens.Length == 0)
        {
            return false;
        }

        var candidate = string.Join('+', tokens.OrderBy(k => k, StringComparer.Ordinal));

        foreach (var pattern in DangerousHotkeyPatterns)
        {
            var normalizedPattern = string.Join(
                '+',
                pattern.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(k => k.ToUpperInvariant())
                    .OrderBy(k => k, StringComparer.Ordinal));

            if (candidate == normalizedPattern)
            {
                return true;
            }
        }

        return false;
    }

    private static string ReadString(JsonElement node, string propertyName)
    {
        if (node.TryGetProperty(propertyName, out var child) && child.ValueKind == JsonValueKind.String)
        {
            return child.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement node, string propertyName)
    {
        if (!node.TryGetProperty(propertyName, out var child) || child.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return child.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString() ?? string.Empty)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();
    }
}
