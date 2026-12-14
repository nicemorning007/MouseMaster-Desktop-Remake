using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Hints;
using MouseMaster.Windows.Interop;

namespace MouseMaster.Windows.Input;

internal sealed partial class InputHost
{
    private bool Precision => held.Contains(settings.PrecisionKey);
    private Mode mode;
    private bool returnToMouse, wholeScreen, left, right, middle, locked, forward, back;
    private Rectangle screen, area;
    private nint foreground;
    private readonly Stack<Rectangle> history = [];
    private Target[] targets = [];
    private string prefix = "", status = "";
    private CancellationTokenSource? scan;
    private HintSource hintSource;

    private void End() => End("");
    private void End(string error)
    {
        CancelScan();
        ClearTextSelection();
        motion.Stop();
        mode = Mode.Idle;
        held.Clear();
        locked = false;
        ReleaseButtons();
        drainUntil = Environment.TickCount64 + 1500;
        present(new(Mode.Idle, settings, default, default, error, [], ""));
    }

    private void CancelScan()
    {
        scan?.Cancel();
        scan?.Dispose();
        scan = null;
    }

    private void ReleaseButtons()
    {
        if (left && !locked) SetButton(ref left, false, 2);
        if (right) SetButton(ref right, false, 8);
        if (middle) SetButton(ref middle, false, 32);
        if (forward) SetButton(ref forward, false, 0x80, 2);
        if (back) SetButton(ref back, false, 0x80, 1);
    }

    private static void SetButton(ref bool current, bool press, uint flag, int data = 0)
    {
        if (current != press && Native.Mouse(press ? flag : flag * 2, data)) current = press;
    }

    private void Enter(Mode next)
    {
        CancelScan();
        ClearTextSelection();
        motion.Stop();
        ReleaseButtons();
        held.RemoveWhere(key => key != settings.PrecisionKey);
        history.Clear();
        targets = [];
        prefix = "";
        if (next is Mode.Controls or Mode.Text && mode is not (Mode.Controls or Mode.Text))
            returnToMouse = mode != Mode.Idle;
        mode = next;
        foreground = Native.GetForegroundWindow();
        screen = Screen.FromPoint(Native.Cursor).Bounds;
        area = screen;
        if (next == Mode.Text) return;
        if (next == Mode.Controls)
        {
            wholeScreen = settings.WholeScreen;
            hintSource = settings.DefaultHints;
            Identify();
            return;
        }
        if (next == Mode.Hints) targets = TargetFinder.Mesh(area, settings, LabelSize);
        Show();
    }

    private void Back()
    {
        if (mode == Mode.Mouse || (mode is Mode.Controls or Mode.Text && !returnToMouse)) End();
        else Enter(Mode.Mouse);
    }

    private void Show()
    {
        var p = settings;
        status = mode switch
        {
            Mode.Mouse => (locked ? $"拖动中   {p[Command.Drag]} 释放" : "鼠标控制") +
                (Precision ? " · 精细移动" : "") +
                $"    {p[Command.Controls]} 控件    {p[Command.Hints]} 网格    {p[Command.SelectText]} 快速选字    Esc 退出",
            Mode.Grid => $"四宫格   {p.Keys[..4]} 缩小范围    Backspace 撤回    Enter 确定",
            Mode.Recursive => "九宫格   UIO  JKL  M,.    Backspace 撤回    Enter 确定",
            Mode.Hints => "字母网格    输入标签定位    Esc 返回",
            _ => status
        };
        present(new(mode, settings, screen, area, status, targets, prefix, textPreview));
    }

    private Size LabelSize
    {
        get
        {
            double scale = Native.LabelPixels(screen, 96) / 96d;
            return new((int)Math.Ceiling(2 * glyphSize.Width * scale) + 13,
                (int)Math.Ceiling(glyphSize.Height * scale) + 7);
        }
    }

    private string SelectionKeys => $"{settings[Command.SelectText]} 快速选字    {settings.CharacterLabel} 逐字选取";

    private void Identify()
    {
        CancelScan();
        prefix = "";
        targets = [];
        screen = wholeScreen ? Screen.FromPoint(Native.Cursor).Bounds : Screen.FromHandle(foreground).Bounds;
        area = wholeScreen ? screen : Rectangle.Intersect(screen, Native.WindowBounds(foreground));
        if (area.Width < 80 || area.Height < 60)
        {
            area = screen;
        }
        if (hintSource == HintSource.Grid)
        {
            targets = TargetFinder.Mesh(area, settings, LabelSize, settings.HintInitials);
            status = (wholeScreen ? "当前屏幕" : "当前窗口") + $" · 字母网格    ] 视觉    [ UIA    Tab 范围    {SelectionKeys}";
            Show();
            return;
        }
        if (hintSource == HintSource.Accessibility)
        {
            if (mode == Mode.Text) { FindTextLines(); return; }
            status = "正在查询 Windows UIA…    ] 视觉    Tab 切换范围    Esc 返回";
            Show();
        }
        scan = new();
        var token = scan.Token;
        // A low-level hook can run outside a DispatcherSynchronizationContext.
        // Queue the scan after returning to the pump and marshal its result explicitly.
        _ = source.Dispatcher.InvokeAsync(() =>
        {
            if (!token.IsCancellationRequested) _ = CompleteScan(token);
        });
    }

