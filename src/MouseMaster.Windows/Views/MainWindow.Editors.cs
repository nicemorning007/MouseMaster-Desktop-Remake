using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

using MouseMaster.Windows.Configuration;

namespace MouseMaster.Windows.Views;

public partial class MainWindow
{
    private Brush Muted => (Brush)FindResource("Muted");
    private Brush Accent => (Brush)FindResource("Accent");
    private ComboBox modifier = null!, activateKey = null!, identifyKey = null!;
    private ComboBox pauseModifier = null!, pauseKey = null!;
    private CheckBox exitOnUnboundKey = null!;
    private ComboBox precisionKey = null!;
    private ComboBox characterKey = null!;
    private CheckBox startAtLogin = null!;
    private ComboBox defaultHints = null!;
    private readonly ComboBox[] actions = new ComboBox[Preferences.Names.Length];
    private Slider initial = null!, maximum = null!, acceleration = null!, wheel = null!;
    private Slider columns = null!, rows = null!, font = null!;
    private CheckBox autoClick = null!, wholeScreen = null!, indicator = null!, closeToTray = null!;

    private void Edited()
    {
        if (loading) return;
        dirty = true;
        Notify("有未保存的更改。");
    }

    private StackPanel Group(StackPanel page, string title, string? description = null)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Heading") });
        if (description != null)
            panel.Children.Add(new TextBlock { Text = description, Style = (Style)FindResource("Note"),
                Margin = new Thickness(0, 0, 0, 10) });
        page.Children.Add(new Border { Child = panel, Style = (Style)FindResource("Card") });
        return panel;
    }

    private static void Row(Panel parent, string title, FrameworkElement editor)
    {
        var row = new DockPanel { Margin = new Thickness(0, 5, 16, 5) };
        DockPanel.SetDock(editor, Dock.Right);
        row.Children.Add(editor);
        row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        parent.Children.Add(row);
    }

    private ComboBox Key(Panel parent, string name, System.Collections.IEnumerable? options = null)
    {
        var box = new ComboBox { Width = options == null ? 86 : 170,
            ItemsSource = options ?? Preferences.Letters.Select(c => c.ToString()).ToArray() };
        AutomationProperties.SetName(box, name);
        box.SelectionChanged += (_, _) => Edited();
        Row(parent, name, box);
        return box;
    }

    private Slider Range(Panel parent, string title, int min, int max, int step, string unit)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var slider = new Slider { Minimum = min, Maximum = max, TickFrequency = step,
            SmallChange = step, LargeChange = step * 4, IsSnapToTickEnabled = true, Width = 210 };
        AutomationProperties.SetName(slider, title);
        var value = new TextBlock { Width = 122, TextAlignment = TextAlignment.Right, Foreground = Accent,
            VerticalAlignment = VerticalAlignment.Center, Text = $"{min} {unit}" };
        slider.ValueChanged += (_, _) => { value.Text = $"{slider.Value:0} {unit}"; Edited(); };
        panel.Children.Add(slider);
        panel.Children.Add(value);
        Row(parent, title, panel);
        return slider;
    }

    private CheckBox Option(Panel parent, string title)
    {
        var option = new CheckBox { Content = title, Margin = new Thickness(0, 4, 0, 4) };
        option.Click += (_, _) => Edited();
        parent.Children.Add(option);
        return option;
    }

    private void BuildEditors()
    {
        var global = Group(Keyboard, "全局快捷键", "部分 Win 组合键已被系统占用，如 Win + E。注册失败时请更换字母或组合修饰键。");
        modifier = Key(global, "组合修饰键", Preferences.Modifiers);
        activateKey = Key(global, "开启或结束鼠标控制");
        identifyKey = Key(global, "直接显示控件提示");
        var pause = Group(Keyboard, "临时停用", "按一次暂停，再按一次恢复。字母和数字需搭配修饰键，单键会在所有应用中生效。");
        pauseModifier = Key(pause, "暂停修饰键", Preferences.PauseModifiers);
        pauseKey = Key(pause, "暂停 / 恢复快捷键", Preferences.PauseKeys);
        foreach (var box in new[] { pauseModifier, pauseKey })
        {
            box.DisplayMemberPath = "Value";
            box.SelectedValuePath = "Key";
        }
        var map = Group(Keyboard, "鼠标控制模式", "每个动作使用不同的按键。Esc 始终可用，句号键可左击并退出。");
        precisionKey = Key(map, "精细移动（按住）", Preferences.PrecisionKeys);
        precisionKey.DisplayMemberPath = "Value";
        precisionKey.SelectedValuePath = "Key";
        var grid = new UniformGrid { Columns = 2 };
        map.Children.Add(grid);
        for (int i = 0; i < actions.Length; i++) actions[i] = Key(grid, Preferences.Names[i]);
        var selection = Group(Keyboard, "控件提示中选字", "快速选字沿用上方的按键。逐字选取可单独设键，两者不能相同。");
        characterKey = Key(selection, "逐字选取", Preferences.CharacterKeys);
        characterKey.DisplayMemberPath = "Value";
        characterKey.SelectedValuePath = "Key";

        var speeds = Group(Motion, "普通指针速度");
        initial = Range(speeds, "起步速度", 50, 1000, 10, "像素 / 秒");
        maximum = Range(speeds, "最高速度", 100, 4000, 10, "像素 / 秒");
        acceleration = Range(speeds, "加速度", 100, 6000, 50, "像素 / 秒²");
        Group(Motion, "慢速与快速移动", "按住 Shift 时，指针从每秒 150 像素加速到 230 像素。按住加速键（默认 V）时，从每秒 350 像素加速到 4500 像素。两档均使用独立的速度设置。");
        var scrolling = Group(Motion, "滚轮", "按住滚动修饰键再按方向键。左右方向用于水平滚动，实际滚动距离由目标应用决定。");
        wheel = Range(scrolling, "滚动速度", 1, 40, 1, "格 / 秒");
        Group(Motion, "精细移动", "按住精细移动键，指针以每秒 35 至 55 像素移动，滚轮也会减速。松开恢复原速。可在「快捷键」页更换按键。");
        Group(Motion, "拖动", "按住左键对应的按键并移动即可拖动。也可以使用锁定左键功能，再按一次释放。退出鼠标控制时会自动释放按键。");

        var labels = Group(Hints, "控件提示", "视觉识别只在触发时读取所选区域的屏幕像素，在本机处理，不保存截图。精确视觉会过滤低对比度和不确定的目标。");
        defaultHints = Key(labels, "默认识别方式", Preferences.HintSources);
        wholeScreen = Option(labels, "默认查找鼠标所在屏幕的控件（包括任务栏）");
        autoClick = Option(labels, "选中控件或字母网格标签后自动左击并退出");
        BuildLabelStyle();
        Group(Hints, "选字", "快速选字（默认 S）时，输入起始标签后按 Enter 只选该标签下的文字，或输入结束标签选取一段文字。控件提示中按逐字选取键（默认空格），可分别指定首尾字符，需应用提供 UIA 字符位置。两种方式均在当前窗口内拖选，退格键撤回，Esc 取消。");
        Group(Hints, "在提示中切换", "控件提示和选字时，按 ] 切换视觉与精确视觉，按 [ 使用 Windows UIA。控件提示中按分号显示网格，Tab 切换窗口与屏幕。");
        var mesh = Group(Hints, "字母网格", "未识别到控件时也会显示此网格。空间不足时会自动减少行列，避免标签重叠。");
        columns = Range(mesh, "最多列数", 4, 26, 1, "列");
        rows = Range(mesh, "最多行数", 3, 24, 1, "行");
        Group(Hints, "逐级定位", "四宫格模式按方向键保留一半区域。九宫格模式按 U I O、J K L、M , . 选择对应格子。按退格键撤回，空格重置，Enter 返回鼠标控制。");
        var general = Group(General, "常规设置");
        startAtLogin = Option(general, "开机自启（当前用户登录 Windows 后在托盘运行）");
        closeToTray = Option(general, "关闭窗口时最小化到托盘，双击托盘图标重新打开");
        indicator = Option(general, "鼠标控制时在屏幕顶部显示状态条");
        var mouse = Group(General, "鼠标控制", "关闭后，未绑定的按键仍会传给当前应用，鼠标控制保持开启。按 Esc 可随时退出鼠标控制。");
        exitOnUnboundKey = Option(mouse, "按下未绑定的按键时自动退出鼠标控制");
        Group(General, "临时停用", "用全局快捷键（默认 Pause）、左下角按钮或托盘菜单暂停和恢复。暂停时立即结束当前操作，只保留暂停 / 恢复快捷键。可在「快捷键」中改键。下次启动会重新启用。");
        Group(General, "MouseMaster-Windows", "Lite 和 Portable 共用当前 Windows 账户的设置。更换版本前，请先从托盘退出正在运行的程序。");
    }

    private void Fill(Preferences p)
    {
        loading = true;
        modifier.SelectedIndex = p.Modifier;
        activateKey.SelectedItem = p.Activate.ToString();
        identifyKey.SelectedItem = p.Identify.ToString();
        pauseModifier.SelectedValue = p.PauseModifier;
        pauseKey.SelectedValue = p.PauseKey;
        exitOnUnboundKey.IsChecked = p.ExitOnUnboundKey;
        precisionKey.SelectedValue = p.PrecisionKey;
        characterKey.SelectedValue = p.CharacterKey;
        for (int i = 0; i < actions.Length; i++) actions[i].SelectedItem = p.Keys[i].ToString();
        initial.Value = p.InitialSpeed;
        maximum.Value = p.MaxSpeed;
        acceleration.Value = p.Acceleration;
        wheel.Value = p.ScrollSpeed;
        columns.Value = p.Columns;
        rows.Value = p.Rows;
        font.Value = p.FontSize;
        autoClick.IsChecked = p.AutoClick;
        wholeScreen.IsChecked = p.WholeScreen;
        defaultHints.SelectedIndex = (int)p.DefaultHints;
        indicator.IsChecked = p.Indicator;
        closeToTray.IsChecked = p.MinimizeToTray;
        FillLabelStyle(p);
        loading = false;
    }

    private Preferences ReadEditors() => new()
    {
        Modifier = modifier.SelectedIndex,
        Activate = ((string)activateKey.SelectedItem)[0],
        Identify = ((string)identifyKey.SelectedItem)[0],
        PauseModifier = (uint)pauseModifier.SelectedValue,
        PauseKey = (int)pauseKey.SelectedValue,
        ExitOnUnboundKey = exitOnUnboundKey.IsChecked == true,
        PrecisionKey = (int)precisionKey.SelectedValue,
        CharacterKey = (int)characterKey.SelectedValue,
        Keys = string.Concat(actions.Select(box => (string)box.SelectedItem)),
        InitialSpeed = (int)initial.Value,
        MaxSpeed = (int)maximum.Value,
        Acceleration = (int)acceleration.Value,
        ScrollSpeed = (int)wheel.Value,
        Columns = (int)columns.Value,
        Rows = (int)rows.Value,
        FontSize = (int)font.Value,
        AutoClick = autoClick.IsChecked == true,
        WholeScreen = wholeScreen.IsChecked == true,
        DefaultHints = (HintSource)defaultHints.SelectedIndex,
        Indicator = indicator.IsChecked == true,
        MinimizeToTray = closeToTray.IsChecked == true,
        LabelFont = (string)labelFont.SelectedItem,
        LabelBackground = background.Rgb,
        LabelForeground = foreground.Rgb,
        LabelBorder = border.Rgb,
        HideLabelBorder = hideBorder.IsChecked == true,
        TargetBorder = targetBorder.Rgb,
        HideTargetBorder = hideTargetBorder.IsChecked == true,
        BackgroundTransparency = (int)transparency.Value,
        DarkLabels = background.Rgb == Preferences.Ink && foreground.Rgb == Preferences.White
    };

    private void RefreshHome()
    {
        var p = settings;
        Activation.Text = p.Chord(p.Activate);
        Directions.Text = $"进入或退出鼠标控制\nShift 减速，{p.PrecisionLabel} 精细移动，{p[Command.Fast]} 加速";
        if (MotionNav.IsChecked == true) Description.Text = MotionDescription;
        KeyMap.Children.Clear();
        void KeyRow(params (Command Key, string Action)[] keys)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (key, action) in keys)
            {
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(new TextBlock { Text = p[key].ToString(), FontSize = 19,
                    FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
                stack.Children.Add(new TextBlock { Text = action, FontSize = 12, Foreground = Muted,
                    HorizontalAlignment = HorizontalAlignment.Center });
                row.Children.Add(new Border { Background = key <= Command.Right ? Brushes.White :
                    new SolidColorBrush(Color.FromRgb(255, 222, 178)), Width = 68, Height = 60,
                    CornerRadius = new CornerRadius(8), Margin = new Thickness(4), Child = stack });
            }
            KeyMap.Children.Add(row);
        }
        KeyRow((Command.LeftButton, "左键"), (Command.Up, "↑"), (Command.RightButton, "右键"));
        KeyRow((Command.Left, "←"), (Command.Down, "↓"), (Command.Right, "→"));
        Shortcuts.Children.Clear();
        void Shortcut(string name, string value)
        {
            var key = new TextBlock { Text = value, Foreground = Accent, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center };
            Row(Shortcuts, name, key);
        }
        Shortcut("控件提示", p.Chord(p.Identify));
        toggleItem.ShortcutKeyDisplayString = input.PauseAvailable ? p.PauseChord : "";
        Shortcut("暂停 / 恢复", input.PauseAvailable ? p.PauseChord : "未注册");
        Shortcut("快速选字", p[Command.SelectText].ToString());
        Shortcut("鼠标前进", p[Command.Forward].ToString());
        Shortcut("鼠标后退", p[Command.Back].ToString());
        Shortcut("滚动", $"{p[Command.Scroll]} + 方向键");
        Shortcut("中键", p[Command.MiddleButton].ToString());
        Shortcut("锁定 / 释放左键", p[Command.Drag].ToString());
        Shortcut("四宫格", p[Command.Grid].ToString());
        Shortcut("九宫格", p[Command.Recursive].ToString());
        Shortcut("字母网格", p[Command.Hints].ToString());
        Shortcut("切换屏幕", p[Command.Screen].ToString());
        Shortcut("左击并退出", ".");
        Shortcut("退出控制", $"{p[Command.Quit]} 或 Esc");
        Shortcut("控件提示中逐字选取", p.CharacterLabel);
        Guide.Text = $"按 {p.Chord(p.Identify)}，或在鼠标控制中按 {p[Command.Controls]}。按 Tab 切换当前窗口和整个屏幕，输入目标上的字母。" +
            (p.AutoClick ? "选中后自动左击并退出。" : $"选中后按 {p[Command.LeftButton]} 左击，或按 {p[Command.RightButton]} 右击。");
    }
}
