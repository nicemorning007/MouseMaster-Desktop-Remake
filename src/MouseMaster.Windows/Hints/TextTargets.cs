using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace MouseMaster.Windows.Hints;

internal sealed record TextLine(TextPattern Pattern, Rectangle Bounds);
internal sealed record TextGlyph(TextPatternRange Range, Rectangle Bounds, string Value);

internal static class TextTargets
{
    // A hung provider can outlive its timeout. Keep the number of blocked MTA workers bounded.
    private static readonly SemaphoreSlim Slots = new(2);

    internal static async Task<T> Read<T>(Func<CancellationToken, T> read, CancellationToken cancellation)
    {
        if (!Slots.Wait(0)) throw new TimeoutException();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token = budget.Token;
        var work = Task.Run(() =>
        {
            try { return read(token); }
            finally { Slots.Release(); }
        });
        try { return await work.WaitAsync(TimeSpan.FromSeconds(3), cancellation).ConfigureAwait(false); }
        finally { budget.Cancel(); }
    }

    private static Rectangle Pixels(System.Windows.Rect rect)
    {
        if (rect.IsEmpty || !double.IsFinite(rect.Left + rect.Top + rect.Right + rect.Bottom))
            return Rectangle.Empty;
        return Rectangle.FromLTRB((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top),
            (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));
    }

    internal static TextLine[] Lines(nint window, Rectangle area, CancellationToken token)
    {
        var root = AutomationElement.FromHandle(window);
        var filter = new PropertyCondition(AutomationElement.IsTextPatternAvailableProperty, true);
        var candidates = root.FindAll(TreeScope.Subtree, filter);
        var lines = new Dictionary<Rectangle, TextLine>();
        foreach (AutomationElement element in candidates)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (element.Current.IsOffscreen || element.Current.IsPassword ||
                    !element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) continue;
                var text = (TextPattern)pattern;
                var visible = Rectangle.Intersect(area, Pixels(element.Current.BoundingRectangle));
                if (visible.IsEmpty) continue;
                foreach (var range in text.GetVisibleRanges())
                foreach (var rect in range.GetBoundingRectangles())
                {
                    token.ThrowIfCancellationRequested();
                    var box = Rectangle.Intersect(visible, Pixels(rect));
                    if (box.Width < 1 || box.Height < 3) continue;
                    lines.TryAdd(box, new(text, box));
                }
            }
            catch (Exception e) when (e is COMException or ElementNotAvailableException or
                InvalidOperationException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
            { /* Ignore an unavailable provider without discarding other text controls. */ }
        }
        return lines.Values.OrderBy(l => l.Bounds.Top).ThenBy(l => l.Bounds.Left).ToArray();
    }

    // Keep every visible line, staggering adjacent rows instead of paging through them.
    internal static Target[] LabelLines(TextLine[] lines, Rectangle screen, Size label, CancellationToken token)
    {
        var targets = new Target[lines.Length];
        if (lines.Length > 0)
        {
            int letters = TargetFinder.LabelCode(0, lines.Length).Length;
            label.Width = (label.Width - 13) * letters / 2 + 13;
        }
        int columns = Math.Max(1, screen.Width / label.Width);
        var nextFree = new int[columns];
        Array.Fill(nextFree, screen.Top);
        for (int i = 0; i < lines.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var box = lines[i].Bounds;
            int y = box.Top + box.Height / 2;
            int preferred = Math.Max(0, (box.Left - screen.Left) / label.Width - 1);
            int column = preferred;
            for (int d = 0; d < columns; d++)
            {
                if (preferred + d < columns && nextFree[preferred + d] <= y) { column = preferred + d; break; }
                if (preferred >= d && nextFree[preferred - d] <= y) { column = preferred - d; break; }
            }
            nextFree[column] = y + label.Height;
            int x = screen.Left + column * label.Width + label.Width / 2;
            targets[i] = new(new(box.Left, y), TargetFinder.LabelCode(i, lines.Length), box, new(x, y));
        }
        return targets;
    }

    // A visual hint can identify one word within a longer UIA row. Require an actual
    // overlap so an icon or empty space never silently selects the nearest line.
    internal static TextLine? LineAt(TextLine[] lines, Target target) =>
        lines.Where(line => line.Bounds.Contains(target.Center))
            .OrderBy(line => line.Bounds.Height).ThenBy(line => line.Bounds.Width).FirstOrDefault();

    // Enumerate only the chosen line. Glyph widths come from the application, including
    // proportional fonts and CJK text. A word-sized fallback unit is not a character.
    internal static TextGlyph[] Characters(TextLine line, CancellationToken token)
    {
        var row = line.Bounds;
        int y = row.Top + row.Height / 2;
        var cursor = line.Pattern.RangeFromPoint(new System.Windows.Point(row.Left + .25, y));
        cursor.ExpandToEnclosingUnit(TextUnit.Character);
        var result = new List<TextGlyph>();
        for (int i = 0; i < row.Width + 2; i++)
        {
            token.ThrowIfCancellationRequested();
            var rects = cursor.GetBoundingRectangles();
            if (rects.Length == 0) break;
            var box = Pixels(rects[0]);
            if (box.Top > y || box.Bottom <= y || box.Left >= row.Right || box.Right <= row.Left) break;
            var value = cursor.GetText(32);
            if (value.Length > 0 && value.IndexOfAny(['\r', '\n']) < 0 &&
                StringInfo.GetNextTextElementLength(value) == value.Length && box.Width > 0)
            {
                if (result.Count > 0 && result[^1].Bounds == box) break;
                result.Add(new(cursor.Clone(), box, value));
            }
            if (cursor.Move(TextUnit.Character, 1) != 1) break;
        }
        return result.ToArray();
    }

    // Compare document positions rather than baselines, which can differ within a line.
    internal static int? Direction(TextGlyph first, TextGlyph last)
    {
        if (!Unchanged(first) || !Unchanged(last)) return null;
        return first.Range.CompareEndpoints(TextPatternRangeEndpoint.Start, last.Range, TextPatternRangeEndpoint.Start);
    }

    private static bool Unchanged(TextGlyph glyph)
    {
        var rects = glyph.Range.GetBoundingRectangles();
        return rects.Length == 1 && Pixels(rects[0]) == glyph.Bounds && glyph.Range.GetText(32) == glyph.Value;
    }
}
