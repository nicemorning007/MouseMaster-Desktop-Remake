using System;
using System.Threading;
using System.Windows;

using MouseMaster.Windows.Views;
using MouseMaster.Windows.Configuration;

namespace MouseMaster.Windows;

public partial class App : Application
{
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? registration;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool startup = Array.Exists(e.Args, arg => arg == LoginStartup.Argument);
        activate = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\MouseMaster.Desktop.Show", out bool first);
        if (!first)
        {
            if (!startup) activate.Set();
            Shutdown();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        if (!startup || !window.CanStartHidden) window.Show();
        registration = ThreadPool.RegisterWaitForSingleObject(activate,
            (_, _) => Dispatcher.InvokeAsync(window.Restore), null, Timeout.Infinite, false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        registration?.Unregister(null);
        activate?.Dispose();
        base.OnExit(e);
    }
}
