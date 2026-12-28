// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using EZDiff.Models;
using EZDiff.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace EZDiff;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private MainWindow? _window;

    public static Window? MainWindow { get; private set; }
    public static nint MainWindowHandle { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        MainWindow = _window;
        MainWindowHandle = WindowNative.GetWindowHandle(_window);
        _window.Closed += OnMainWindowClosed;

        ApplyTheme(SettingsService.Instance.Current.Theme);
        _window.Activate();

        // Support launching with 1 or 2 file paths: EZDiff.exe originalFile newFile
        string[] cmdArgs = Environment.GetCommandLineArgs();
        if (cmdArgs.Length >= 2)
        {
            List<string> fileArgs = [];
            foreach (string rawArg in cmdArgs.Skip(1))
            {
                if (fileArgs.Count >= 2) break;
                try
                {
                    if (!string.IsNullOrWhiteSpace(rawArg))
                    {
                        string fullPath = Path.GetFullPath(rawArg);
                        if (File.Exists(fullPath))
                        {
                            fileArgs.Add(fullPath);
                        }
                    }
                }
                catch
                {
                    // Ignore invalid path characters in unrelated command-line switches.
                }
            }

            if (fileArgs.Count > 0)
            {
                string? orig = fileArgs[0];
                string? newer = fileArgs.Count > 1 ? fileArgs[1] : null;
                _ = OpenInitialFilesSafelyAsync(_window, orig, newer);
            }
        }
    }

    private static async Task OpenInitialFilesSafelyAsync(MainWindow window, string? orig, string? newer)
    {
        try
        {
            await window.OpenFilesInCompareAsync(orig, newer);
        }
        catch (Exception ex)
        {
            WriteDiagnosticLog("StartupFileLoad", ex);
        }
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (_window is not null)
        {
            _window.Closed -= OnMainWindowClosed;
            _window = null;
        }

        MainWindow = null;
        MainWindowHandle = 0;
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        WriteDiagnosticLog("AppUnhandledException", e.Exception);

        // Prevent abrupt force-close on recoverable UI/WinRT teardown exceptions
        if (e.Exception is ObjectDisposedException or OperationCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            e.Handled = true;
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteDiagnosticLog("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    internal static void WriteDiagnosticLog(string context, Exception? exception)
    {
        if (exception is null) return;
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string logDir = Path.Combine(localAppData, "EZDiff");
            Directory.CreateDirectory(logDir);
            string logPath = Path.Combine(logDir, "last-error.log");
            string entry = $"[{DateTimeOffset.Now:O}] {context}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}";
            File.WriteAllText(logPath, entry);
        }
        catch
        {
            // Never throw from diagnostic logging.
        }
    }

    public static void ApplyTheme(AppThemePreference preference)
    {
        if (MainWindow?.Content is not FrameworkElement rootElement)
        {
            return;
        }

        ElementTheme theme = preference switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        rootElement.RequestedTheme = theme;

        // Keep Windows 11 title bar caption buttons legible across light and dark themes.
        try
        {
            if (AppWindowTitleBar.IsCustomizationSupported()
                && MainWindow?.AppWindow?.TitleBar is AppWindowTitleBar titleBar)
            {
                bool isDark = rootElement.ActualTheme == ElementTheme.Dark;
                titleBar.ButtonForegroundColor = isDark ? Colors.White : Colors.Black;
                titleBar.ButtonInactiveForegroundColor = isDark
                    ? Windows.UI.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)
                    : Windows.UI.Color.FromArgb(0x99, 0x00, 0x00, 0x00);
            }
        }
        catch
        {
            // Ignore title bar updates if the window is closing or unsupported on older OS builds.
        }
    }
}
