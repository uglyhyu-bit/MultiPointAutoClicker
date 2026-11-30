using System.Runtime.InteropServices;

namespace MultiPointAutoClicker;

/// <summary>
/// Shared low-level action executor used by the clicker, recorder playback and scenarios.
/// </summary>
public static class AutomationEngine
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint KeyUp = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, NativeInput[] inputs, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeInput
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    public static async Task ClickAsync(int x, int y, double holdSeconds, CancellationToken cancellationToken)
    {
        if (!double.IsFinite(holdSeconds) || holdSeconds <= 0 || holdSeconds > 3600)
            throw new ArgumentOutOfRangeException(nameof(holdSeconds));

        cancellationToken.ThrowIfCancellationRequested();
        if (!SetCursorPos(x, y))
            throw new InvalidOperationException("Не удалось переместить курсор в заданные координаты.");

        SendMouse(MouseLeftDown);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(holdSeconds), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseLeftMouse();
        }
    }

    public static async Task ExecuteAsync(
        IReadOnlyList<AutomationAction> actions,
        CancellationToken cancellationToken,
        double speed = 1.0)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (!double.IsFinite(speed) || speed <= 0 || speed > 100)
            throw new ArgumentOutOfRangeException(nameof(speed));

        foreach (var action in actions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (action.Type)
            {
                case AutomationActionType.Delay:
                    await Task.Delay(Scale(action.DurationMs, speed), cancellationToken).ConfigureAwait(false);
                    break;
                case AutomationActionType.MouseClick:
                    await ClickAsync(action.X, action.Y, action.DurationMs / 1000.0 / speed, cancellationToken).ConfigureAwait(false);
                    break;
                case AutomationActionType.KeyPress:
                    PressKey(action.VirtualKey);
                    break;
                default:
                    throw new InvalidOperationException($"Неизвестный тип действия: {action.Type}");
            }
        }
    }

    public static void PressKey(ushort virtualKey)
    {
        if (virtualKey == 0)
            throw new ArgumentOutOfRangeException(nameof(virtualKey));

        SendKeyboard(virtualKey, 0);
        SendKeyboard(virtualKey, KeyUp);
    }

    public static void ReleaseLeftMouse() => SendMouse(MouseLeftUp);

    private static int Scale(int milliseconds, double speed)
    {
        if (milliseconds < 0 || milliseconds > 86_400_000)
            throw new ArgumentOutOfRangeException(nameof(milliseconds));
        return checked((int)Math.Clamp(Math.Round(milliseconds / speed), 0, int.MaxValue));
    }

    private static void SendMouse(uint flags)
    {
        var input = new NativeInput
        {
            Type = InputMouse,
            Union = new InputUnion { Mouse = new MouseInput { Flags = flags } }
        };
        Send(input);
    }

    private static void SendKeyboard(ushort virtualKey, uint flags)
    {
        var input = new NativeInput
        {
            Type = InputKeyboard,
            Union = new InputUnion { Keyboard = new KeyboardInput { VirtualKey = virtualKey, Flags = flags } }
        };
        Send(input);
    }

    private static void Send(NativeInput input)
    {
        if (SendInput(1, new[] { input }, Marshal.SizeOf<NativeInput>()) != 1)
            throw new InvalidOperationException("Windows не приняла событие ввода.");
    }
}
