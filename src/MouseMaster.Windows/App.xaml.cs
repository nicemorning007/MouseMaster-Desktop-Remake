using System;
using System.Threading;
using System.Windows;

using MouseMaster.Windows.Views;

namespace MouseMaster.Windows;

public partial class App : Application
{
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? registration;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        activate = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\MouseMaster.Desktop.Show", out bool first);
        if (!first)
        {
            activate.Set();
            Shutdown();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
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
