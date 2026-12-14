using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;
using Brushes = System.Windows.Media.Brushes;

using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Input;

namespace MouseMaster.Windows.Views;

public partial class MainWindow : Window
{
    private readonly InputHost input;
    private readonly Overlay overlay;
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ToolStripMenuItem toggleItem = new();
    private readonly Icon icon;
    private Preferences settings = new();
    private bool enabled, exiting, dirty, loading;
    private Mode mode;
    internal bool CanStartHidden => enabled && Notice.Foreground != Brushes.Firebrick;

    public MainWindow()
    {
        InitializeComponent();
        VersionLabel.Text = $"v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}";
        string? error = null;
        try { settings = Preferences.Load(); }
        catch (Exception e) { error = $"设置读取失败，已使用默认值。{e.Message}"; }
        overlay = new Overlay();
        input = new InputHost(frame => Dispatcher.InvokeAsync(() => Display(frame)),
            token => Dispatcher.InvokeAsync(() =>
            {
                if (!overlay.IsVisible) return false;
                overlay.Hide();
                return true;
            }, System.Windows.Threading.DispatcherPriority.Normal, token).Task);
        icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开 MouseMaster", null, (_, _) => Restore());
        toggleItem.Click += (_, _) => ToggleShortcuts();
        input.ToggleRequested += () => Dispatcher.InvokeAsync(ToggleShortcuts);
        menu.Items.Add(toggleItem);
        menu.Items.Add("结束当前操作", null, (_, _) => input.Cancel());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Exit(this, new RoutedEventArgs()));
        tray = new Forms.NotifyIcon { Icon = icon, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => Restore();
        BuildEditors();
        Fill(settings);
        try { startAtLogin.IsChecked = LoginStartup.Enabled; }
        catch (Exception e)
        {
            startAtLogin.IsEnabled = false;
            error ??= $"无法读取开机自启设置。{e.Message}";
        }
        HomeNav.IsChecked = true;
        if (TryConfigure(settings, false, startup: true))
        {
            ToggleShortcuts();
            if (!input.PauseAvailable)
                error ??= PauseWarning;
        }
        RefreshHome();
        if (error != null) Notify(error, true);
    }

    private void Display(OverlayFrame frame)
    {
        if (exiting) return;
        mode = frame.Mode;
        overlay.Display(frame);
        RefreshState();
        if (frame.Mode == Mode.Idle && frame.Status.Length > 0) Notify(frame.Status, true);
    }

    private void RefreshState()
    {
        State.Text = !enabled ? "快捷键已暂停" : mode switch
        {
            Mode.Idle => "等待快捷键",
            Mode.Mouse => "鼠标控制中",
            Mode.Controls => "控件提示中",
            Mode.Text => "选字中",
            _ => "网格定位中"
        };
        StateDot.Fill = enabled ? Brushes.SeaGreen : Brushes.DarkOrange;
        toggleItem.Text = enabled ? "暂停快捷键" : "启用快捷键";
        Toggle.Content = toggleItem.Text;
        tray.Text = $"MouseMaster · {State.Text}";
    }

    private void Notify(string text, bool error = false)
    {
        Notice.Text = text;
        Notice.Foreground = error ? Brushes.Firebrick : Muted;
    }

    private string MotionDescription => $"按住方向键持续移动。按住 Shift 减速，按住 {settings.PrecisionLabel} 精细移动。";
    private string PauseWarning => $"无法注册 {settings.PauseChord}，请在「快捷键」中更换暂停 / 恢复快捷键。";

    private void Navigate(object sender, RoutedEventArgs args)
    {
        StackPanel[] pages = [Home, Keyboard, Motion, Hints, General];
        RadioButton[] items = [HomeNav, KeyNav, MotionNav, HintNav, GeneralNav];
        string[] descriptions = [
            "这里显示当前生效的按键。进入鼠标控制后，按 Esc 即可退出。",
            "暂停 / 恢复可在任意窗口使用。鼠标动作键仅在对应模式下生效。",
            MotionDescription,
            "通过字母标签或逐步缩小网格，定位屏幕上的目标。",
            "管理开机自启、窗口关闭行为、屏幕提示和鼠标控制退出方式。"
        ];
        int index = Array.IndexOf(items, sender);
        for (int i = 0; i < pages.Length; i++)
            pages[i].Visibility = index == i ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = items[index].Content.ToString();
        Description.Text = descriptions[index];
        Actions.Visibility = index == 0 && !dirty ? Visibility.Collapsed : Visibility.Visible;
        Scroll.ScrollToTop();
        if (!dirty && Notice.Foreground != Brushes.Firebrick)
            Notify(index == 0 ? "请先退出其他使用相同快捷键的控鼠程序。" : "保存后立即生效，无需重启。");
    }

    private bool TryConfigure(Preferences next, bool enable, bool startup = false)
    {
        try
        {
            input.Configure(next, enable, startup);
            enabled = enable;
            return true;
        }
        catch (Exception e)
        {
            enabled = input.Enabled;
            Notify(e.Message, true);
            return false;
        }
        finally { RefreshState(); }
    }

    private void ToggleEnabled(object sender, RoutedEventArgs args) => ToggleShortcuts();

    private void ToggleShortcuts()
    {
        if (exiting) return;
        try
        {
            input.SetEnabled(!enabled);
            enabled = !enabled;
            Notify(enabled ? "快捷键已启用。" : input.PauseAvailable
                ? $"已暂停，按 {settings.PauseChord} 恢复。" : "已暂停，可在托盘菜单中恢复。");
        }
        catch (Exception e) { Notify(e.Message, true); }
        finally { RefreshState(); }
    }

    private void Defaults(object sender, RoutedEventArgs args)
    {
        Fill(new Preferences());
        if (startAtLogin.IsEnabled) startAtLogin.IsChecked = false;
        Edited();
        Notify("所有页面已恢复默认值，保存后生效。");
    }

    private void Apply(object sender, RoutedEventArgs args)
    {
        try
        {
            background.Validate();
            foreground.Validate();
            border.Validate();
            targetBorder.Validate();
            var next = ReadEditors();
            next.Validate();
            if (!TryConfigure(next, enabled)) return;
            try
            {
                if (startAtLogin.IsEnabled) LoginStartup.Save(next, startAtLogin.IsChecked == true);
                else next.Save();
            }
            catch
            {
                TryConfigure(settings, enabled);
                throw;
            }
            settings = next;
            dirty = false;
            RefreshHome();
            if (Home.IsVisible) Actions.Visibility = Visibility.Collapsed;
            if (!input.PauseAvailable) Notify($"设置已保存。{PauseWarning}", true);
            else Notify(enabled ? "设置已保存并生效。" : $"设置已保存。按 {settings.PauseChord} 恢复。");
        }
        catch (Exception e) { Notify(e.Message, true); }
    }

    private void Exit(object sender, RoutedEventArgs args)
    {
        exiting = true;
        Close();
    }

    internal void Restore()
    {
        if (exiting) return;
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!exiting && settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (dirty && MessageBox.Show(this, "有尚未保存的更改，仍要退出吗？", "MouseMaster",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            exiting = false;
            e.Cancel = true;
            return;
        }
        exiting = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        input.Dispose();
        overlay.Close();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        icon.Dispose();
        base.OnClosed(e);
    }
}
