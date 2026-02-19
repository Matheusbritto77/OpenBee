using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using OpenBee.Agent.Configuration;

namespace OpenBee.Agent.Services;

public sealed class InputControlService : IDisposable
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint MouseeventfLeftDown = 0x0002;
    private const uint MouseeventfLeftUp = 0x0004;
    private const uint MouseeventfRightDown = 0x0008;
    private const uint MouseeventfRightUp = 0x0010;
    private const uint MouseeventfMiddleDown = 0x0020;
    private const uint MouseeventfMiddleUp = 0x0040;
    private const uint MouseeventfWheel = 0x0800;
    private const uint MouseeventfHWheel = 0x01000;

    private const uint KeyeventfKeyUp = 0x0002;
    private const uint KeyeventfUnicode = 0x0004;

    private static bool _messageFilterApplied;
    private const int InterClickDelayMs = 70;
    private const int RightClickHoldMs = 45;
    private const int WheelStep = 120;
    private const int WheelStepDelayMs = 12;

    private static readonly Dictionary<string, ushort> KnownVirtualKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CTRL"] = 0x11,
        ["CONTROL"] = 0x11,
        ["SHIFT"] = 0x10,
        ["ALT"] = 0x12,
        ["WIN"] = 0x5B,
        ["WINDOWS"] = 0x5B,
        ["ENTER"] = 0x0D,
        ["TAB"] = 0x09,
        ["ESC"] = 0x1B,
        ["ESCAPE"] = 0x1B,
        ["SPACE"] = 0x20,
        ["BACKSPACE"] = 0x08,
        ["DELETE"] = 0x2E,
        ["HOME"] = 0x24,
        ["END"] = 0x23,
        ["PGUP"] = 0x21,
        ["PAGEUP"] = 0x21,
        ["PGDN"] = 0x22,
        ["PAGEDOWN"] = 0x22,
        ["UP"] = 0x26,
        ["DOWN"] = 0x28,
        ["LEFT"] = 0x25,
        ["RIGHT"] = 0x27,
        ["INSERT"] = 0x2D,
        ["CAPSLOCK"] = 0x14,
        ["NUMLOCK"] = 0x90,
        ["PRINTSCREEN"] = 0x2C
        
    };

    private readonly AgentOptions _options;

    public InputControlService(AgentOptions options)
    {
        _options = options;
        EnsureMessageFilterAllowed();
    }

    /// <summary>
    /// Libera o filtro de mensagens do Windows para permitir
    /// que este processo envie input a janelas de integridade superior.
    /// </summary>
    private static void EnsureMessageFilterAllowed()
    {
        if (_messageFilterApplied) return;
        try
        {
            // MSGFLT_ALLOW = 1, libera mensagens de input para janelas elevadas
            NativeMethods.ChangeWindowMessageFilter(0x0201, 1); // WM_LBUTTONDOWN
            NativeMethods.ChangeWindowMessageFilter(0x0202, 1); // WM_LBUTTONUP
            NativeMethods.ChangeWindowMessageFilter(0x0204, 1); // WM_RBUTTONDOWN
            NativeMethods.ChangeWindowMessageFilter(0x0205, 1); // WM_RBUTTONUP
            NativeMethods.ChangeWindowMessageFilter(0x0207, 1); // WM_MBUTTONDOWN
            NativeMethods.ChangeWindowMessageFilter(0x0208, 1); // WM_MBUTTONUP
            NativeMethods.ChangeWindowMessageFilter(0x020A, 1); // WM_MOUSEWHEEL
            NativeMethods.ChangeWindowMessageFilter(0x020E, 1); // WM_MOUSEHWHEEL
            NativeMethods.ChangeWindowMessageFilter(0x0100, 1); // WM_KEYDOWN
            NativeMethods.ChangeWindowMessageFilter(0x0101, 1); // WM_KEYUP
            NativeMethods.ChangeWindowMessageFilter(0x0102, 1); // WM_CHAR
            _messageFilterApplied = true;
        }
        catch
        {
            // Silenciado — nem sempre disponível
        }
    }

    public Point GetCursorPosition()
    {
        _ = NativeMethods.GetCursorPos(out var point);
        return new Point(point.X, point.Y);
    }

    public async Task MoveMouseSmoothAsync(Point target, int durationMs, CancellationToken cancellationToken)
    {
        var start = GetCursorPosition();

        if (durationMs <= 0)
        {
            _ = NativeMethods.SetCursorPos(target.X, target.Y);
            return;
        }

        var steps = Math.Clamp(durationMs / 8, 4, 120);
        var delay = Math.Max(1, durationMs / steps);

        for (var i = 1; i <= steps; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var t = i / (double)steps;
            var eased = 1 - Math.Pow(1 - t, 2);

            var nextX = start.X + (int)Math.Round((target.X - start.X) * eased);
            var nextY = start.Y + (int)Math.Round((target.Y - start.Y) * eased);

            _ = NativeMethods.SetCursorPos(nextX, nextY);
            await Task.Delay(delay, cancellationToken);
        }

        _ = NativeMethods.SetCursorPos(target.X, target.Y);
        if (_options.MouseSettleMs > 0)
        {
            await Task.Delay(_options.MouseSettleMs, cancellationToken);
        }
    }

    public void Click(MouseButton button, int count)
    {
        var clampedCount = Math.Clamp(count, 1, 4);
        for (var i = 0; i < clampedCount; i++)
        {
            MouseDown(button);
            if (button == MouseButton.Right)
            {
                Thread.Sleep(RightClickHoldMs);
            }

            MouseUp(button);

            if (i + 1 < clampedCount)
            {
                Thread.Sleep(InterClickDelayMs);
            }
        }
    }

    public void MouseDown(MouseButton button)
    {
        SendMouseInput(MouseDownFlag(button), 0);
    }

    public void MouseUp(MouseButton button)
    {
        SendMouseInput(MouseUpFlag(button), 0);
    }

    public async Task DragAsync(Point from, Point to, int durationMs, int holdMs, CancellationToken cancellationToken)
    {
        await MoveMouseSmoothAsync(from, Math.Max(40, durationMs / 2), cancellationToken);
        MouseDown(MouseButton.Left);
        if (holdMs > 0)
        {
            await Task.Delay(holdMs, cancellationToken);
        }

        await MoveMouseSmoothAsync(to, Math.Max(40, durationMs), cancellationToken);
        MouseUp(MouseButton.Left);
    }

    public void ScrollVertical(int delta)
    {
        SendWheelInput(MouseeventfWheel, delta);
    }

    public void ScrollHorizontal(int delta)
    {
        SendWheelInput(MouseeventfHWheel, delta);
    }

    public void TypeText(string text)
    {
        foreach (var character in text)
        {
            var keyDown = new Input
            {
                type = InputKeyboard,
                U = new InputUnion
                {
                    ki = new KeyboardInput
                    {
                        wVk = 0,
                        wScan = character,
                        dwFlags = KeyeventfUnicode,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };

            var keyUp = new Input
            {
                type = InputKeyboard,
                U = new InputUnion
                {
                    ki = new KeyboardInput
                    {
                        wVk = 0,
                        wScan = character,
                        dwFlags = KeyeventfUnicode | KeyeventfKeyUp,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };

            SendInputs(new[] { keyDown, keyUp });
        }
    }

    public void SendHotkey(IReadOnlyList<string> keys)
    {
        var resolved = ResolveKeys(keys);
        if (resolved.Count == 0)
        {
            return;
        }

        foreach (var key in resolved)
        {
            SendKey(key, false);
        }

        for (var i = resolved.Count - 1; i >= 0; i--)
        {
            SendKey(resolved[i], true);
        }
    }

    public bool TryPressKey(string key, bool keyDownOnly, bool keyUpOnly)
    {
        if (!TryResolveVirtualKey(key, out var vkCode))
        {
            return false;
        }

        if (!keyUpOnly)
        {
            SendKey(vkCode, false);
        }

        if (!keyDownOnly)
        {
            SendKey(vkCode, true);
        }

        return true;
    }

    public static bool TryParseMouseButton(string? token, out MouseButton button)
    {
        var normalized = (token ?? "left").Trim().ToLowerInvariant();
        button = normalized switch
        {
            "lmb" => MouseButton.Left,
            "left_click" => MouseButton.Left,
            "leftclick" => MouseButton.Left,
            "esquerdo" => MouseButton.Left,
            "botao_esquerdo" => MouseButton.Left,
            "left" => MouseButton.Left,
            "rmb" => MouseButton.Right,
            "right_click" => MouseButton.Right,
            "rightclick" => MouseButton.Right,
            "direito" => MouseButton.Right,
            "botao_direito" => MouseButton.Right,
            "right" => MouseButton.Right,
            "mmb" => MouseButton.Middle,
            "middle_click" => MouseButton.Middle,
            "middleclick" => MouseButton.Middle,
            "meio" => MouseButton.Middle,
            "middle" => MouseButton.Middle,
            _ => MouseButton.Left
        };

        return normalized is
            "left" or "lmb" or "left_click" or "leftclick" or "esquerdo" or "botao_esquerdo"
            or "right" or "rmb" or "right_click" or "rightclick" or "direito" or "botao_direito"
            or "middle" or "mmb" or "middle_click" or "middleclick" or "meio";
    }

    public static bool TryResolveVirtualKey(string token, out ushort vkCode)
    {
        vkCode = 0;
        var normalized = token.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }

        if (KnownVirtualKeys.TryGetValue(normalized, out vkCode))
        {
            return true;
        }

        if (normalized.Length == 1)
        {
            var c = normalized[0];
            if (c is >= 'A' and <= 'Z')
            {
                vkCode = c;
                return true;
            }

            if (c is >= '0' and <= '9')
            {
                vkCode = c;
                return true;
            }
        }

        if (normalized.StartsWith('F')
            && int.TryParse(normalized[1..], out var functionNumber)
            && functionNumber is >= 1 and <= 24)
        {
            vkCode = (ushort)(0x70 + functionNumber - 1);
            return true;
        }

        return false;
    }

    private static List<ushort> ResolveKeys(IEnumerable<string> keys)
    {
        var resolved = new List<ushort>();
        foreach (var key in keys)
        {
            if (!TryResolveVirtualKey(key, out var vkCode))
            {
                continue;
            }

            if (!resolved.Contains(vkCode))
            {
                resolved.Add(vkCode);
            }
        }

        return resolved;
    }

    private static uint MouseDownFlag(MouseButton button)
    {
        return button switch
        {
            MouseButton.Left => MouseeventfLeftDown,
            MouseButton.Right => MouseeventfRightDown,
            MouseButton.Middle => MouseeventfMiddleDown,
            _ => MouseeventfLeftDown
        };
    }

    private static uint MouseUpFlag(MouseButton button)
    {
        return button switch
        {
            MouseButton.Left => MouseeventfLeftUp,
            MouseButton.Right => MouseeventfRightUp,
            MouseButton.Middle => MouseeventfMiddleUp,
            _ => MouseeventfLeftUp
        };
    }

    private static void SendKey(ushort vkCode, bool keyUp)
    {
        var input = new Input
        {
            type = InputKeyboard,
            U = new InputUnion
            {
                ki = new KeyboardInput
                {
                    wVk = vkCode,
                    wScan = 0,
                    dwFlags = keyUp ? KeyeventfKeyUp : 0,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

        SendInputs(new[] { input });
    }

    private static void SendMouseInput(uint mouseFlags, uint mouseData)
    {
        var input = new Input
        {
            type = InputMouse,
            U = new InputUnion
            {
                mi = new MouseInput
                {
                    dx = 0,
                    dy = 0,
                    mouseData = mouseData,
                    dwFlags = mouseFlags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

        if (!TrySendInputs(new[] { input }))
        {
            // Fallback: mouse_event legado (bypass UIPI em alguns cenários)
            NativeMethods.mouse_event(mouseFlags, 0, 0, mouseData, UIntPtr.Zero);
        }
    }

    private static void SendWheelInput(uint wheelFlag, int delta)
    {
        if (delta == 0)
        {
            return;
        }

        var remaining = delta;
        while (remaining != 0)
        {
            var step = remaining > 0
                ? Math.Min(WheelStep, remaining)
                : Math.Max(-WheelStep, remaining);

            SendMouseInput(wheelFlag, unchecked((uint)step));
            remaining -= step;

            if (remaining != 0)
            {
                Thread.Sleep(WheelStepDelayMs);
            }
        }
    }

    private static bool TrySendInputs(Input[] inputs)
    {
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        return sent > 0;
    }

    private static void SendInputs(Input[] inputs)
    {
        if (TrySendInputs(inputs)) return;

        // Fallback: keybd_event legado para cada input de teclado
        foreach (var inp in inputs)
        {
            if (inp.type != InputKeyboard) continue;
            var flags = inp.U.ki.dwFlags;
            var isUp = (flags & KeyeventfKeyUp) != 0;
            var isUnicode = (flags & KeyeventfUnicode) != 0;

            if (isUnicode)
            {
                // keybd_event não suporta unicode diretamente, tentar SendInput novamente
                NativeMethods.SendInput(1, new[] { inp }, Marshal.SizeOf<Input>());
            }
            else
            {
                NativeMethods.keybd_event(
                    (byte)inp.U.ki.wVk,
                    0,
                    isUp ? KeyeventfKeyUp : 0u,
                    UIntPtr.Zero);
            }
        }
    }

    public void Dispose()
    {
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint numberOfInputs, Input[] inputs, int sizeOfInputStructure);

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out PointStruct point);

        [DllImport("user32.dll")]
        public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool ChangeWindowMessageFilter(uint message, uint dwFlag);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput mi;

        [FieldOffset(0)]
        public KeyboardInput ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }
}

public enum MouseButton
{
    Left,
    Right,
    Middle
}
