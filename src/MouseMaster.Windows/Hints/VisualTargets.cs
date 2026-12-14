using System;
using System.Buffers;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Interop;

namespace MouseMaster.Windows.Hints;

// Pixel-based detection. Each pass joins nearby edges into glyphs, words and icons.
// Coordinates stay in the scaled capture until the candidate boxes are finalized.
internal static class VisualTargets
{
    private readonly record struct Candidate(Rectangle Box, int Score);
    private readonly record struct SpanRun(int Left, int Right, Region Group);

    private sealed class Region(int left, int top)
    {
        public Region? Parent;
        public int Left = left, Top = top, Right = left, Bottom = top, Count;

        public Region Root()
        {
            var node = this;
            while (node.Parent is { } parent)
            {
                node.Parent = parent.Parent ?? parent;
                node = node.Parent;
            }
            return node;
        }

        public void Include(int x0, int x1, int y, int count)
        {
            Left = Math.Min(Left, x0);
            Right = Math.Max(Right, x1);
            Bottom = Math.Max(Bottom, y);
            Count += count;
        }

        public void Merge(Region other)
        {
            if (other == this) return;
            other.Parent = this;
            Top = Math.Min(Top, other.Top);
            Include(other.Left, other.Right, other.Bottom, other.Count);
        }
    }

