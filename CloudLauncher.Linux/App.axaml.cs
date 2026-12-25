using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher;

/// <summary>The Linux launcher's start: what the Windows App.xaml.cs does, with the desktop's own ways of doing it.</summary>
public partial class App : Avalonia.Application
{
    private static AppState? _state;

    /// <summary>Every service, built on first use (after <see cref="Program"/> has set up the UI thread hooks).</summary>
    public static AppState State => _state ??= new AppState();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Wpf.WpfRules.Install(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Keyboard.Watch();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            CatchUiFaults();
            // The user's look before the first window, so nothing paints in the stock palette first.
            ThemeService.ApplyLook(State.Settings);
            Views.ModOptionsMenu.ApplyUpdateButtonLabel();
            UiSounds.Install();
            WarmRememberedScans();
            MigrateManualContentCompatibility();
            Views.DeviceCodeCard.Install();
            Views.LinuxSettings.Install();
            // Not here yet (Views/MinecraftHostWindow.cs); a settings file from Windows may ask for it.
            State.Settings.UseCustomGameWindow = false;

            var window = new MainWindow();
            desktop.MainWindow = window;
            window.Opened += (_, _) => DispatcherTimer.RunOnce(StartGuard.WindowIsUp, TimeSpan.FromSeconds(3));
            desktop.Exit += (_, _) => { StartGuard.WindowIsUp(); FlushBoards(); AppLog.Flush(); };
            LinuxSingleInstance.Listen(() => Dispatcher.UIThread.Post(() => WindowPlacementStore.ShowAgain(window)));
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Backstop so an exception escaping an event handler does not take the launcher down, perhaps in the middle of a
    /// Minecraft session.</summary>
    private static void CatchUiFaults() => Dispatcher.UIThread.UnhandledException += (_, args) =>
    {
        AppLog.LogError("UI", args.Exception);
        AppLog.Flush();
        args.Handled = true;
        MessageBox.Show($"Something went wrong:\n\n{args.Exception.Message}\n\n"
            + "The details are in the launcher log (Settings, About, Open logs folder).",
            "CloudLauncher", MessageBoxButton.OK, MessageBoxImage.Warning);
    };

    /// <summary>Planning boards write their file a moment after the last change: whatever is still waiting goes to disk before
    /// the launcher does.</summary>
    private static void FlushBoards()
    {
        try
        {
            _state?.ModPlans.Flush();
            _state?.PlanSync.Flush();
        }
        catch (Exception ex) { AppLog.Log("plans", "Could not write the boards on exit: " + ex.Message); }
    }

    /// <summary>Converts the pre-1.7.0 per-item instance lists into rules, once; see the Windows launcher's method of this name.</summary>
    private static void MigrateManualContentCompatibility() => Task.Run(() =>
    {
        try
        {
            var report = State.ContentDefaults.MigrateManualCompatibility();
            if (!report.AlreadyDone) AppLog.Log("content-defaults", report.Summary());
        }
        catch (Exception ex) { AppLog.LogError("content-defaults", ex); }
    });

    /// <summary>Reads the remembered folder scans off the UI thread, before any page asks for one. A cache joins the registry when
    /// its owner's class constructor runs, so a new owner has to be added here as on Windows.</summary>
    private static void WarmRememberedScans()
    {
        try
        {
            foreach (var owner in new[] { typeof(ConfigHubService), typeof(Views.WorldsView), typeof(Views.ResourcePacksView), typeof(Views.ShaderPacksView) })
                RuntimeHelpers.RunClassConstructor(owner.TypeHandle);
            _ = ScanCaches.PreloadAsync();
        }
        catch (Exception ex) { AppLog.LogError("scan-cache", ex); }
    }
}
