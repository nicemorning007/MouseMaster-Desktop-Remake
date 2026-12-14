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
    private TextLine[] lines = [];
    private TextLine? currentLine, startLine;
    private TextGlyph[] characters = [];
    private TextGlyph[] startCharacters = [];
    private TextGlyph? firstCharacter;
    private TextPreview? textPreview;
    private int page, linePage, startPage;
    private DispatcherTimer? dragTimer;

    private void ClearTextSelection()
    {
        dragTimer?.Stop();
        dragTimer = null;
        lines = [];
        currentLine = startLine = null;
        characters = startCharacters = [];
        firstCharacter = null;
        textPreview = null;
        page = linePage = startPage = 0;
    }

    private void BeginTextSelection()
    {
        if (locked || left || right || middle)
        {
            End("请先释放鼠标按键，再进行快速选字。");
            return;
        }
        Enter(Mode.Text);
    }

    private void FindText()
    {
        var window = foreground;
        screen = Screen.FromHandle(window).Bounds;
        area = Rectangle.Intersect(screen, Native.WindowBounds(window));
        var region = area;
        QueryText("正在识别当前窗口的文字", token => TextTargets.Lines(window, region, token), result =>
        {
            lines = result;
            if (lines.Length == 0)
                TextMessage("当前窗口未提供可定位的文字，可返回鼠标控制手动拖选");
            else ShowTextPage();
        });
    }

    private void TextMessage(string message)
    {
        status = message + "    Esc 返回";
        targets = [];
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
                // Remove our topmost window before hit-testing the drag endpoints.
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

    private int PageSize => Math.Clamp((screen.Width - 60) /
        Math.Max(LabelSize.Width, Native.LabelPixels(screen, 36)), 1, Preferences.HintKeys.Length);

    private void ShowTextPage()
    {
        bool pickingLine = currentLine == null;
        int size = PageSize;
        int total = pickingLine ? lines.Length : characters.Length;
        int count = Math.Min(size, total - page * size);
        string step = firstCharacter == null ? "起始" : "结束";
        string pages = total > size ? $"    ← → 翻页  {page + 1}/{(total + size - 1) / size}" : "";
        status = $"选择{step}{(pickingLine ? "行" : "字符")}{pages}    Backspace 撤回    Esc 取消";
        var start = firstCharacter?.Bounds ?? Rectangle.Empty;
        if (pickingLine)
        {
            var label = LabelSize;
            targets = new Target[count];
            for (int i = 0; i < count; i++)
            {
                var box = lines[page * size + i].Bounds;
                int y = box.Top + box.Height / 2;
                int x = Math.Max(screen.Left + label.Width / 2, box.Left - label.Width / 2);
                int offset = x + label.Width * 2 < screen.Right ? label.Width : -label.Width;
                // Stagger labels on tightly spaced lines without moving the text itself.
                while (targets.Take(i).Any(t => Math.Abs(t.Anchor.X - x) < label.Width &&
                    Math.Abs(t.Anchor.Y - y) < label.Height)) x += offset;
                targets[i] = new(new(box.Left, y), Preferences.HintKeys[i].ToString(), box, new(x, y));
            }
            textPreview = new(start, default, default, []);
        }
        else
        {
            targets = [];
            var visible = characters.AsSpan(page * size, count);
            textPreview = new(start, currentLine!.Bounds, Rectangle.Union(visible[0].Bounds, visible[^1].Bounds),
                visible.ToArray().Select(c => char.IsWhiteSpace(c.Value[0]) ? "␣" : c.Value).ToArray());
        }
        Show();
    }

    private void SelectText(int key)
    {
        if (dragTimer != null) return;
        if (key == (int)Keys.Back)
        {
            CancelScan();
            if (currentLine != null)
            {
                currentLine = null;
                characters = [];
                page = linePage;
                ShowTextPage();
            }
            else if (firstCharacter != null)
            {
                currentLine = startLine;
                characters = startCharacters;
                linePage = Array.IndexOf(lines, startLine!) / PageSize;
                page = startPage;
                firstCharacter = null;
                startLine = null;
                startCharacters = [];
                ShowTextPage();
            }
            else Back();
            return;
        }
        if (scan != null || textPreview == null) return;
        int size = PageSize;
        int total = currentLine == null ? lines.Length : characters.Length;
        if (total == 0) return;
        if (key is (int)Keys.Left or (int)Keys.Right)
        {
            page = Math.Clamp(page + (key == (int)Keys.Left ? -1 : 1), 0, (total - 1) / size);
            ShowTextPage();
            return;
        }
        int index = Preferences.HintKeys.IndexOf((char)key);
        if (index < 0 || index >= size) return;
        index += page * size;
        if (index >= total) return;
        if (currentLine == null)
        {
            var line = lines[index];
            if (startLine != null && line.Pattern != startLine.Pattern)
            {
                status = "请在起始字符所在的文本区域选择结束行    Backspace 撤回    Esc 取消";
                Show();
                return;
            }
            linePage = page;
            currentLine = line;
            if (line == startLine)
            {
                characters = startCharacters;
                page = startPage;
                ShowTextPage();
                return;
            }
            QueryText("正在定位字符", token => TextTargets.Characters(line, token), result =>
            {
                characters = result;
                if (characters.Length == 0)
                {
                    TextMessage("此行不支持逐字定位，按 Backspace 重选");
                    return;
                }
                page = 0;
                ShowTextPage();
            });
            return;
        }
        var chosen = characters[index];
        if (firstCharacter == null)
        {
            firstCharacter = chosen;
            startLine = currentLine;
            startCharacters = characters;
            startPage = page;
            currentLine = null;
            characters = [];
            page = linePage;
            ShowTextPage();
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
        // Use the outer edges so both chosen characters are included, also for reverse drags.
        static Point Edge(Rectangle box, bool right) =>
            new(right ? box.Right - 1 - box.Width / 8 : box.Left + box.Width / 8, box.Top + box.Height / 2);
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
