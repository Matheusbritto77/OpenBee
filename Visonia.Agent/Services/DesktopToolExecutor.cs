using System.Drawing;
using System.Globalization;
using System.Text.Json;
using OpenBee.Agent.Configuration;
using OpenBee.Agent.Models;

namespace OpenBee.Agent.Services;

public sealed class DesktopToolExecutor
{
    private const string CoordinateSpaceScreen = "screen";
    private const string CoordinateSpaceZoom = "zoom";

    private readonly AgentOptions _options;
    private readonly InputControlService _input;
    private readonly ScreenCaptureService _capture;
    private readonly ToolSafetyPolicy _safetyPolicy;
    private ZoomContext? _lastZoomContext;
    private DateTimeOffset _lastVerticalScrollAt = DateTimeOffset.MinValue;
    private int _lastVerticalScrollSign;

    private sealed class ZoomContext
    {
        public required string ZoomId { get; init; }
        public required int RegionLeft { get; init; }
        public required int RegionTop { get; init; }
        public required int RegionWidth { get; init; }
        public required int RegionHeight { get; init; }
        public required DateTimeOffset CapturedAt { get; init; }
    }

    public DesktopToolExecutor(
        AgentOptions options,
        InputControlService input,
        ScreenCaptureService capture,
        ToolSafetyPolicy safetyPolicy)
    {
        _options = options;
        _input = input;
        _capture = capture;
        _safetyPolicy = safetyPolicy;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(
        AgentToolCall toolCall,
        FrameObservation observation,
        CancellationToken cancellationToken)
    {
        using var argsDoc = ParseArguments(toolCall.ArgumentsJson);
        var args = argsDoc.RootElement;
        var normalizedName = toolCall.Name.Trim().ToLowerInvariant();

        if (!_safetyPolicy.Allow(normalizedName, args, out var safetyReason))
        {
            return Result(toolCall, new { ok = false, blocked = true, reason = safetyReason }, false);
        }

        switch (normalizedName)
        {
            case "vision_get_frames":
                return Result(toolCall, BuildFramesMetadata(observation), false);

            case "vision_zoom":
                {
                    var zx = ReadDouble(args, "x", required: true);
                    var zy = ReadDouble(args, "y", required: true);
                    var zoom = ReadInt(args, "zoom", 3);

                    var zoomFrame = _capture.CaptureZoom(zx, zy, zoom);
                    var (zCursorX, zCursorY) = zoomFrame.CursorNormalized();
                    var zoomId = Guid.NewGuid().ToString("N")[..10];
                    _lastZoomContext = new ZoomContext
                    {
                        ZoomId = zoomId,
                        RegionLeft = zoomFrame.VirtualLeft,
                        RegionTop = zoomFrame.VirtualTop,
                        RegionWidth = zoomFrame.SourceWidth,
                        RegionHeight = zoomFrame.SourceHeight,
                        CapturedAt = zoomFrame.CapturedAt
                    };

                    var (screenStepX, screenStepY) = CoordinateMapper.PixelStep(observation.Latest);
                    var (zoomStepX, zoomStepY) = CoordinateMapper.PixelStep(zoomFrame);

                    return Result(toolCall, new
                    {
                        ok = true,
                        zoom_id = zoomId,
                        zoom_level = Math.Clamp(zoom, 2, 6),
                        region_left_px = zoomFrame.VirtualLeft,
                        region_top_px = zoomFrame.VirtualTop,
                        region_width_px = zoomFrame.SourceWidth,
                        region_height_px = zoomFrame.SourceHeight,
                        captured_at = zoomFrame.CapturedAt,
                        frame_width = zoomFrame.FrameWidth,
                        frame_height = zoomFrame.FrameHeight,
                        cursor_x = zCursorX,
                        cursor_y = zCursorY,
                        pixel_step_screen_x = screenStepX,
                        pixel_step_screen_y = screenStepY,
                        pixel_step_zoom_x = zoomStepX,
                        pixel_step_zoom_y = zoomStepY,
                        image_data_url = zoomFrame.ToDataUrl(),
                        mapping = "screen_x = region_left_px + round(x * (region_width_px - 1)); screen_y = region_top_px + round(y * (region_height_px - 1))",
                        hint = "Para clicar com coordenadas do zoom, use mouse_move/mouse_click com coordinate_space='zoom', x/y do zoom e zoom_id."
                    }, false);
                }

            case "mouse_move":
                {
                    var x = ReadDouble(args, "x", required: true);
                    var y = ReadDouble(args, "y", required: true);
                    var duration = ReadInt(args, "duration_ms", _options.MouseMoveDurationMs);
                    var coordinateSpace = ReadCoordinateSpace(args);
                    var requestedZoomId = ReadString(args, "zoom_id", string.Empty);

                    var point = coordinateSpace == CoordinateSpaceZoom
                        ? ToAbsolutePointFromZoom(x, y, requestedZoomId)
                        : ToAbsolutePoint(observation, x, y);

                    var (resolvedX, resolvedY) = CoordinateMapper.ToNormalized(observation.Latest, point.X, point.Y);
                    await _input.MoveMouseSmoothAsync(point, duration, cancellationToken);

                    return Result(toolCall, new
                    {
                        ok = true,
                        requested_x = x,
                        requested_y = y,
                        requested_coordinate_space = coordinateSpace,
                        resolved_x = resolvedX,
                        resolved_y = resolvedY,
                        resolved_coordinate_space = CoordinateSpaceScreen,
                        zoom_id = coordinateSpace == CoordinateSpaceZoom ? _lastZoomContext?.ZoomId : null,
                        absolute_x = point.X,
                        absolute_y = point.Y
                    }, false);
                }

            case "mouse_click":
                {
                    var hasX = TryReadDouble(args, "x", out var x);
                    var hasY = TryReadDouble(args, "y", out var y);
                    var buttonToken = ReadString(args, "button", "left");
                    var count = ReadInt(args, "count", 1);
                    var coordinateSpace = ReadCoordinateSpace(args);
                    var requestedZoomId = ReadString(args, "zoom_id", string.Empty);

                    if (!InputControlService.TryParseMouseButton(buttonToken, out var button))
                    {
                        button = MouseButton.Left;
                    }

                    Point? movedTo = null;
                    double? resolvedX = null;
                    double? resolvedY = null;
                    if (hasX && hasY)
                    {
                        var point = coordinateSpace == CoordinateSpaceZoom
                            ? ToAbsolutePointFromZoom(x, y, requestedZoomId)
                            : ToAbsolutePoint(observation, x, y);
                        await _input.MoveMouseSmoothAsync(point, _options.MouseMoveDurationMs, cancellationToken);
                        movedTo = point;
                        var normalized = CoordinateMapper.ToNormalized(observation.Latest, point.X, point.Y);
                        resolvedX = normalized.X;
                        resolvedY = normalized.Y;
                    }

                    _input.Click(button, count);

                    return Result(
                        toolCall,
                        new
                        {
                            ok = true,
                            button = button.ToString().ToLowerInvariant(),
                            count = Math.Clamp(count, 1, 4),
                            moved = movedTo is not null,
                            requested_x = hasX ? x : (double?)null,
                            requested_y = hasY ? y : (double?)null,
                            requested_coordinate_space = hasX && hasY ? coordinateSpace : null,
                            resolved_x = resolvedX,
                            resolved_y = resolvedY,
                            resolved_coordinate_space = movedTo is not null ? CoordinateSpaceScreen : null,
                            zoom_id = coordinateSpace == CoordinateSpaceZoom ? _lastZoomContext?.ZoomId : null,
                            absolute_x = movedTo?.X,
                            absolute_y = movedTo?.Y
                        },
                        false);
                }

            case "mouse_down":
                {
                    var buttonToken = ReadString(args, "button", "left");
                    _ = InputControlService.TryParseMouseButton(buttonToken, out var button);
                    _input.MouseDown(button);
                    return Result(toolCall, new { ok = true, button = button.ToString().ToLowerInvariant() }, false);
                }

            case "mouse_up":
                {
                    var buttonToken = ReadString(args, "button", "left");
                    _ = InputControlService.TryParseMouseButton(buttonToken, out var button);
                    _input.MouseUp(button);
                    return Result(toolCall, new { ok = true, button = button.ToString().ToLowerInvariant() }, false);
                }

            case "mouse_drag":
                {
                    var fromX = ReadDouble(args, "from_x", required: true);
                    var fromY = ReadDouble(args, "from_y", required: true);
                    var toX = ReadDouble(args, "to_x", required: true);
                    var toY = ReadDouble(args, "to_y", required: true);
                    var duration = ReadInt(args, "duration_ms", Math.Max(260, _options.MouseMoveDurationMs + 100));

                    var start = ToAbsolutePoint(observation, fromX, fromY);
                    var end = ToAbsolutePoint(observation, toX, toY);
                    await _input.DragAsync(start, end, duration, _options.DragHoldMs, cancellationToken);

                    return Result(
                        toolCall,
                        new
                        {
                            ok = true,
                            start_x = start.X,
                            start_y = start.Y,
                            end_x = end.X,
                            end_y = end.Y
                        },
                        false);
                }

            case "mouse_scroll":
                {
                    var requestedDelta = ReadInt(args, "delta", 0);
                    var axis = ReadString(args, "axis", "vertical").Trim().ToLowerInvariant();
                    var hasX = TryReadDouble(args, "x", out var x);
                    var hasY = TryReadDouble(args, "y", out var y);
                    var coordinateSpace = ReadCoordinateSpace(args);
                    var requestedZoomId = ReadString(args, "zoom_id", string.Empty);
                    var ensureFocus = ReadBool(args, "ensure_focus", true);
                    var repeat = Math.Clamp(ReadInt(args, "repeat", 1), 1, 30);
                    var stepDelayMs = Math.Clamp(ReadInt(args, "step_delay_ms", 40), 0, 1000);
                    var forceReverse = ReadBool(args, "force_reverse", false);

                    if (requestedDelta == 0)
                    {
                        return Result(toolCall, new { ok = false, error = "delta nao pode ser zero" }, false);
                    }

                    var delta = NormalizeWheelDelta(requestedDelta);
                    var stabilizedDirection = false;
                    Point? movedTo = null;
                    double? resolvedX = null;
                    double? resolvedY = null;

                    if (hasX && hasY)
                    {
                        var point = coordinateSpace == CoordinateSpaceZoom
                            ? ToAbsolutePointFromZoom(x, y, requestedZoomId)
                            : ToAbsolutePoint(observation, x, y);
                        await _input.MoveMouseSmoothAsync(point, _options.MouseMoveDurationMs, cancellationToken);
                        movedTo = point;
                        var normalized = CoordinateMapper.ToNormalized(observation.Latest, point.X, point.Y);
                        resolvedX = normalized.X;
                        resolvedY = normalized.Y;
                    }

                    if (ensureFocus)
                    {
                        _input.Click(MouseButton.Left, 1);
                    }

                    if (axis == "horizontal")
                    {
                        for (var i = 0; i < repeat; i++)
                        {
                            _input.ScrollHorizontal(delta);
                            if (stepDelayMs > 0 && i + 1 < repeat)
                            {
                                await Task.Delay(stepDelayMs, cancellationToken);
                            }
                        }
                    }
                    else
                    {
                        var now = DateTimeOffset.UtcNow;
                        var currentSign = Math.Sign(delta);
                        if (currentSign != 0
                            && _lastVerticalScrollSign != 0
                            && currentSign != _lastVerticalScrollSign
                            && !forceReverse
                            && (now - _lastVerticalScrollAt).TotalSeconds <= 6)
                        {
                            // Evita alternancia imediata de direcao (sobe/desce) que faz o agente "se perder".
                            delta = Math.Abs(delta) * _lastVerticalScrollSign;
                            stabilizedDirection = true;
                        }

                        for (var i = 0; i < repeat; i++)
                        {
                            _input.ScrollVertical(delta);
                            if (stepDelayMs > 0 && i + 1 < repeat)
                            {
                                await Task.Delay(stepDelayMs, cancellationToken);
                            }
                        }

                        _lastVerticalScrollSign = Math.Sign(delta);
                        _lastVerticalScrollAt = now;
                        axis = "vertical";
                    }

                    return Result(
                        toolCall,
                        new
                        {
                            ok = true,
                            axis,
                            requested_delta = requestedDelta,
                            applied_delta = delta,
                            repeat,
                            step_delay_ms = stepDelayMs,
                            applied_total_delta = delta * repeat,
                            stabilized_direction = stabilizedDirection,
                            force_reverse = forceReverse,
                            ensure_focus = ensureFocus,
                            moved = movedTo is not null,
                            requested_x = hasX ? x : (double?)null,
                            requested_y = hasY ? y : (double?)null,
                            requested_coordinate_space = hasX && hasY ? coordinateSpace : null,
                            resolved_x = resolvedX,
                            resolved_y = resolvedY,
                            resolved_coordinate_space = movedTo is not null ? CoordinateSpaceScreen : null,
                            zoom_id = coordinateSpace == CoordinateSpaceZoom ? _lastZoomContext?.ZoomId : null,
                            absolute_x = movedTo?.X,
                            absolute_y = movedTo?.Y
                        },
                        false);
                }

            case "keyboard_type":
                {
                    var text = ReadString(args, "text", string.Empty);
                    if (text.Length > _options.MaxTypedCharacters)
                    {
                        text = text[.._options.MaxTypedCharacters];
                    }

                    _input.TypeText(text);
                    return Result(toolCall, new { ok = true, typed_length = text.Length }, false);
                }

            case "keyboard_hotkey":
                {
                    var keys = ReadStringArray(args, "keys");
                    _input.SendHotkey(keys);
                    return Result(toolCall, new { ok = true, keys }, false);
                }

            case "keyboard_key":
                {
                    var key = ReadString(args, "key", string.Empty);
                    var mode = ReadString(args, "mode", "press").Trim().ToLowerInvariant();
                    var success = mode switch
                    {
                        "down" => _input.TryPressKey(key, keyDownOnly: true, keyUpOnly: false),
                        "up" => _input.TryPressKey(key, keyDownOnly: false, keyUpOnly: true),
                        _ => _input.TryPressKey(key, keyDownOnly: false, keyUpOnly: false)
                    };

                    return Result(toolCall, new { ok = success, key, mode }, false);
                }

            case "wait":
                {
                    var waitMs = Math.Clamp(ReadInt(args, "ms", _options.LoopDelayMs), 50, 6000);
                    await Task.Delay(waitMs, cancellationToken);
                    return Result(toolCall, new { ok = true, waited_ms = waitMs }, false);
                }

            case "finish_task":
                {
                    var summary = ReadString(args, "summary", "tarefa concluida");
                    return Result(toolCall, new { ok = true, summary }, true);
                }
        }

        return Result(toolCall, new { ok = false, error = $"tool desconhecida: {toolCall.Name}" }, false);
    }

    private static JsonDocument ParseArguments(string argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            return JsonDocument.Parse("{}");
        }

        try
        {
            return JsonDocument.Parse(argumentsJson);
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}");
        }
    }

    private static object BuildFramesMetadata(FrameObservation observation)
    {
        var frames = observation.Frames
            .Select((frame, index) =>
            {
                var (x, y) = frame.CursorNormalized();
                var (pixelStepX, pixelStepY) = CoordinateMapper.PixelStep(frame);
                return new
                {
                    index,
                    frame_width = frame.FrameWidth,
                    frame_height = frame.FrameHeight,
                    source_width = frame.SourceWidth,
                    source_height = frame.SourceHeight,
                    captured_at = frame.CapturedAt,
                    cursor_abs_x = frame.CursorX,
                    cursor_abs_y = frame.CursorY,
                    cursor_x = x,
                    cursor_y = y,
                    pixel_step_x = pixelStepX,
                    pixel_step_y = pixelStepY
                };
            })
            .ToArray();

        return new
        {
            ok = true,
            frame_count = frames.Length,
            frames
        };
    }

    private static ToolExecutionResult Result(AgentToolCall call, object payload, bool finish)
    {
        return new ToolExecutionResult
        {
            CallId = call.CallId,
            Name = call.Name,
            OutputJson = JsonSerializer.Serialize(payload),
            RequestedFinish = finish
        };
    }

    private static Point ToAbsolutePoint(FrameObservation observation, double x, double y)
    {
        return CoordinateMapper.ToAbsolute(observation.Latest, x, y);
    }

    private Point ToAbsolutePointFromZoom(double x, double y, string requestedZoomId)
    {
        if (_lastZoomContext is null)
        {
            throw new InvalidOperationException("coordinate_space='zoom' requer vision_zoom antes de mouse_move/mouse_click.");
        }

        if (!string.IsNullOrWhiteSpace(requestedZoomId)
            && !string.Equals(requestedZoomId.Trim(), _lastZoomContext.ZoomId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"zoom_id '{requestedZoomId}' nao corresponde ao ultimo vision_zoom ('{_lastZoomContext.ZoomId}').");
        }

        var nx = Math.Clamp(x, 0.0, 1.0);
        var ny = Math.Clamp(y, 0.0, 1.0);

        var absoluteX = _lastZoomContext.RegionLeft + (int)Math.Round(nx * Math.Max(0, _lastZoomContext.RegionWidth - 1));
        var absoluteY = _lastZoomContext.RegionTop + (int)Math.Round(ny * Math.Max(0, _lastZoomContext.RegionHeight - 1));
        return new Point(absoluteX, absoluteY);
    }

    private static string ReadCoordinateSpace(JsonElement node)
    {
        var token = ReadString(node, "coordinate_space", CoordinateSpaceScreen).Trim().ToLowerInvariant();
        return token == CoordinateSpaceZoom ? CoordinateSpaceZoom : CoordinateSpaceScreen;
    }

    private static string ReadString(JsonElement node, string propertyName, string fallback)
    {
        if (node.TryGetProperty(propertyName, out var child) && child.ValueKind == JsonValueKind.String)
        {
            var value = child.GetString();
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        return fallback;
    }

    private static bool ReadBool(JsonElement node, string propertyName, bool fallback)
    {
        if (!node.TryGetProperty(propertyName, out var child))
        {
            return fallback;
        }

        if (child.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return child.GetBoolean();
        }

        if (child.ValueKind == JsonValueKind.String
            && bool.TryParse(child.GetString(), out var parsed))
        {
            return parsed;
        }

        return fallback;
    }

    private static int ReadInt(JsonElement node, string propertyName, int fallback)
    {
        if (node.TryGetProperty(propertyName, out var child))
        {
            if (child.ValueKind == JsonValueKind.Number && child.TryGetInt32(out var numeric))
            {
                return numeric;
            }

            if (child.ValueKind == JsonValueKind.String
                && int.TryParse(child.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out numeric))
            {
                return numeric;
            }
        }

        return fallback;
    }

    private static double ReadDouble(JsonElement node, string propertyName, bool required)
    {
        if (TryReadDouble(node, propertyName, out var value))
        {
            return value;
        }

        if (required)
        {
            throw new InvalidOperationException($"Parametro obrigatorio ausente: {propertyName}");
        }

        return 0;
    }

    private static bool TryReadDouble(JsonElement node, string propertyName, out double value)
    {
        value = 0;
        if (!node.TryGetProperty(propertyName, out var child))
        {
            return false;
        }

        if (child.ValueKind == JsonValueKind.Number && child.TryGetDouble(out value))
        {
            value = Math.Clamp(value, 0, 1);
            return true;
        }

        if (child.ValueKind == JsonValueKind.String
            && double.TryParse(child.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            value = Math.Clamp(value, 0, 1);
            return true;
        }

        return false;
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
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => text.Trim())
            .ToArray();
    }

    private static int NormalizeWheelDelta(int delta)
    {
        var sign = Math.Sign(delta);
        var magnitude = Math.Abs(delta);
        var ticks = Math.Max(1, (int)Math.Round(magnitude / 120.0, MidpointRounding.AwayFromZero));
        return sign * ticks * 120;
    }
}
