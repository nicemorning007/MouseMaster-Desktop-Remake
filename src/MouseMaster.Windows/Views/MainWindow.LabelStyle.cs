using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Hints;
using Forms = System.Windows.Forms;

namespace MouseMaster.Windows.Views;

public partial class MainWindow
{
    private ComboBox labelFont = null!;
    private Slider transparency = null!;
    private int backgroundColor, foregroundColor;
    private readonly Button backgroundButton = new(), foregroundButton = new();
    private readonly TextBlock sample = new() { Text = "AS", FontWeight = FontWeights.Bold };
    private readonly Border sampleBox = new() { CornerRadius = new(4), Padding = new(5, 2, 5, 2) };

    private void BuildLabelStyle()
    {
        var group = Group(Hints, "UI Hint 标签样式", "背景透明度为 0% 时完全不透明，100% 时只保留文字和边框。");
        sampleBox.Child = sample;
        sampleBox.HorizontalAlignment = HorizontalAlignment.Center;
        sampleBox.VerticalAlignment = VerticalAlignment.Center;
        group.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(235, 240, 250)),
            CornerRadius = new(8), Height = 64, Child = sampleBox, Margin = new(0, 0, 16, 8) });
        labelFont = Key(group, "标签字体", Fonts.SystemFontFamilies.Select(f => f.Source)
            .Append("Consolas").Distinct().OrderBy(name => name).ToArray());
        labelFont.Width = 250;
        labelFont.SelectionChanged += (_, _) => PreviewLabels();
        font = Range(group, "标签字号", 11, 26, 1, "像素");
        font.ValueChanged += (_, _) => PreviewLabels();
        void ColorRow(Button button, string title, bool background)
        {
            button.Width = 140;
            button.Padding = new(8, 4, 8, 4);
            AutomationProperties.SetName(button, title);
            button.Click += (_, _) =>
            {
                int current = background ? backgroundColor : foregroundColor;
                using var picker = new Forms.ColorDialog { FullOpen = true,
                    Color = System.Drawing.Color.FromArgb(current | unchecked((int)0xFF000000)) };
                if (picker.ShowDialog() != Forms.DialogResult.OK) return;
                int rgb = picker.Color.ToArgb() & 0xFFFFFF;
                if (background) backgroundColor = rgb;
                else foregroundColor = rgb;
                PreviewLabels();
                Edited();
            };
            Row(group, title, button);
        }
        ColorRow(backgroundButton, "标签背景颜色", true);
        ColorRow(foregroundButton, "标签字体颜色", false);
        transparency = Range(group, "背景透明度", 0, 100, 1, "%");
        transparency.ValueChanged += (_, _) => PreviewLabels();
        var presets = new StackPanel { Orientation = Orientation.Horizontal };
        void Preset(string name, int background, int foreground)
        {
            var button = new Button { Content = name, Width = 66, Padding = new(4), Margin = new(8, 0, 0, 0) };
            button.Click += (_, _) =>
            {
                backgroundColor = background;
                foregroundColor = foreground;
                PreviewLabels();
                Edited();
            };
            presets.Children.Add(button);
        }
        Preset("经典", Preferences.Gold, Preferences.Ink);
        Preset("深色", Preferences.Ink, Preferences.White);
        Row(group, "预设配色", presets);
    }

    private void FillLabelStyle(Preferences p)
    {
        labelFont.SelectedItem = p.LabelFont;
        if (labelFont.SelectedIndex < 0) labelFont.SelectedItem = "Consolas";
        backgroundColor = p.LabelBackground;
        foregroundColor = p.LabelForeground;
        transparency.Value = p.BackgroundTransparency;
        PreviewLabels();
    }

    private void PreviewLabels()
    {
        if (labelFont.SelectedItem is not string family) return;
        static void Swatch(Button button, int rgb)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new Border { Background = LabelStyle.Brush(rgb), Width = 18, Height = 18,
                BorderThickness = new(1), BorderBrush = Brushes.Silver, CornerRadius = new(3) });
            content.Children.Add(new TextBlock { Text = $"#{rgb:X6}", Margin = new(10, 0, 0, 0) });
            button.Content = content;
        }
        Swatch(backgroundButton, backgroundColor);
        Swatch(foregroundButton, foregroundColor);
        sample.FontFamily = new FontFamily(family);
        sample.FontSize = font.Value;
        sample.Foreground = LabelStyle.Brush(foregroundColor);
        sampleBox.Background = LabelStyle.Brush(backgroundColor, (int)transparency.Value);
        bool dark = backgroundColor == Preferences.Ink && foregroundColor == Preferences.White;
        sampleBox.BorderBrush = dark ? LabelStyle.Brush(0x2FDFCA) : LabelStyle.Brush(Preferences.Ink);
        sampleBox.BorderThickness = new(dark ? 2 : 1.5);
    }
}
