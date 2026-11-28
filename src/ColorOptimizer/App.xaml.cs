using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using ColorOptimizer.Native;
using ColorOptimizer.Services;
using ColorOptimizer.Views;

namespace ColorOptimizer;

/// <summary>
/// Application entry point. Initialises the colour engine, loads persisted
/// settings, runs the first-start wizard and opens the main window.
/// </summary>
public partial class App : Application
{
    private ColorEffectEngine? _engine;
    private SettingsService? _settings;
    private SingleInstance? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // A crash must never surface as a modal box on top of a fullscreen game,
        // so unhandled UI exceptions are logged and swallowed.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        // Must come before anything touches settings or the screen.
        _instance = SingleInstance.Acquire(SettingsService.DefaultDirectory);

        if (!_instance.IsFirst)
        {
            // This process was just started by the user, so it may hand the
            // foreground right to the copy that is already running.
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            _instance.SignalFirst();
            Shutdown();
            return;
        }

        _instance.Listen(() => Dispatcher.BeginInvoke(new Action(ShowRunningWindow)));

        _settings = new SettingsService();
        var settings = _settings.Load();

        _engine = new ColorEffectEngine();
        var magInitialized = _engine.Initialize();

        // NVIDIA Digital Vibrance (a no-op on AMD/Intel, where nvapi64.dll is absent).
        NvApi.Initialize();

        // First-run wizard: detect the GPU, explain what Color Optimizer is and how it works.
        if (!settings.FirstRunCompleted)
        {
            var welcome = new WelcomeWindow(GpuDetector.Detect())
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            welcome.ShowDialog();

            settings.FirstRunCompleted = true;
            _settings.SaveNow(settings);
        }

        var main = new MainWindow(settings, _settings, _engine, magInitialized);
        MainWindow = main;
        main.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Restore original colours (identity matrix + saved gamma ramps) and
        // free the Magnification API. The settings flush must happen first so a
        // slider moved a moment before quitting is not lost to the debounce.
        try
        {
            _settings?.Dispose();
            _engine?.Dispose();

            // A second copy exits before initialising anything.
            if (_instance?.IsFirst == true)
                NvApi.Unload();

            _instance?.Dispose();
        }
        catch
        {
            // Best effort; never crash on exit.
        }

        base.OnExit(e);
    }

    /// <summary>Brings the existing window forward when the app is started again.</summary>
    private void ShowRunningWindow()
    {
        if (MainWindow is MainWindow main)
        {
            main.ShowMainWindow();
            return;
        }

        // The first-run wizard is still open.
        foreach (Window window in Windows)
        {
            if (window.IsVisible)
            {
                window.Activate();
                return;
            }
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError(e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogError(ex);
    }

    /// <summary>Appends to the log next to settings.json. No telemetry, no network.</summary>
    private static void LogError(Exception ex)
    {
        try
        {
            var dir = SettingsService.DefaultDirectory;
            Directory.CreateDirectory(dir);

            File.AppendAllText(
                Path.Combine(dir, "error.log"),
                $"[{DateTimeOffset.Now:O}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never be the reason the app dies.
        }
    }
}
