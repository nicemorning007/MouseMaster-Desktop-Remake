using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Threading;
using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Hints;
using MouseMaster.Windows.Interop;

namespace MouseMaster.Windows.Input;

internal sealed partial class InputHost
{
    private bool byCharacter;
    private Target[] textTargets = [];
    private TextLine[] lines = [];
    private TextLine? currentLine, startLine;
    private TextGlyph[] characters = [], startCharacters = [];
    private TextGlyph? firstCharacter;
    private int firstTarget = -1;
    private TextPreview? textPreview;
    private DispatcherTimer? dragTimer;

    private void ClearTextSelection()
    {
        dragTimer?.Stop();
        dragTimer = null;
        textTargets = [];
        lines = [];
        currentLine = startLine = null;
        characters = startCharacters = [];
        firstCharacter = null;
        firstTarget = -1;
        textPreview = null;
    }

    private void BeginTextSelection(bool precise = false)
    {
        if (locked || left || right || middle || forward || back)
        {
            End("请先释放鼠标按键，再进行选字。");
            return;
        }
        if (mode == Mode.Controls && Native.GetForegroundWindow() != foreground) { Back(); return; }
        var method = mode == Mode.Controls ? hintSource : settings.DefaultHints;
        // Keep the same labels when entering from F. A grid fallback has no text bounds.
        bool reuse = mode == Mode.Controls && !wholeScreen && targets.Length != 0 &&
            method is HintSource.Vision or HintSource.Narrow && !targets[0].Bounds.IsEmpty;
        var existing = targets;
        var region = area;
        Enter(Mode.Text);
        byCharacter = precise;
        hintSource = method == HintSource.Grid ? HintSource.Vision : method;
        wholeScreen = false;
        if (reuse)
        {
            screen = Screen.FromHandle(foreground).Bounds;
            area = region;
            SetTextTargets(existing);
        }
        else Identify();
    }

    private void FindTextLines()
    {
        var window = foreground;
        var region = area;
        var bounds = screen;
        var label = LabelSize;
        QueryText("正在读取 Windows UIA 文字", token =>
        {
            var found = TextTargets.Lines(window, region, token);
            return (found, labels: TextTargets.LabelLines(found, bounds, label, token));
        }, result =>
        {
            lines = result.found;
            SetTextTargets(result.labels, "未找到可定位的文字");
        });
    }

    private void SetTextTargets(Target[] found, string empty = "")
    {
        textTargets = found;
        if (found.Length == 0) TextMessage(empty);
        else ShowTextTargets();
    }

    private string TextSource => Preferences.HintSources[(int)hintSource];
    private const string TextHelp = "    ] 切换视觉    [ UIA    Backspace 撤回    Esc 取消";

    private void TextMessage(string message)
    {
        status = message + TextHelp;
        targets = [];
        prefix = "";
        textPreview = null;
        Show();
    }

