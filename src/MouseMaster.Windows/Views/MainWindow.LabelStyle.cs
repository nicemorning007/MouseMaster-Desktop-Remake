using System;
using System.Globalization;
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
    private CheckBox hideBorder = null!, hideTargetBorder = null!;
    private readonly ColorField background = new("标签背景颜色"), foreground = new("标签字体颜色"),
        border = new("标签边框颜色"), targetBorder = new("目标边框颜色");
    private readonly TextBlock sample = new() { Text = "AS", FontWeight = FontWeights.Bold };
    private readonly Border sampleBox = new() { CornerRadius = new(4), Padding = new(5, 2, 5, 2) };
    private readonly Border sampleTarget = new() { Width = 144, Height = 52,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    private sealed class ColorField(string title)
    {
        private readonly TextBox input = new() { Width = 112, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly Border swatch = new() { Width = 36, Height = 18, BorderThickness = new(1),
            BorderBrush = Brushes.Silver, CornerRadius = new(3) };
        private bool valid;
        internal int Rgb { get; private set; }

        internal void Set(int rgb) => input.Text = $"#{rgb:X6}";

        internal void Validate()
        {
            if (!valid) throw new InvalidOperationException($"{title}需要六位十六进制颜色，例如 #FFDF6B。");
        }

        internal void AddTo(Panel group, Action changed)
        {
            var button = new Button { Content = swatch, Padding = new(8, 4, 8, 4), Margin = new(8, 0, 0, 0) };
            AutomationProperties.SetName(input, title + "十六进制值");
            AutomationProperties.SetName(button, "选择" + title);
            input.TextChanged += (_, _) =>
            {
                var hex = input.Text.Trim();
                if (hex.StartsWith('#')) hex = hex[1..];
                if (hex.Length == 6 && int.TryParse(hex, NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out int rgb))
                {
                    valid = true;
                    Rgb = rgb;
                    swatch.Background = LabelStyle.Brush(rgb);
                    input.ClearValue(Control.BorderBrushProperty);
                }
                else
                {
                    valid = false;
                    input.BorderBrush = Brushes.Firebrick;
                }
                changed();
            };
            button.Click += (_, _) =>
            {
                using var picker = new Forms.ColorDialog { FullOpen = true,
                    Color = System.Drawing.Color.FromArgb(Rgb | unchecked((int)0xFF000000)) };
                if (picker.ShowDialog() == Forms.DialogResult.OK) Set(picker.Color.ToArgb() & 0xFFFFFF);
            };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(input);
            panel.Children.Add(button);
            Row(group, title, panel);
        }
    }

    private void BuildLabelStyle()
    {
        var group = Group(Hints, "UI Hint 标签样式", "输入六位十六进制颜色（如 #FFDF6B 或 FFDF6B），也可以点击色块选色。");
        sampleBox.Child = sample;
        sampleBox.HorizontalAlignment = HorizontalAlignment.Center;
        sampleBox.VerticalAlignment = VerticalAlignment.Center;
        sampleTarget.Child = sampleBox;
        group.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(235, 240, 250)),
            CornerRadius = new(8), Height = 72, Child = sampleTarget, Margin = new(0, 0, 16, 8) });
        labelFont = Key(group, "标签字体", Fonts.SystemFontFamilies.Select(f => f.Source)
            .Append("Consolas").Distinct().OrderBy(name => name).ToArray());
        labelFont.Width = 250;
        labelFont.SelectionChanged += (_, _) => PreviewLabels();
        font = Range(group, "标签字号", 11, 26, 1, "像素");
        font.ValueChanged += (_, _) => PreviewLabels();
        void Changed() { PreviewLabels(); Edited(); }
        background.AddTo(group, Changed);
        foreground.AddTo(group, Changed);
        border.AddTo(group, Changed);
        hideBorder = Option(group, "隐藏标签边框");
        hideBorder.Click += (_, _) => PreviewLabels();
        targetBorder.AddTo(group, Changed);
        hideTargetBorder = Option(group, "隐藏目标边框（保留定位连线）");
        hideTargetBorder.Click += (_, _) => PreviewLabels();
        transparency = Range(group, "背景透明度", 0, 100, 1, "%");
        transparency.ValueChanged += (_, _) => PreviewLabels();
        var presets = new StackPanel { Orientation = Orientation.Horizontal };
        void Preset(string name, int fill, int text, int outline)
        {
            var button = new Button { Content = name, Width = 66, Padding = new(4), Margin = new(8, 0, 0, 0) };
            button.Click += (_, _) =>
            {
                background.Set(fill);
                foreground.Set(text);
                border.Set(outline);
                targetBorder.Set(Preferences.Cyan);
            };
            presets.Children.Add(button);
        }
        Preset("经典", Preferences.Gold, Preferences.Ink, Preferences.Ink);
        Preset("深色", Preferences.Ink, Preferences.White, Preferences.Mint);
        Row(group, "预设配色", presets);
    }

    private void FillLabelStyle(Preferences p)
    {
        labelFont.SelectedItem = p.LabelFont;
        if (labelFont.SelectedIndex < 0) labelFont.SelectedItem = "Consolas";
        background.Set(p.LabelBackground);
        foreground.Set(p.LabelForeground);
        border.Set(p.LabelBorder);
        hideBorder.IsChecked = p.HideLabelBorder;
        targetBorder.Set(p.TargetBorder);
        hideTargetBorder.IsChecked = p.HideTargetBorder;
        transparency.Value = p.BackgroundTransparency;
        PreviewLabels();
    }

    private void PreviewLabels()
    {
        if (labelFont.SelectedItem is not string family) return;
        sample.FontFamily = new FontFamily(family);
        sample.FontSize = font.Value;
        sample.Foreground = LabelStyle.Brush(foreground.Rgb);
        sampleBox.Background = LabelStyle.Brush(background.Rgb, (int)transparency.Value);
        sampleBox.BorderBrush = LabelStyle.Brush(border.Rgb);
        bool dark = background.Rgb == Preferences.Ink && foreground.Rgb == Preferences.White;
        sampleBox.BorderThickness = new(hideBorder.IsChecked == true ? 0 : dark ? 2 : 1.5);
        sampleTarget.BorderBrush = LabelStyle.Brush(targetBorder.Rgb, 24);
        sampleTarget.BorderThickness = new(hideTargetBorder.IsChecked == true ? 0 : 1.5);
    }
}
