using System;
using Microsoft.Win32;

namespace MouseMaster.Windows.Configuration;

internal static class LoginStartup
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "MouseMaster.Desktop";
    internal const string Argument = "--startup";

    private static string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Run);
        return key?.GetValue(Name) as string;
    }

    internal static bool Enabled => !string.IsNullOrEmpty(Read());

    internal static void Save(Preferences settings, bool enabled)
    {
        string? previous = Read();
        string? command = enabled ? $"\"{Environment.ProcessPath}\" {Argument}" : null;
        if (previous == command)
        {
            settings.Save();
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(Run);
        void Write(string? value)
        {
            if (value == null) key.DeleteValue(Name, false);
            else key.SetValue(Name, value);
        }
        Write(command);
        try { settings.Save(); }
        catch
        {
            Write(previous);
            throw;
        }
    }
}
