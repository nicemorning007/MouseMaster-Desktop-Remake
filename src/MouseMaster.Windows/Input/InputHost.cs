using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Hints;
using MouseMaster.Windows.Interop;

namespace MouseMaster.Windows.Input;

// This STA owns the message-only window, hotkeys, keyboard hook and mode transitions.
// UI rendering and accessibility calls must never run in the hook's message loop.
internal sealed partial class InputHost : IDisposable
{
    private readonly Thread thread;
    private readonly Action<OverlayFrame> present;
    private readonly Func<CancellationToken, Task<bool>> hideOverlay;
    private readonly Native.KeyboardProc callback;
    private readonly PointerMotion motion = new();
    private readonly HashSet<int> swallowed = [];
    private readonly HashSet<int> held = [];
    private HwndSource source = null!;
    private DispatcherTimer cleanup = null!;
    private nint hook;
    private int hotkeyDown;
    private Preferences settings = new();
    private System.Windows.Size glyphSize;
    private bool registered;
    private const int PauseId = 3;
    private bool pauseRegistered;
    public event Action? ToggleRequested;
    private long drainUntil;

    public InputHost(Action<OverlayFrame> present, Func<CancellationToken, Task<bool>> hideOverlay)
    {
        this.present = present;
        this.hideOverlay = hideOverlay;
        callback = OnKey;
        using var ready = new ManualResetEventSlim();
        Exception? failure = null;
        thread = new Thread(() =>
        {
            try
            {
                source = new HwndSource(new HwndSourceParameters("MouseMaster.Windows.Input")
                {
                    ParentWindow = -3, WindowStyle = 0, Height = 0, Width = 0
                });
                source.AddHook(WindowMessage);
                cleanup = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                cleanup.Tick += (_, _) => CheckState();
            }
            catch (Exception e) { failure = e; }
            finally { ready.Set(); }
            if (failure is null) Dispatcher.Run();
        }) { Name = "MouseMaster input", IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        if (failure != null)
        {
            motion.Dispose();
            throw failure;
        }
    }

    public void Configure(Preferences next, bool enable, bool startup = false) => source.Dispatcher.Invoke(() =>
    {
        next.Validate();
        var measured = LabelStyle.Measure(next);
        End();
        bool restore = registered;
        bool restorePause = pauseRegistered;
        Unregister();
        UnregisterPause();
        try
        {
            if (enable) Register(next);
            // An existing conflict must not prevent an upgrade or unrelated settings changes.
            bool pauseChanged = next.PauseModifier != settings.PauseModifier || next.PauseKey != settings.PauseKey;
            if (!RegisterPause(next) && !startup && (restorePause || pauseChanged))
                throw new InvalidOperationException($"无法注册 {next.PauseChord}，请更换暂停 / 恢复快捷键。");
            settings = next;
            glyphSize = measured;
        }
        catch
        {
            Unregister();
            if (restorePause) RegisterPause(settings);
            if (restore) Register(settings);
            throw;
        }
    });

    public bool Enabled => source.Dispatcher.Invoke(() => registered);
    public bool PauseAvailable => source.Dispatcher.Invoke(() => pauseRegistered);
    public void Cancel() => source.Dispatcher.Invoke(End);

    public void SetEnabled(bool enable) => source.Dispatcher.Invoke(() =>
    {
        if (registered == enable) return;
        if (enable) Register(settings);
        else
        {
            End();
            Unregister();
        }
    });

    private bool RegisterPause(Preferences p)
    {
        pauseRegistered = Native.RegisterHotKey(source.Handle, PauseId, p.PauseModifier | 0x4000, (uint)p.PauseKey);
        return pauseRegistered;
    }

    private void UnregisterPause()
    {
        if (pauseRegistered) Native.UnregisterHotKey(source.Handle, PauseId);
        pauseRegistered = false;
    }

    private void Register(Preferences p)
    {
        uint mod = Preferences.ModifierCodes[p.Modifier] | 0x4000; // MOD_NOREPEAT
        if (!Native.RegisterHotKey(source.Handle, 1, mod, p.Activate))
            throw new InvalidOperationException($"无法注册 {p.Chord(p.Activate)}，请检查其他程序或更换快捷键。");
        if (!Native.RegisterHotKey(source.Handle, 2, mod, p.Identify))
        {
            Native.UnregisterHotKey(source.Handle, 1);
            throw new InvalidOperationException($"无法注册 {p.Chord(p.Identify)}，请检查其他程序或更换快捷键。");
        }
        registered = true;
    }

    private void Unregister()
    {
        if (!registered) return;
        Native.UnregisterHotKey(source.Handle, 1);
        Native.UnregisterHotKey(source.Handle, 2);
        registered = false;
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0312) return 0;
        if (wParam == PauseId && pauseRegistered)
        {
            handled = true;
            ToggleRequested?.Invoke();
            return 0;
        }
        if (!registered || (wParam != 1 && wParam != 2)) return 0;
        handled = true;
        try
        {
            if (hook == 0)
            {
                hook = Native.SetWindowsHookExW(13, callback, Native.GetModuleHandle(null), 0);
                if (hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            cleanup.Start();
            // Let Windows receive the matching key-up so MOD_NOREPEAT resets.
            int trigger = wParam == 1 ? settings.Activate : settings.Identify;
            hotkeyDown = Native.GetAsyncKeyState(trigger) < 0 ? trigger : 0;
            if (wParam == 1)
            {
                if (mode == Mode.Idle) Enter(Mode.Mouse);
                else End();
            }
            else Enter(Mode.Controls);
        }
        catch (Exception e) { End(e.Message); }
        return 0;
    }

    private nint OnKey(int code, nint message, nint data)
    {
        if (code >= 0 && (Marshal.ReadInt32(data, 8) & 0x10) == 0)
        {
            int key = Marshal.ReadInt32(data);
            bool up = (Marshal.ReadInt32(data, 8) & 0x80) != 0;
            try
            {
                if (up)
                {
                    if (key == hotkeyDown) hotkeyDown = 0;
                    if (swallowed.Remove(key))
                    {
                        if (held.Remove(key)) KeyReleased(key);
                        return 1;
                    }
                }
                else if (key == hotkeyDown || swallowed.Contains(key)) return 1;
                else if (mode != Mode.Idle && HandleDown(key))
                {
                    swallowed.Add(key);
                    return 1;
                }
            }
            catch (Exception e) { End(e.Message); }
        }
        return Native.CallNextHookEx(hook, code, message, data);
    }

    private bool HandleDown(int key)
    {
        // Let system shortcuts and global chords reach Windows, including Alt+Tab.
        if (key is 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C) return false;
        bool control = Native.GetAsyncKeyState(0x11) < 0;
        bool alt = Native.GetAsyncKeyState(0x12) < 0;
        bool win = Native.GetAsyncKeyState(0x5B) < 0 || Native.GetAsyncKeyState(0x5C) < 0;
        uint modifiers = (alt ? 1u : 0u) | (control ? 2u : 0u) |
            (Native.GetAsyncKeyState(0x10) < 0 ? 4u : 0u) | (win ? 8u : 0u);
        // Even single-key hotkeys must reach RegisterHotKey before a label or grid consumes them.
        if (pauseRegistered && key == settings.PauseKey && modifiers == settings.PauseModifier)
            return false;
        if (control || alt || win)
        {
            if (key is 0xA0 or 0xA1) return false;
            if (modifiers != Preferences.ModifierCodes[settings.Modifier] ||
                (key != settings.Activate && key != settings.Identify)) HandleUnboundKey();
            return false;
        }
        // Hint labels and grid commands must not turn into held mouse commands on return.
        if (mode == Mode.Mouse || (key == (int)System.Windows.Forms.Keys.CapsLock && key == settings.PrecisionKey))
            held.Add(key);
        if (KeyPressed(key)) return true;
        held.Remove(key);
        HandleUnboundKey();
        return false;
    }

    private void HandleUnboundKey()
    {
        if (mode != Mode.Mouse || settings.ExitOnUnboundKey) End();
    }

    private void CheckState()
    {
        if (mode is Mode.Controls or Mode.Text && foreground != Native.GetForegroundWindow())
            Back();
        if (mode != Mode.Idle || hook == 0) return;
        if (swallowed.Count > 0 && Environment.TickCount64 < drainUntil) return;
        cleanup.Stop();
        Native.UnhookWindowsHookEx(hook);
        hook = 0;
        swallowed.Clear();
    }

    public void Dispose()
    {
        source.Dispatcher.Invoke(() =>
        {
            Unregister();
            UnregisterPause();
            End();
            cleanup.Stop();
            if (hook != 0) Native.UnhookWindowsHookEx(hook);
            source.Dispose();
            Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
        });
        thread.Join();
        motion.Dispose();
    }
}
