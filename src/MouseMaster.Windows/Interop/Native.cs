using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MouseMaster.Windows.Interop;

internal static class Native
{
    internal delegate nint KeyboardProc(int code, nint message, nint data);
    internal delegate bool WindowProc(nint handle, nint data);

    [DllImport("user32", SetLastError = true)]
    internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32")]
    internal static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32", SetLastError = true)]
    internal static extern nint SetWindowsHookExW(int type, KeyboardProc callback, nint module, uint thread);
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    internal static extern nint GetModuleHandle(string? name);
    [DllImport("user32")]
    internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")]
    internal static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32")]
    internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32")]
    internal static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")]
    internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32")]
    internal static extern nint GetForegroundWindow();
    [DllImport("user32")]
    private static extern nint MonitorFromPoint(Point point, int flags);
    [DllImport("shcore")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    internal static int LabelPixels(Rectangle area, int font)
    {
        var monitor = MonitorFromPoint(new Point(area.Left, area.Top), 2);
        return GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0
            ? (int)Math.Ceiling(font * dpi / 96.0) : font;
    }

    [DllImport("user32")]
    private static extern bool GetWindowRect(nint handle, out Bounds rect);
    [DllImport("user32")]
    internal static extern bool EnumWindows(WindowProc callback, nint data);
    [DllImport("user32")]
    internal static extern bool IsWindowVisible(nint handle);
    [DllImport("user32")]
    internal static extern bool IsIconic(nint handle);
    [DllImport("user32")]
    internal static extern nint WindowFromPoint(Point point);
    [DllImport("user32")]
    internal static extern nint GetAncestor(nint window, int flags);
    [DllImport("user32")]
    internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")]
    internal static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32")]
    internal static extern int SetWindowLongW(nint window, int index, int value);
    [DllImport("user32")]
    private static extern uint SendInput(uint count, ref Input input, int size);
    [DllImport("kernel32", SetLastError = true)]
    internal static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32")]
    internal static extern bool SetWaitableTimer(SafeWaitHandle handle, ref long dueTime, int interval,
        nint completion, nint context, bool resume);
    [DllImport("kernel32")]
    internal static extern bool CancelWaitableTimer(SafeWaitHandle handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y, Data;
        public uint Flags, Time;
        public nuint Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public MouseInput Mouse; }

    internal static Rectangle WindowBounds(nint handle) => GetWindowRect(handle, out var rect)
        ? Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom) : Rectangle.Empty;

    internal static Point Cursor
    {
        get { GetCursorPos(out var position); return position; }
        set => SetCursorPos(value.X, value.Y);
    }

    internal static bool Mouse(uint flags, int data = 0)
    {
        var input = new Input { Mouse = new MouseInput { Flags = flags, Data = data } };
        return SendInput(1, ref input, Marshal.SizeOf<Input>()) == 1;
    }
}
