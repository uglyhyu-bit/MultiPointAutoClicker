using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace MultiPointAutoClicker;

/// <summary>Captures global left mouse clicks and keyboard presses while recording.</summary>
public sealed class RecorderService : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100, WmSysKeyDown = 0x0104, WmKeyUp = 0x0101, WmSysKeyUp = 0x0105;
    private const int WmLButtonDown = 0x0201, WmLButtonUp = 0x0202;
    private const int LlkhfInjected = 0x10, LlkhfLowerIlInjected = 0x02;
    private const int LlmhfInjected = 0x01, LlmhfLowerIlInjected = 0x02;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseData { public Point Point; public uint MouseDataValue, Flags, Time; public IntPtr ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardData { public uint VkCode, ScanCode, Flags, Time; public IntPtr ExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);

    private readonly HookProc _mouseCallback;
    private readonly HookProc _keyboardCallback;
    private IntPtr _mouseHook, _keyboardHook;
    private readonly List<AutomationAction> _actions = new();
    private readonly HashSet<uint> _pressedKeys = new();
    private long _lastEventTicks;
    private long _mouseDownTicks;
    private int _mouseDownX, _mouseDownY;
    private bool _mouseIsDown;
    private bool _disposed;

    public RecorderService()
    {
        _mouseCallback = MouseHook;
        _keyboardCallback = KeyboardHook;
    }

    public IReadOnlyList<AutomationAction> Actions => _actions.AsReadOnly();
    public bool IsRecording { get; private set; }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRecording) return;
        _actions.Clear();
        _pressedKeys.Clear();
        _lastEventTicks = Stopwatch.GetTimestamp();
        _mouseIsDown = false;
        var module = GetModuleHandle(null);
        _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseCallback, module, 0);
        if (_mouseHook == IntPtr.Zero) throw new InvalidOperationException("Не удалось установить перехват мыши. Запусти приложение в обычном пользовательском сеансе.");
        _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardCallback, module, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
            throw new InvalidOperationException("Не удалось установить перехват клавиатуры.");
        }
        IsRecording = true;
    }

    public IReadOnlyList<AutomationAction> Stop()
    {
        if (!IsRecording) return Actions;
        IsRecording = false;
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
        _mouseHook = _keyboardHook = IntPtr.Zero;
        if (_mouseIsDown) AddClick(_mouseDownX, _mouseDownY, Stopwatch.GetTimestamp() - _mouseDownTicks);
        _mouseIsDown = false;
        return Actions;
    }

    private IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && IsRecording)
        {
            var data = Marshal.PtrToStructure<MouseData>(lParam);
            if ((data.Flags & (LlmhfInjected | LlmhfLowerIlInjected)) == 0)
            {
                var message = wParam.ToInt32();
                if (message == WmLButtonDown && !_mouseIsDown)
                {
                    _mouseIsDown = true;
                    _mouseDownX = data.Point.X;
                    _mouseDownY = data.Point.Y;
                    _mouseDownTicks = Stopwatch.GetTimestamp();
                }
                else if (message == WmLButtonUp && _mouseIsDown)
                {
                    AddClick(_mouseDownX, _mouseDownY, Stopwatch.GetTimestamp() - _mouseDownTicks);
                    _mouseIsDown = false;
                }
            }
        }
        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && IsRecording)
        {
            var data = Marshal.PtrToStructure<KeyboardData>(lParam);
            if ((data.Flags & (LlkhfInjected | LlkhfLowerIlInjected)) == 0)
            {
                var message = wParam.ToInt32();
                if (message == WmKeyUp || message == WmSysKeyUp)
                    _pressedKeys.Remove(data.VkCode);
                else if ((message == WmKeyDown || message == WmSysKeyDown) &&
                         _pressedKeys.Add(data.VkCode) && data.VkCode <= ushort.MaxValue)
                {
                    AddDelay();
                    _actions.Add(new AutomationAction { Type = AutomationActionType.KeyPress, VirtualKey = (ushort)data.VkCode });
                }
            }
        }
        return CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    private void AddClick(int x, int y, long durationTicks)
    {
        AddDelay();
        var ms = (int)Math.Clamp(Math.Round(durationTicks * 1000.0 / Stopwatch.Frequency), 1, 60000);
        _actions.Add(new AutomationAction { Type = AutomationActionType.MouseClick, X = x, Y = y, DurationMs = ms });
    }

    private void AddDelay()
    {
        var now = Stopwatch.GetTimestamp();
        var ms = (int)Math.Clamp(Math.Round((now - _lastEventTicks) * 1000.0 / Stopwatch.Frequency), 0, 86_400_000);
        if (ms > 0) _actions.Add(new AutomationAction { Type = AutomationActionType.Delay, DurationMs = ms });
        _lastEventTicks = now;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }
}