    internal static Target[] Find(Rectangle area, nint window, int font, Size labelSize, bool narrow,
        bool overlayHidden, string initials, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        double dpi = Native.LabelPixels(area, 96) / 96d;
        double scale = Math.Max(dpi, Math.Max(area.Width / 2048d, area.Height / 1280d));
        int width = (int)Math.Ceiling(area.Width / scale), height = (int)Math.Ceiling(area.Height / scale);
        if (width < 8 || height < 8) return [];

        int size = width * height;
        int[] pixels = ArrayPool<int>.Shared.Rent(size);
        byte[] edges = ArrayPool<byte>.Shared.Rent(size);
        var candidates = new List<Candidate>();
        try
        {
            ScreenPixels.Read(area, width, height, pixels, overlayHidden);
            DetectEdges(pixels, edges, width, height, token);
            Components(pixels, edges, width, height, 54, 3, candidates, token);
            // Recover dim text and outlines separately so faint panel borders cannot
            // connect otherwise distinct high-contrast controls.
            if (!narrow) Components(pixels, edges, width, height, 21, 2, candidates, token);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(edges, clearArray: true);
            ArrayPool<int>.Shared.Return(pixels, clearArray: true);
        }
        token.ThrowIfCancellationRequested();
        return Place(candidates, area, window, width, height, font, labelSize, narrow, initials, token);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Difference(int a, int b)
    {
        if (a == b) return 0;
        return Math.Max(Math.Abs((a & 255) - (b & 255)),
            Math.Max(Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)),
                     Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255))));
    }

    private static void DetectEdges(int[] pixels, byte[] edges, int w, int h, CancellationToken token)
    {
        Array.Clear(edges, 0, w);
        // Ignore long uninterrupted rules: a divider must not fuse a whole row or column.
        Span<int> vertical = stackalloc int[w];
        vertical.Clear();
        for (int y = 1; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            int start = y * w;
            edges[start] = 0;
            int horizontal = 0;
            for (int x = 1; x < w; x++)
            {
                int i = start + x;
                int dx = Difference(pixels[i], pixels[i - 1]);
                int dy = Difference(pixels[i], pixels[i - w]);
                int down = vertical[x] = dx >= 21 ? vertical[x] + 1 : 0;
                horizontal = dy >= 21 ? horizontal + 1 : 0;
                if (down == 128)
                    for (int p = i - w; p > i - 128 * w; p -= w) edges[p] = 0;
                if (horizontal == 256) Array.Clear(edges, i - 255, 255);
                edges[i] = (byte)Math.Max(down >= 128 ? 0 : dx, horizontal >= 256 ? 0 : dy);
            }
        }
    }

    private static void Components(int[] pixels, byte[] edges, int w, int h, int threshold, int gap,
        List<Candidate> output, CancellationToken token)
    {
        var regions = new List<Region>();
        var above = new List<SpanRun>();
        var row = new List<SpanRun>();
        for (int y = 1; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            int start = y * w, first = 0;
            row.Clear();
            for (int x = 1; x < w;)
            {
                if (edges[start + x] < threshold) { x++; continue; }
                int left = x, right = x, count = 0;
                // Bridge small gaps between glyphs but preserve whitespace between controls.
                while (x < w && x <= right + gap + 1)
                {
                    if (edges[start + x] >= threshold) { right = x; count++; }
                    x++;
                }

                while (first < above.Count && above[first].Right < left - 1) first++;
                Region? group = null;
                for (int j = first; j < above.Count && above[j].Left <= right + 1; j++)
                {
                    var root = above[j].Group.Root();
                    if (group == null) group = root;
                    else group.Merge(root);
                }
                if (group == null)
                {
                    group = new Region(left, y);
                    regions.Add(group);
                }
                group.Include(left, right, y, count);
                row.Add(new SpanRun(left, right, group));
            }
            (above, row) = (row, above);
        }

        foreach (var region in regions)
        {
            if (region.Parent != null || region.Count < 12) continue;
            token.ThrowIfCancellationRequested();
            var box = Rectangle.FromLTRB(region.Left, region.Top, region.Right + 1, region.Bottom + 1);
            if (box.Width < 4 || box.Height < 5 || box.Height > 110 ||
                box.Width * box.Height > w * h / 4 || box.Height > box.Width * 4) continue;
            if (box.Width > Math.Max(100, box.Height * 7))
            {
                // Long text lines may be connected by antialiasing. Split at empty columns.
                int left = box.Left, blank = 0;
                for (int x = box.Left; x < box.Right; x++)
                {
                    int y = box.Top;
                    while (y < box.Bottom && edges[y * w + x] < threshold) y++;
                    if (y == box.Bottom) { blank++; continue; }
                    if (blank >= 2 && x - blank - left >= 22 && box.Right - x >= 6)
                    {
                        Consider(Rectangle.FromLTRB(left, box.Top, x - blank, box.Bottom));
                        left = x;
                    }
                    blank = 0;
                }
                Consider(Rectangle.FromLTRB(left, box.Top, box.Right, box.Bottom));
            }
            else Consider(box);
        }

        void Consider(Rectangle box)
        {
            if (box.Width < 4 || box.Width > 400 || box.Width > box.Height * 24) return;
            int left = Math.Max(0, box.Left - 2), right = Math.Min(w - 1, box.Right + 1);
            int top = Math.Max(0, box.Top - 2), bottom = Math.Min(h - 1, box.Bottom + 1);
            int a = pixels[top * w + left], b = pixels[top * w + right];
            int c = pixels[bottom * w + left], d = pixels[bottom * w + right];
            // Three similar outer corners favor an isolated element on a flat background.
            int pairs = Same(a, b) + Same(a, c) + Same(a, d) + Same(b, c) + Same(b, d) + Same(c, d);
            if (pairs < 3 && (threshold < 54 || box.Width * box.Height < 120)) return;
            int score = (threshold >= 54 ? 4 : 1) + (pairs >= 3 ? 3 : 0);
            if (box.Width >= 9 && box.Height >= 8) score += 2;
            if (box.Width <= 64 && box.Height <= 64) score++;
            if (box.Width > 180 || box.Height > 70) score -= 2;
            output.Add(new Candidate(box, score));
        }

        static int Same(int a, int b) => Difference(a, b) <= 24 ? 1 : 0;
    }

    private static Target[] Place(List<Candidate> candidates, Rectangle area, nint window, int w, int h,
        int font, Size labelSize, bool narrow, string initials, CancellationToken token)
    {
        int labelWidth = labelSize.Width, labelHeight = labelSize.Height;
        int columns = (area.Width + labelWidth - 1) / labelWidth;
        int rows = (area.Height + labelHeight - 1) / labelHeight;
        // Keep offsets small so neighboring targets can still be distinguished.
        var shifts = new Point[] {
            Point.Empty, new(0, -labelHeight / 2), new(0, labelHeight / 2),
            new(-labelWidth / 2, 0), new(labelWidth / 2, 0),
            new(0, -labelHeight), new(0, labelHeight)
        };
        var occupied = new Point?[rows * columns];
        var chosen = new List<(Point Center, Rectangle Bounds, Point Anchor)>();
        int limit = Preferences.HintKeys.Length * Preferences.HintKeys.Length;
        int X(int x) => area.Left + (int)Math.Round(x * (area.Width / (double)w));
        int Y(int y) => area.Top + (int)Math.Round(y * (area.Height / (double)h));

        bool TryPlace(Point center, out Point anchor)
        {
            foreach (var shift in shifts)
            {
                int x = Math.Clamp(center.X + shift.X - area.Left, labelWidth / 2,
                    Math.Max(labelWidth / 2, area.Width - (labelWidth + 1) / 2));
                int y = Math.Clamp(center.Y + shift.Y - area.Top, labelHeight / 2,
                    Math.Max(labelHeight / 2, area.Height - (labelHeight + 1) / 2));
                int col = x / labelWidth, row = y / labelHeight;
                bool free = true;
                for (int r = Math.Max(0, row - 1); r <= Math.Min(rows - 1, row + 1) && free; r++)
                for (int c = Math.Max(0, col - 1); c <= Math.Min(columns - 1, col + 1); c++)
                {
                    if (occupied[r * columns + c] is Point p &&
                        Math.Abs(p.X - x) < labelWidth && Math.Abs(p.Y - y) < labelHeight)
                    {
                        free = false;
                        break;
                    }
                }
                if (!free) continue;
                occupied[row * columns + col] = new Point(x, y);
                anchor = new Point(x + area.Left, y + area.Top);
                return true;
            }
            anchor = default;
            return false;
        }

        foreach (var item in candidates.OrderByDescending(c => c.Score)
                     .ThenByDescending(c => c.Box.Width * c.Box.Height))
        {
            token.ThrowIfCancellationRequested();
            if (chosen.Count == limit || (narrow && item.Score < 9)) break;
            var box = item.Box;
            var bounds = Rectangle.FromLTRB(X(box.Left), Y(box.Top), X(box.Right), Y(box.Bottom));
            var center = TargetFinder.Center(bounds);
            bool duplicate = false;
            foreach (var t in chosen)
            {
                if ((Math.Abs(t.Center.X - center.X) < font * .85 &&
                     Math.Abs(t.Center.Y - center.Y) < font * .7) ||
                    (t.Bounds.Contains(center) && bounds.Contains(t.Center)))
                {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate) continue;
            if (window != 0 && Native.GetAncestor(Native.WindowFromPoint(center), 2) != window) continue;
            if (!TryPlace(center, out var anchor)) continue;
            chosen.Add((center, bounds, anchor));
        }
        var sorted = chosen.OrderBy(t => t.Center.Y).ThenBy(t => t.Center.X).ToArray();
        var result = TargetFinder.Label(sorted.Select(t => t.Center).ToArray(), initials);
        for (int i = 0; i < result.Length; i++)
            result[i] = result[i] with { Bounds = sorted[i].Bounds, Anchor = sorted[i].Anchor };
        return result;
    }
}