    private async Task CompleteScan(CancellationToken token)
    {
        var dispatcher = source.Dispatcher;
        var method = hintSource;
        var region = area;
        var window = wholeScreen ? 0 : foreground;
        int font = Native.LabelPixels(region, settings.FontSize);
        var labelSize = LabelSize;
        var initials = settings.HintInitials;
        var start = Stopwatch.GetTimestamp();
        string empty = "未找到目标";
        Target[] result;
        try
        {
            if (method == HintSource.Accessibility)
                result = await TargetFinder.ScanAccessibility(foreground, region, wholeScreen, labelSize, initials, token)
                    .ConfigureAwait(false);
            else
            {
                bool hidden = await hideOverlay(token).ConfigureAwait(false);
                result = await Task.Run(() => VisualTargets.Find(region, window, font, labelSize,
                    method == HintSource.Narrow, hidden, initials, token), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is Win32Exception or ExternalException or ArgumentException)
        {
            empty = "无法读取目标";
            result = [];
        }
        catch (Exception e)
        {
            _ = dispatcher.InvokeAsync(() => { if (!token.IsCancellationRequested) End(e.Message); });
            return;
        }
        var elapsed = Stopwatch.GetElapsedTime(start);
        _ = dispatcher.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested || mode is not (Mode.Controls or Mode.Text)) return;
            if (Native.GetForegroundWindow() != foreground) { Back(); return; }
            CancelScan();
            if (mode == Mode.Text)
            {
                SetTextTargets(result, empty);
                return;
            }
            targets = result.Length > 0 ? result : TargetFinder.Mesh(area, settings, labelSize, initials);
            status = (wholeScreen ? "屏幕" : "窗口") + " · " + Preferences.HintSources[(int)method] +
                (result.Length == 0 ? $" · {empty}，已改用网格" : $" · {result.Length} 个目标") +
                $" · {elapsed.TotalMilliseconds:0} ms    ] 视觉    [ UIA    ; 网格    Tab 范围    {SelectionKeys}";
            Show();
        });
    }

    private bool KeyPressed(int key)
    {
        if (key == 0x1B) { Back(); return true; }
        if (mode == Mode.Text)
        {
            SelectText(key);
            return true;
        }
        if (mode == Mode.Controls && (prefix.Length == 0 || key is < 'A' or > 'Z') &&
            (key == settings.CharacterKey || key == settings[Command.SelectText]))
        {
            BeginTextSelection(key == settings.CharacterKey);
            return true;
        }
        if (mode is Mode.Hints or Mode.Controls)
        {
            SelectTarget(key);
            return true;
        }
        if (mode is Mode.Grid or Mode.Recursive)
        {
            Refine(key);
            return true;
        }
        if (key is 0xA0 or 0xA1 || key == settings.PrecisionKey)
        {
            UpdateMotion();
            if (key == settings.PrecisionKey) Show();
            return true;
        }
        if (key == 0xBE) { ClickAndExit(); return true; } // period
        int index = settings.Keys.IndexOf((char)key);
        if (index < 0) return false;
        switch ((Command)index)
        {
            case Command.LeftButton:
                locked = false;
                SetButton(ref left, true, 2);
                Show();
                break;
            case Command.RightButton: SetButton(ref right, true, 8); break;
            case Command.MiddleButton: SetButton(ref middle, true, 32); break;
            // MOUSEEVENTF_XDOWN / XUP use mouseData to distinguish XBUTTON2 and XBUTTON1.
            case Command.Forward: SetButton(ref forward, true, 0x80, 2); break;
            case Command.Back: SetButton(ref back, true, 0x80, 1); break;
            case Command.Drag:
                SetButton(ref left, !locked, 2);
                locked = left;
                Show();
                break;
            case Command.Grid: Enter(Mode.Grid); break;
            case Command.Recursive: Enter(Mode.Recursive); break;
            case Command.Hints: Enter(Mode.Hints); break;
            case Command.Controls: Enter(Mode.Controls); break;
            case Command.SelectText: BeginTextSelection(); break;
            case Command.Quit: End(); break;
            case Command.Screen:
                var screens = Screen.AllScreens.OrderBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();
                int current = Array.FindIndex(screens, s => s.Bounds.Contains(Native.Cursor));
                Native.Cursor = TargetFinder.Center(screens[(current + 1) % screens.Length].Bounds);
                Enter(Mode.Mouse);
                break;
            default: UpdateMotion(); break;
        }
        return true;
    }

    private void KeyReleased(int key)
    {
        if (mode != Mode.Mouse) return;
        if (key == settings[Command.LeftButton] && !locked) SetButton(ref left, false, 2);
        if (key == settings[Command.RightButton]) SetButton(ref right, false, 8);
        if (key == settings[Command.MiddleButton]) SetButton(ref middle, false, 32);
        if (key == settings[Command.Forward]) SetButton(ref forward, false, 0x80, 2);
        if (key == settings[Command.Back]) SetButton(ref back, false, 0x80, 1);
        UpdateMotion();
        if (key == settings.PrecisionKey) Show();
    }

    private void UpdateMotion()
    {
        int Down(Command command) => held.Contains(settings[command]) ? 1 : 0;
        int x = Down(Command.Right) - Down(Command.Left);
        int y = Down(Command.Down) - Down(Command.Up);
        var speed = Precision ? MotionSpeed.Precision :
            held.Contains(0xA0) || held.Contains(0xA1) ? MotionSpeed.Slow :
            Down(Command.Fast) > 0 ? MotionSpeed.Fast : MotionSpeed.Normal;
        motion.Move(x, y, speed, Down(Command.Scroll) > 0, settings);
    }

    private void ClickAndExit()
    {
        if (!left) SetButton(ref left, true, 2);
        End();
    }

    private bool SwitchSource(int key)
    {
        HintSource? next = key switch
        {
            (int)Keys.OemOpenBrackets => HintSource.Accessibility,
            (int)Keys.OemCloseBrackets => hintSource == HintSource.Vision ? HintSource.Narrow : HintSource.Vision,
            (int)Keys.OemSemicolon when mode == Mode.Controls => HintSource.Grid,
            _ => null
        };
        if (next == null) return false;
        hintSource = next.Value;
        if (mode == Mode.Text) ClearTextSelection();
        Identify();
        return true;
    }

    private int MatchLabel(int key, string[]? labels = null)
    {
        if (key is < 'A' or > 'Z') return -1;
        string typed = prefix + (char)key;
        int count = labels?.Length ?? targets.Length;
        for (int i = 0; i < count; i++)
        {
            string label = labels == null ? targets[i].Label : labels[i];
            if (!label.StartsWith(typed, StringComparison.Ordinal)) continue;
            if (label == typed) { prefix = ""; return i; }
            prefix = typed;
            Show();
            break;
        }
        return -1;
    }

    private void SelectTarget(int key)
    {
        if (mode == Mode.Controls && SwitchSource(key)) return;
        if (key == 9 && mode == Mode.Controls)
        {
            wholeScreen = !wholeScreen;
            Identify();
            return;
        }
        if (key == 8)
        {
            if (prefix.Length == 0) Back();
            else { prefix = prefix[..^1]; Show(); }
            return;
        }
        int index = MatchLabel(key);
        if (index < 0) return;
        if (mode == Mode.Controls && foreground != Native.GetForegroundWindow()) { Back(); return; }
        var point = targets[index].Center;
        if (!Native.SetCursorPos(point.X, point.Y) || Native.Cursor != point)
        {
            End("无法将指针移到目标位置，已取消本次操作。");
            return;
        }
        if (settings.AutoClick && !locked) ClickAndExit();
        else Enter(Mode.Mouse);
    }

    private void Refine(int key)
    {
        if (key == 13) { Enter(Mode.Mouse); return; }
        if (key == 8)
        {
            if (history.Count == 0) { Back(); return; }
            area = history.Pop();
        }
        else if (key == 32) { history.Clear(); area = screen; }
        else
        {
            Rectangle next;
            if (mode == Mode.Recursive)
            {
                int index = key switch { 0xBC => 7, 0xBE => 8, _ => "UIOJKLM".IndexOf((char)key) };
                if (index < 0) return;
                next = TargetFinder.Cell(area, 3, 3, index);
            }
            else
            {
                int direction = settings.Keys[..4].IndexOf((char)key);
                if (direction < 0) return;
                bool horizontal = direction is 1 or 3;
                next = TargetFinder.Cell(area, horizontal ? 2 : 1, horizontal ? 1 : 2, direction / 2);
            }
            if (next.Width == 0 || next.Height == 0 || next == area) return;
            history.Push(area);
            area = next;
        }
        Native.Cursor = TargetFinder.Center(area);
        Show();
    }
}
