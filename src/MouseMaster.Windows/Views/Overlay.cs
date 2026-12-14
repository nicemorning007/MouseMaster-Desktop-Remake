using System;
using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Rectangle = System.Drawing.Rectangle;

using MouseMaster.Windows.Input;
using MouseMaster.Windows.Hints;
using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Interop;

namespace MouseMaster.Windows.Views;

// The target coordinates from UI Automation and Win32 are physical screen pixels.
internal sealed class Overlay : Window
{
    private readonly nint handle;
    private readonly DrawingSurface drawing = new();
    private Rectangle bounds;

    public Overlay()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        IsHitTestVisible = false;
        Width = Height = 1;
        Content = drawing;
        handle = new WindowInteropHelper(this).EnsureHandle();
        const int transparent = 0x20, toolWindow = 0x80, noActivate = 0x08000000;
        Native.SetWindowLongW(handle, -20, Native.GetWindowLongW(handle, -20) | transparent | toolWindow | noActivate);
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Position);
    }

    public void Display(OverlayFrame frame)
    {
        if (frame.Mode == Mode.Idle ||
            (frame.Mode == Mode.Mouse && !frame.Settings.Indicator))
        {
            drawing.Frame = null;
            Hide();
            return;
        }
        bounds = frame.Screen;
        if (frame.Mode == Mode.Mouse)
            bounds = new(bounds.X, bounds.Y, bounds.Width, Math.Min(bounds.Height, 120));
        drawing.Frame = frame;
        if (!IsVisible) Show();
        Position();
    }

    private void Position()
    {
        if (!IsVisible) return;
        Native.SetWindowPos(handle, -1, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010);
        drawing.InvalidateVisual();
    }

    private sealed class DrawingSurface : FrameworkElement
    {
        internal OverlayFrame? Frame { get; set; }
        private Typeface labels = null!;
        private Brush background = null!, foreground = null!;
        private Pen? labelBorder, targetBorder;
        private static readonly Typeface Heading = new("Microsoft YaHei UI");
        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(18, 34, 51));
        private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(47, 223, 202));
        private static readonly Pen Border = new(Ink, 1.5);
        private static readonly Pen Line = new(Accent, 2);
        private readonly FormattedText?[] alphabet = new FormattedText?[26];
        private double cachedSize;
        private Preferences? cachedSettings;

        protected override void OnRender(DrawingContext dc)
        {
            if (Frame is not { } f || ActualWidth <= 0) return;
            if (!ReferenceEquals(cachedSettings, f.Settings))
            {
                cachedSettings = f.Settings;
                labels = LabelStyle.Typeface(f.Settings.LabelFont);
                background = LabelStyle.Brush(f.Settings.LabelBackground, f.Settings.BackgroundTransparency);
                foreground = LabelStyle.Brush(f.Settings.LabelForeground);
                labelBorder = f.Settings.HideLabelBorder ? null :
                    new Pen(LabelStyle.Brush(f.Settings.LabelBorder), f.Settings.BorderWidth);
                targetBorder = f.Settings.HideTargetBorder ? null :
                    new Pen(LabelStyle.Brush(f.Settings.TargetBorder, 24), 1.5);
                Array.Clear(alphabet);
            }
            var dpi = VisualTreeHelper.GetDpi(this);
            double scale = dpi.DpiScaleX;
            dc.PushTransform(new ScaleTransform(1 / scale, 1 / dpi.DpiScaleY));
            int width = f.Screen.Width, height = f.Screen.Height;
            FormattedText Text(string value, double size, Brush brush, bool heading = false) =>
                new(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    heading ? Heading : labels, size, brush, 1);
            var title = Text(f.Status, 13 * scale, Brushes.White, true);
            if (title.Width > width - 32 * scale)
                title = Text(f.Status, Math.Max(1, 13 * scale * (width - 32 * scale) / title.Width), Brushes.White, true);
            double tx = (width - title.Width) / 2;
            double ty = 10 * scale;
            if (f.Mode is Mode.Controls or Mode.Text && f.Targets.Length != 0)
            {
                // Avoid covering browser tabs or the taskbar with the status strip.
                int fewest = int.MaxValue;
                double margin = 16 * scale;
                double bottom = height - title.Height - 24 * scale;
                foreach (double y in new[] { ty, bottom })
                foreach (double x in new[] { (width - title.Width) / 2, margin, width - title.Width - margin })
                {
                    int count = 0;
                    foreach (var target in f.Targets)
                    {
                        var point = target.Bounds.IsEmpty ? target.Center : target.Anchor;
                        double px = point.X - f.Screen.Left, py = point.Y - f.Screen.Top;
                        if (px >= x - 2 * margin && px <= x + title.Width + 2 * margin &&
                            py >= y - margin && py <= y + title.Height + 2 * margin) count++;
                    }
                    if (count >= fewest) continue;
                    fewest = count;
                    tx = x;
                    ty = y;
                }
            }
            if (f.Text is { Row.IsEmpty: false } preview && preview.Row.Top - f.Screen.Top < 80 * scale)
                ty = height - title.Height - 24 * scale;
            dc.DrawRoundedRectangle(Ink, null,
                new Rect(tx - 16 * scale, ty, title.Width + 32 * scale, title.Height + 14 * scale),
                9 * scale, 9 * scale);
            dc.DrawText(title, new Point(tx, ty + 7 * scale));

            void Label(string value, double x, double y, double font, bool inStrip = false)
            {
                if (cachedSize != font)
                {
                    Array.Clear(alphabet);
                    cachedSize = font;
                }
                FormattedText Glyph(char c) => c is >= 'A' and <= 'Z'
                    ? alphabet[c - 'A'] ??= Text(c.ToString(), font, foreground)
                    : Text(c.ToString(), font, foreground);
                double advance = 0;
                foreach (char c in value) advance += Glyph(c).Width;
                double w = Math.Ceiling(advance) + 10, h = Math.Ceiling(Glyph(value[0]).Height) + 4;
                double left = Math.Round(x - w / 2), top = Math.Round(y - h / 2);
                if (!inStrip)
                {
                    left = Math.Clamp(left, 1, Math.Max(1, width - w - 1));
                    top = Math.Clamp(top, 1, Math.Max(1, height - h - 1));
                }
                dc.DrawRoundedRectangle(background, labelBorder, new Rect(left, top, w, h), 4, 4);
                double offset = left + 5;
                foreach (char c in value)
                {
                    var glyph = Glyph(c);
                    dc.DrawText(glyph, new Point(offset, top + 2));
                    offset += glyph.Width;
                }
            }

            if (f.Text is { } selection)
            {
                Rect Local(Rectangle r) => new(r.X - f.Screen.X, r.Y - f.Screen.Y, r.Width, r.Height);
                if (!selection.Start.IsEmpty)
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(100, 47, 223, 202)), Line, Local(selection.Start));
                if (selection.Characters.Length != 0)
                {
                    var row = Local(selection.Row);
                    if (targetBorder != null) dc.DrawRectangle(null, targetBorder, row);
                    double font = f.Settings.FontSize * scale;
                    int count = 0;
                    double slot = 36 * scale;
                    foreach (string code in selection.Labels)
                    {
                        if (!code.StartsWith(f.Prefix, StringComparison.Ordinal)) continue;
                        count++;
                        slot = Math.Max(slot, Text(code[f.Prefix.Length..], font, foreground).Width + 18 * scale);
                    }
                    double rowHeight = 54 * scale + font * 1.6;
                    int columns = Math.Clamp((int)((width - 32 * scale) / slot), 1, count);
                    int rows = (count + columns - 1) / columns;
                    double available = height - title.Height - 64 * scale;
                    double zoom = Math.Clamp(available / (rows * rowHeight), 0.01, 1);
                    double stripWidth = columns * slot * zoom;
                    double stripHeight = rows * rowHeight * zoom;
                    double left = (width - stripWidth) / 2;
                    double minTop = ty < height / 2 ? ty + title.Height + 24 * scale : 10 * scale;
                    double maxTop = (ty < height / 2 ? height : ty) - stripHeight - 10 * scale;
                    double top = row.Bottom + 10 * scale;
                    if (top > maxTop) top = row.Top - stripHeight - 10 * scale;
                    top = Math.Clamp(top, minTop, Math.Max(minTop, maxTop));
                    dc.DrawRoundedRectangle(Ink, null, new Rect(left - 8 * scale, top, stripWidth + 16 * scale,
                        stripHeight), 8 * scale, 8 * scale);
                    dc.PushTransform(new ScaleTransform(zoom, zoom, left, top));
                    int visible = 0;
                    for (int i = 0; i < selection.Characters.Length; i++)
                    {
                        var code = selection.Labels[i];
                        if (!code.StartsWith(f.Prefix, StringComparison.Ordinal)) continue;
                        double x = left + (visible % columns + .5) * slot;
                        double y = top + visible / columns * rowHeight;
                        visible++;
                        var glyph = Text(selection.Characters[i], 20 * scale, Brushes.White, true);
                        dc.DrawText(glyph, new Point(x - glyph.Width / 2, y + 7 * scale));
                        Label(code[f.Prefix.Length..], x, y + 40 * scale + font * .8, font, inStrip: true);
                    }
                    dc.Pop();
                }
            }
            if (f.Mode is Mode.Grid or Mode.Recursive)
            {
                var a = f.Area;
                double x = a.X - f.Screen.X, y = a.Y - f.Screen.Y;
                int n = f.Mode == Mode.Grid ? 2 : 3;
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(32, 4, 40, 58)), Line,
                    new Rect(x, y, a.Width, a.Height));
                for (int i = 1; i < n; i++)
                {
                    double cx = x + a.Width * i / n, cy = y + a.Height * i / n;
                    dc.DrawLine(Line, new Point(cx, y), new Point(cx, y + a.Height));
                    dc.DrawLine(Line, new Point(x, cy), new Point(x + a.Width, cy));
                }
                double size = Math.Min(24 * scale, Math.Min(a.Width, a.Height) / 8.0);
                if (size >= 9)
                {
                    if (n == 3)
                        for (int i = 0; i < 9; i++)
                            Label("UIOJKLM,."[i].ToString(), x + (i % 3 + .5) * a.Width / 3,
                                y + (i / 3 + .5) * a.Height / 3, size);
                    else
                    {
                        Label(f.Settings.Keys[0].ToString(), x + a.Width * .5, y + a.Height * .25, size);
                        Label(f.Settings.Keys[1].ToString(), x + a.Width * .25, y + a.Height * .5, size);
                        Label(f.Settings.Keys[2].ToString(), x + a.Width * .5, y + a.Height * .75, size);
                        Label(f.Settings.Keys[3].ToString(), x + a.Width * .75, y + a.Height * .5, size);
                    }
                }
            }
            foreach (var target in f.Targets)
            {
                if (target.Bounds.IsEmpty || !target.Label.StartsWith(f.Prefix, StringComparison.Ordinal)) continue;
                var box = target.Bounds;
                if (targetBorder != null)
                    dc.DrawRectangle(null, targetBorder, new Rect(box.X - f.Screen.X, box.Y - f.Screen.Y, box.Width, box.Height));
                if (target.Anchor != target.Center)
                {
                    var center = new Point(target.Center.X - f.Screen.X, target.Center.Y - f.Screen.Y);
                    dc.DrawLine(Line, center, new Point(target.Anchor.X - f.Screen.X, target.Anchor.Y - f.Screen.Y));
                    dc.DrawEllipse(Accent, Border, center, 3, 3);
                }
            }
            foreach (var target in f.Targets)
            {
                if (!target.Label.StartsWith(f.Prefix, StringComparison.Ordinal)) continue;
                var anchor = target.Bounds.IsEmpty ? target.Center : target.Anchor;
                Label(target.Label[f.Prefix.Length..], anchor.X - f.Screen.X,
                    anchor.Y - f.Screen.Y, f.Settings.FontSize * scale);
            }
            dc.Pop();
        }
    }
}
