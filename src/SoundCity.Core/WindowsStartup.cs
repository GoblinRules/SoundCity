using Microsoft.Win32;

namespace SoundCity.Core;

/// <summary>Per-user Windows sign-in startup registration (HKCU Run). Always opt-in.</summary>
public static class WindowsStartup
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SoundCity";

    public static string FormatCommand(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path is required.", nameof(executablePath));
        return $"\"{Path.GetFullPath(executablePath)}\" --tray";
    }

    public static bool IsEnabled(string? executablePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var existing = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(existing)) return false;
            if (string.IsNullOrWhiteSpace(executablePath)) return true;
            return string.Equals(existing.Trim(), FormatCommand(executablePath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled, string executablePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new IOException("Windows startup registry key could not be opened.");
        if (enabled)
            key.SetValue(ValueName, FormatCommand(executablePath), RegistryValueKind.String);
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
