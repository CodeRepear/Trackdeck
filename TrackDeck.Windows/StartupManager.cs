using Microsoft.Win32;

namespace TrackDeck.Windows;

/// <summary>
/// Manages per-user automatic launch via HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run
/// (zero elevation required).
/// </summary>
public static class StartupManager
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TrackDeck";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string? Error) SetEnabled(bool enabled, string? exePathOverride = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return (true, null);
            }

            string? exePath = exePathOverride ?? Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return (false, "Could not locate TrackDeck executable.");

            // Ensure Windows Explorer can locate a custom DOTNET_ROOT (e.g. D:\Program Files\dotnet)
            // when launching TrackDeck.exe at sign-in with zero console window flash.
            string? processDotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT", EnvironmentVariableTarget.Process);
            string? userDotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT", EnvironmentVariableTarget.User);
            if (!Directory.Exists(@"C:\Program Files\dotnet") &&
                !string.IsNullOrWhiteSpace(processDotnetRoot) &&
                string.IsNullOrWhiteSpace(userDotnetRoot))
            {
                Environment.SetEnvironmentVariable("DOTNET_ROOT", processDotnetRoot, EnvironmentVariableTarget.User);
            }

            key.SetValue(ValueName, $"\"{exePath}\"");
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
