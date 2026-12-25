using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Views;

namespace Showcase;

/// <summary>Renders the real launcher off-screen against a fake local server and a fictional
/// account, for checking layouts and for the website's screenshots. Windows are parked at -24000
/// and never activated, and the real profile, server and stores are never touched.</summary>
public static class Program
{
    /// <summary>"showcase", or CL_SHOWCASE_PROFILE so several harnesses can run side by side.</summary>
    public static readonly string ProfileName =
        Environment.GetEnvironmentVariable("CL_SHOWCASE_PROFILE") is { Length: > 0 } p ? p : "showcase";

    /// <summary>5088, or CL_SHOWCASE_PORT.</summary>
    public static readonly int Port =
        int.TryParse(Environment.GetEnvironmentVariable("CL_SHOWCASE_PORT"), out var port) && port > 0 ? port : 5088;
    private static string _out = "";
    private static StreamWriter? _log;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static string ProfileDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CloudLauncher", ProfileName);
    public static string PacksRoot => Path.Combine(AppContext.BaseDirectory, "showcase-packs-" + ProfileName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(nint context);

    [STAThread]
    public static int Main(string[] args)
    {
        // As on a screen at 100 %, whatever this one is at: for comparing with the Linux launcher's pictures.
        // WPF makes the process aware of the screen's scale as soon as any of it is touched, and only the first
        // such call counts: so this comes before the method that uses WPF is even compiled.
        if (Environment.GetEnvironmentVariable("CL_SHOWCASE_96DPI") == "1" && !SetProcessDpiAwarenessContext(-1)) Console.Error.WriteLine("the screen's own scale is used, not 100 %");
        return Run(args);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        Environment.SetEnvironmentVariable("CL_PROFILE", ProfileName);
        Environment.SetEnvironmentVariable("CL_CURSEFORGE_BASE", "http://127.0.0.1:9");   // never the real store
        _out = args.Length > 0 ? args[0] : Directory.GetCurrentDirectory();
        var scenario = args.Length > 1 ? args[1] : "sharing";
        Directory.CreateDirectory(_out);
        _log = new StreamWriter(Path.Combine(_out, $"log-{scenario}.txt"), append: false) { AutoFlush = true };

        try
        {
            Seed.Profile(ProfileDir, PacksRoot, Port);
            FakeServer.Start(Port, Log);

            // Not `new App()`: its constructor queues OnStartup and StartupUri for the first
            // dispatcher turn even without Run(), which opens a MainWindow on screen.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var resources = new ResourceDictionary();
            resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/CloudLauncher;component/Themes/Palette.xaml") });
            resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/CloudLauncher;component/Themes/Controls.xaml") });
            resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Parse("""
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                    xmlns:anim="clr-namespace:CloudLauncher.Animations;assembly=CloudLauncher">
                    <Style TargetType="Window">
                        <Setter Property="Background" Value="{DynamicResource Surface1Brush}"/>
                        <Setter Property="Foreground" Value="{DynamicResource TextPrimaryBrush}"/>
                        <Setter Property="FontFamily" Value="{DynamicResource UiFont}"/>
                        <Setter Property="FontSize" Value="13"/>
                        <Setter Property="TextOptions.TextFormattingMode" Value="Ideal"/>
                        <Setter Property="TextOptions.TextRenderingMode" Value="ClearType"/>
                    </Style>
                    <Style TargetType="Page">
                        <Setter Property="Background" Value="{DynamicResource PageBackgroundBrush}"/>
                        <Setter Property="Foreground" Value="{DynamicResource TextPrimaryBrush}"/>
                        <Setter Property="FontFamily" Value="{DynamicResource UiFont}"/>
                    </Style>
                    <Style TargetType="UserControl">
                        <Setter Property="Foreground" Value="{DynamicResource TextPrimaryBrush}"/>
                        <Setter Property="FontFamily" Value="{DynamicResource UiFont}"/>
                        <Setter Property="FontSize" Value="13"/>
                    </Style>
                </ResourceDictionary>
                """));
            app.Resources = resources;
            Pump(50);
            if (Application.Current.Windows.Count != 0) throw new InvalidOperationException("a window exists before the harness made one");
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
            {
                if (s is Window w && w.Left > -10000) { Log("PARKING stray window " + w.GetType().Name); w.Left = -24000; w.Top = -24000; }
                if (Environment.GetEnvironmentVariable("CL_SHOWCASE_96DPI") == "1" && s is Window any && VisualTreeHelper.GetDpi(any).DpiScaleX is not 1 and var scale)
                    Log($"{any.GetType().Name} is drawn for a screen at {scale:0%}, not 100 %");
                // The Linux harness draws no window frames: without one here, the two sides' pictures are the same size.
                if (Environment.GetEnvironmentVariable("CL_SHOWCASE_96DPI") == "1" && s is Window { AllowsTransparency: false } framed and not MainWindow)
                { framed.WindowStyle = WindowStyle.None; framed.ResizeMode = ResizeMode.NoResize; }
            }));
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) => LastMenu = (ContextMenu)s));
            app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED(dispatcher) " + e.Exception); e.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("UNHANDLED(domain) " + e.ExceptionObject);
            ThemeService.ApplyLook(App.State.Settings);
            Log($"app ready; look={App.State.Settings.Look.Style}/{App.State.Settings.Look.Skin} accent={App.State.Settings.Look.Accent}");

            Scenarios.Run(scenario);
            Log("done");
            return 0;
        }
        catch (Exception ex)
        {
            Log("FAILED " + ex);
            return 1;
        }
    }

    private static readonly object LogGate = new();
    public static void Log(string s) { lock (LogGate) _log?.WriteLine($"{Clock.Elapsed.TotalMilliseconds,9:0.0} {s}"); }
    public static string Out => _out;

    // ── pumping and rendering ────────────────────────────────────────────────

    public static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    /// <summary>Renders an element to a PNG at <paramref name="scale"/> times its size.</summary>
    public static void Shoot(FrameworkElement element, string name, double scale = 2)
    {
        ShootOnce(element, name, scale);
        ScenarioProbe.InEachState(element, state => ShootOnce(element, $"{name}.{state}", scale));
    }

    /// <summary>Puts a control into a state that only a mouse or a keyboard brings about, or out of it.</summary>
    public static void Put(FrameworkElement on, string state, bool now)
    {
        void Set(Type owner, string key) => on.SetValue((DependencyPropertyKey)owner.GetField(key + "PropertyKey",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(null)!, now);
        if (state is "hover" or "pressed")
        {
            // As WPF does it: the flag behind the property, the property, then the event.
            typeof(UIElement).GetMethod("WriteFlag", Hidden)!.Invoke(on, [Enum.Parse(typeof(UIElement).Assembly.GetType("System.Windows.CoreFlags")!, "IsMouseOverCache"), now]);
            Set(typeof(UIElement), "IsMouseOver");
            on.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = now ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
        }
        if (state == "pressed" && on is ButtonBase) Set(typeof(ButtonBase), "IsPressed");
        if (state == "pressed" && on is MenuItem) Set(typeof(MenuItem), "IsPressed");
        if (state != "focus" || on is not Control { Focusable: true }) return;
        foreach (var key in new[] { "IsFocused", "IsKeyboardFocused", "IsKeyboardFocusWithin" }) Set(typeof(UIElement), key);
    }

    private static void ShootOnce(FrameworkElement element, string name, double scale)
    {
        var web = CoverWebViews(element);
        ScenarioProbe.Write(element);
        ScenarioProbe.WriteTree(element, Path.Combine(_out, name + ".tree"));
        var w = (int)Math.Ceiling(element.ActualWidth * scale);
        var h = (int)Math.Ceiling(element.ActualHeight * scale);
        // Render draws an element where it stands in its parent, margin included, so the picture is taken larger and cut.
        var at = VisualTreeHelper.GetOffset(element);
        int x = Math.Max(0, (int)Math.Round(at.X * scale)), y = Math.Max(0, (int)Math.Round(at.Y * scale));
        if (element is Window) x = y = 0;
        var rtb = new RenderTargetBitmap(w + x, h + y, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(element);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(x + y > 0 ? new CroppedBitmap(rtb, new Int32Rect(x, y, w, h)) : rtb));
        var path = Path.Combine(_out, name + ".png");
        using (var fs = File.Create(path)) enc.Save(fs);
        Log($"shot {path} {w}x{h}");
        foreach (var view in web) Cover(view, false);
    }

    private const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
    private static void Cover(RichDescriptionView view, bool on) => typeof(RichDescriptionView).GetMethod("OnOverlayChanged", Hidden)!.Invoke(view, [on]);

    /// <summary>A web view is a window of its own and stays out of a picture. The descriptions keep a picture of what they show for the
    /// launcher's own cards; it is taken anew here and shown while the shot is made.</summary>
    private static List<RichDescriptionView> CoverWebViews(FrameworkElement element)
    {
        var views = Find<RichDescriptionView>(element).Where(v => v is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 }).ToList();
        foreach (var view in views)
        {
            if (Find<Image>(view).FirstOrDefault() is { Visibility: Visibility.Visible }) continue;
            if (typeof(RichDescriptionView).GetMethod("CaptureSnapshotAsync", Hidden)!.Invoke(view, null) is not Task taking) continue;
            for (var i = 0; i < 40 && !taking.IsCompleted; i++) Pump(50);
            if (!taking.IsCompleted) Log("a description would not be photographed");
            Cover(view, true);
        }
        if (views.Count > 0) Pump(60);
        return views;
    }

    public static MainWindow MakeShell(double w, double h)
    {
        var shell = new MainWindow
        {
            Left = -24000, Top = -24000, Width = w, Height = h,
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
        };
        return shell;
    }

    public static void Click(FrameworkElement root, string name)
    {
        if (root.FindName(name) is ButtonBase b) b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));
        else Log("no button " + name);
    }

    /// <summary>The menu opened last.</summary>
    public static ContextMenu? LastMenu;

    /// <summary>A right click on an element: what the page does with it, then the menu the element or the nearest one above it carries.</summary>
    public static void RightClick(FrameworkElement on)
    {
        var handled = false;
        foreach (var what in new[] { Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent, Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent })
        {
            var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right) { RoutedEvent = what, Source = on };
            on.RaiseEvent(e);
            handled |= e.Handled;
        }
        if (LastMenu is { IsOpen: true }) return;
        for (DependencyObject? at = on; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is not FrameworkElement owner) continue;
            var opening = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs), Hidden, null, [on, true], null)!;
            opening.RoutedEvent = FrameworkElement.ContextMenuOpeningEvent;
            if (at == on) { on.RaiseEvent(opening); if (opening.Handled || LastMenu is { IsOpen: true }) return; }
            if (owner.ContextMenu is not { } menu) continue;
            if (!ContextMenuService.GetIsEnabled(owner) || !owner.IsEnabled && !ContextMenuService.GetShowOnDisabled(owner)) return;
            menu.PlacementTarget = owner;
            menu.IsOpen = true;
            return;
        }
    }

    /// <summary>A key as the scenarios hand it to a page's own handler, or raise it.</summary>
    public static System.Windows.Input.KeyEventArgs KeyArgs(Visual on, System.Windows.Input.Key key, bool preview = false) =>
        new(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(on)!, 0, key)
        { RoutedEvent = preview ? System.Windows.Input.Keyboard.PreviewKeyDownEvent : System.Windows.Input.Keyboard.KeyDownEvent };

    /// <summary>The left button coming up, for a page's own handler.</summary>
    public static System.Windows.Input.MouseButtonEventArgs LeftUp() =>
        new(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent };

    /// <summary>A JPEG whose EXIF orientation says how it must be turned to be seen upright.</summary>
    public static void SaveJpeg(byte[] bgra, int w, int h, ushort orientation, string path)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
        var meta = new BitmapMetadata("jpg");
        meta.SetQuery("/app1/ifd/{ushort=274}", orientation);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp, null, meta, null));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    public static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var d in Find<T>(c)) yield return d;
        }
    }
}