    private void QueryText<T>(string message, Func<CancellationToken, T> read, Action<T> completed,
        bool beforeDrag = false)
    {
        CancelScan();
        TextMessage(message);
        var request = scan = new();
        var token = request.Token;
        // Return from the keyboard hook before making any cross-process UIA calls.
        _ = source.Dispatcher.InvokeAsync(async () =>
        {
            if (token.IsCancellationRequested) return;
            try
            {
                var result = await TextTargets.Read(read, token);
                if (beforeDrag && !token.IsCancellationRequested) await hideOverlay(token);
                if (token.IsCancellationRequested) return;
                if (foreground != Native.GetForegroundWindow()) { Back(); return; }
                completed(result);
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested) return;
                if (left) { End("拖选已中止。"); return; }
                TextMessage(e is TimeoutException ? "文字识别超时，请重试" : "无法定位文字，请重新选择");
            }
            finally
            {
                if (scan == request) CancelScan();
            }
        });
    }

    private void ShowTextTargets(string? message = null)
    {
        currentLine = null;
        characters = [];
        targets = textTargets;
        prefix = "";
        string step = firstTarget >= 0 ? $"起始 {textTargets[firstTarget].Label}    输入结束标签，或按 Enter 仅选起始标签" :
            firstCharacter == null ? "输入起始标签" : "输入结束标签";
        status = (message ?? $"{(byCharacter ? "逐字选取" : "快速选字")} · {TextSource}    {step}") + TextHelp;
        var start = firstTarget < 0 ? firstCharacter?.Bounds ?? default : textTargets[firstTarget].Bounds;
        textPreview = new(start, default, [], []);
        Show();
    }

    private void ShowCharacters(TextLine line, TextGlyph[] glyphs)
    {
        currentLine = line;
        characters = glyphs;
        targets = [];
        prefix = "";
        status = $"逐字选取 · {TextSource}    选择{(firstCharacter == null ? "起始" : "结束")}字符" + TextHelp;
        textPreview = new(firstCharacter?.Bounds ?? default, line.Bounds,
            glyphs.Select(c => char.IsWhiteSpace(c.Value[0]) ? "␣" : c.Value).ToArray(),
            glyphs.Select((_, i) => TargetFinder.LabelCode(i, glyphs.Length)).ToArray());
        Show();
    }

    private void UndoText()
    {
        if (prefix.Length > 0) { prefix = prefix[..^1]; Show(); return; }
        CancelScan();
        if (textTargets.Length == 0) { Back(); return; }
        if (currentLine != null || textPreview == null)
        {
            ShowTextTargets();
            return;
        }
        if (firstCharacter != null)
        {
            firstCharacter = null;
            ShowCharacters(startLine!, startCharacters);
            startLine = null;
            startCharacters = [];
            return;
        }
        if (firstTarget >= 0)
        {
            firstTarget = -1;
            ShowTextTargets();
            return;
        }
        Back();
    }

    private void SelectText(int key)
    {
        if (dragTimer != null || SwitchSource(key)) return;
        if (key == (int)Keys.Back) { UndoText(); return; }
        if (scan != null || textPreview == null) return;
        if (foreground != Native.GetForegroundWindow()) { Back(); return; }
        if (!byCharacter && key == (int)Keys.Enter && firstTarget >= 0 && prefix.Length == 0)
        {
            PickQuickTarget(firstTarget);
            return;
        }
        int index = MatchLabel(key, currentLine == null ? null : textPreview.Labels);
        if (index < 0) return;
        if (!byCharacter) PickQuickTarget(index);
        else if (currentLine == null) PickLine(index);
        else PickCharacter(characters[index]);
    }

    private void PickQuickTarget(int index)
    {
        if (firstTarget < 0)
        {
            firstTarget = index;
            ShowTextTargets();
            return;
        }
        var a = textTargets[firstTarget].Bounds;
        var b = textTargets[index].Bounds;
        if (hintSource == HintSource.Accessibility && lines[firstTarget].Pattern != lines[index].Pattern)
        {
            ShowTextTargets("请在同一文本区域选择结束标签");
            return;
        }
        bool sameRow = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) >= Math.Min(a.Height, b.Height) / 2.0;
        bool reverse = sameRow ? a.Left > b.Left : a.Top > b.Top;
        // No character enumeration or UIA dependency on the visual fast path.
        CancelScan();
        var token = (scan = new()).Token;
        _ = source.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await hideOverlay(token);
                if (token.IsCancellationRequested) return;
                if (Native.GetForegroundWindow() != foreground) { Back(); return; }
                DragText(a, b, reverse);
            }
            catch (Exception)
            {
                if (!token.IsCancellationRequested) End("无法开始拖选。");
            }
        });
    }

    private void PickLine(int index)
    {
        var window = foreground;
        var region = area;
        var hint = textTargets[index];
        var cached = lines;
        var initial = startLine;
        var initialGlyphs = startCharacters;
        bool uia = hintSource == HintSource.Accessibility;
        QueryText("正在定位字符", token =>
        {
            var available = cached.Length > 0 ? cached : TextTargets.Lines(window, region, token);
            var line = uia ? available[index] : TextTargets.LineAt(available, hint);
            TextGlyph[] glyphs = line == null || (initial != null && line.Pattern != initial.Pattern)
                ? [] : line == initial ? initialGlyphs : TextTargets.Characters(line, token);
            return (available, line, glyphs);
        }, result =>
        {
            lines = result.available;
            if (result.line == null || result.glyphs.Length == 0)
            {
                ShowTextTargets(result.line != null && initial != null && result.line.Pattern != initial.Pattern
                    ? "请在同一文本区域选择结束标签"
                    : "此处无法逐字定位，请重选标签或切换识别方式");
                return;
            }
            ShowCharacters(result.line, result.glyphs);
        });
    }

    private void PickCharacter(TextGlyph chosen)
    {
        if (firstCharacter == null)
        {
            firstCharacter = chosen;
            startLine = currentLine;
            startCharacters = characters;
            ShowTextTargets();
            return;
        }
        var first = firstCharacter;
        QueryText("正在核对选区", _ => TextTargets.Direction(first, chosen),
            direction =>
            {
                if (direction == null) { TextMessage("文字位置已变化，请重新选字"); return; }
                DragText(first.Bounds, chosen.Bounds, direction > 0);
            }, beforeDrag: true);
    }

    private void DragText(Rectangle first, Rectangle last, bool reverse)
    {
        // A visual box can span an entire phrase. Inset only individual glyphs.
        Point Edge(Rectangle box, bool right)
        {
            int inset = byCharacter ? box.Width / 8 : 0;
            return new(right ? box.Right - 1 - inset : box.Left + inset, box.Top + box.Height / 2);
        }
        var from = Edge(first, reverse);
        var to = Edge(last, !reverse);
        bool InWindow(Point point) => area.Contains(point) &&
            Native.GetAncestor(Native.WindowFromPoint(point), 2) == foreground;
        if (from == to || !InWindow(from) || !InWindow(to) || Native.GetAsyncKeyState(1) < 0 ||
            !Native.SetCursorPos(from.X, from.Y) || Native.Cursor != from || !Native.Mouse(2))
        {
            End("无法在目标窗口开始拖选。");
            return;
        }
        left = true;
        int step = 0;
        const int steps = 6;
        var timer = dragTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            if (dragTimer != timer) return;
            if (Native.GetForegroundWindow() != foreground || !InWindow(to)) { End(); return; }
            if (++step > steps) { End(); return; }
            var point = new Point(from.X + (to.X - from.X) * step / steps,
                from.Y + (to.Y - from.Y) * step / steps);
            if (!Native.SetCursorPos(point.X, point.Y) || Native.Cursor != point)
                End("无法移动指针，已停止拖选。");
        };
        timer.Start();
    }
}
