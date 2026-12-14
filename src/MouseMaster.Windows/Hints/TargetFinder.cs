using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Interop;

namespace MouseMaster.Windows.Hints;

internal readonly record struct Target(Point Center, string Label, Rectangle Bounds = default, Point Anchor = default);

internal static class TargetFinder
{
    // A slow accessibility provider can block inside COM. Bound outstanding scans even after timeout.
    private static readonly SemaphoreSlim Slots = new(2);
    private static readonly ControlType[] Types = [
        ControlType.Button, ControlType.MenuItem, ControlType.SplitButton, ControlType.CheckBox,
        ControlType.ComboBox, ControlType.Edit, ControlType.Hyperlink, ControlType.RadioButton,
        ControlType.ListItem, ControlType.TabItem, ControlType.TreeItem, ControlType.DataItem,
        ControlType.Slider, ControlType.HeaderItem, ControlType.MenuBar
    ];

    internal static async Task<Target[]> ScanAccessibility(nint foreground, Rectangle area, bool screen, Size labelSize,
        string initials, CancellationToken cancellation)
    {
        if (!Slots.Wait(0)) return [];
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token = budget.Token;
        var found = new List<Point>();
        var work = Task.Run(() =>
        {
            try
            {
                var windows = new List<nint>();
                if (screen)
                {
                    Native.EnumWindows((handle, _) =>
                    {
                        if (Native.IsWindowVisible(handle) && !Native.IsIconic(handle) &&
                            Native.WindowBounds(handle).IntersectsWith(area))
                            windows.Add(handle);
                        return true;
                    }, 0);
                }
                else windows.Add(foreground);
                var filter = new OrCondition(Types.Select(t =>
                    (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t)).ToArray());
                var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
                cache.Add(AutomationElement.BoundingRectangleProperty);
                cache.Add(AutomationElement.IsOffscreenProperty);

                foreach (var window in windows)
                {
                    if (token.IsCancellationRequested || found.Count >= 676) break;
                    try
                    {
                        var root = AutomationElement.FromHandle(window);
                        AutomationElementCollection elements;
                        using (cache.Activate())
                            elements = root.FindAll(TreeScope.Descendants, filter);
                        foreach (AutomationElement element in elements)
                        {
                            if (token.IsCancellationRequested || found.Count >= 676) break;
                            var box = element.Cached.BoundingRectangle;
                            if (element.Cached.IsOffscreen || box.IsEmpty || !double.IsFinite(box.X + box.Y) ||
                                box.Width < 4 || box.Height < 4 || box.Height > area.Height * .8) continue;
                            var point = new Point((int)(box.Left + box.Width / 2), (int)(box.Top + box.Height / 2));
                            if (!area.Contains(point) ||
                                Native.GetAncestor(Native.WindowFromPoint(point), 2) != window) continue;
                            if (found.Any(p => Math.Abs(p.X - point.X) < labelSize.Width &&
                                               Math.Abs(p.Y - point.Y) < labelSize.Height)) continue;
                            lock (found) found.Add(point);
                        }
                    }
                    catch (Exception e) when (e is COMException or ElementNotAvailableException or
                        InvalidOperationException or ArgumentException or UnauthorizedAccessException)
                    { /* The provider may disappear while the user switches windows. */ }
                }
            }
            finally { Slots.Release(); }
        });
        try { await work.WaitAsync(TimeSpan.FromMilliseconds(850), cancellation).ConfigureAwait(false); }
        catch (TimeoutException) { /* Keep any targets already collected. */ }
        catch (Exception) when (!cancellation.IsCancellationRequested) { return []; }
        finally { budget.Cancel(); }
        lock (found) return Label(found.OrderBy(p => p.Y).ThenBy(p => p.X).ToArray(), initials);
    }

    internal static string LabelCode(int index, int count, string initials = Preferences.HintKeys)
    {
        const string keys = Preferences.HintKeys;
        string suffix = "";
        for (long capacity = initials.Length; count > capacity; capacity *= keys.Length)
        {
            suffix = keys[index % keys.Length] + suffix;
            index /= keys.Length;
        }
        return initials[index] + suffix;
    }

    internal static Target[] Label(Point[] points, string initials) =>
        points.Select((p, i) => new Target(p, LabelCode(i, points.Length, initials))).ToArray();

    internal static Rectangle Cell(Rectangle area, int columns, int rows, int index)
    {
        int x = index % columns, y = index / columns;
        return Rectangle.FromLTRB(area.X + area.Width * x / columns, area.Y + area.Height * y / rows,
            area.X + area.Width * (x + 1) / columns, area.Y + area.Height * (y + 1) / rows);
    }

    internal static Point Center(Rectangle area) => new(area.X + area.Width / 2, area.Y + area.Height / 2);

    internal static Target[] Mesh(Rectangle area, Preferences preferences, Size labelSize,
        string initials = Preferences.HintKeys)
    {
        int columns = Math.Clamp(area.Width / labelSize.Width, 1, preferences.Columns);
        int rows = Math.Clamp(area.Height / labelSize.Height, 1, preferences.Rows);
        return Label(Enumerable.Range(0, columns * rows)
            .Select(i => Center(Cell(area, columns, rows, i))).ToArray(), initials);
    }
}
