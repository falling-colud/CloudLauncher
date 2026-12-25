using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Wpf;

namespace Showcase;

/// <summary>
/// The Linux side of tools/smoke/showcase: runs the same scenarios (ported by tools/linux-port, see shots.ps1) on the Linux
/// launcher's pages and shoots them under the same names, with Avalonia's headless platform: no window anywhere.
/// Usage: <c>ClLinuxShots &lt;out dir&gt; &lt;scenario&gt;</c>.
/// </summary>
public static class Program
{
    public static readonly string ProfileName =
        Environment.GetEnvironmentVariable("CL_SHOWCASE_PROFILE") is { Length: > 0 } p ? p : "showcase-linux";
    public static readonly int Port =
        int.TryParse(Environment.GetEnvironmentVariable("CL_SHOWCASE_PORT"), out var port) && port > 0 ? port : 5089;
    /// <summary>CL_SHOTS_REAL=1: real windows instead of the headless platform's, so that menus and lists open in windows of their
    /// own as they do for a person. Only for a desktop nobody looks at.</summary>
    public static readonly bool Real = Environment.GetEnvironmentVariable("CL_SHOTS_REAL") == "1";
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly object LogGate = new();
    private static StreamWriter? _log;

    public static string ProfileDir => Path.Combine(AppSettings.AppDataBasePath, "CloudLauncher", ProfileName);
    public static string PacksRoot => Path.Combine(AppContext.BaseDirectory, "showcase-packs-" + ProfileName);
    public static string Out { get; private set; } = "";

    [STAThread]
    public static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable("CL_PROFILE", ProfileName);
        Environment.SetEnvironmentVariable("CL_CURSEFORGE_BASE", "http://127.0.0.1:9");   // never the real store
        // With the font Windows uses, what still differs between the two sides' pictures is a real difference.
        if (Environment.GetEnvironmentVariable("CL_SHOTS_FONT") is { Length: > 0 } font) AppContext.SetData("CloudLauncher.TextFont", font);
        if (Environment.GetEnvironmentVariable("CL_SHOTS_DISPLAY") is { Length: > 0 } heading) AppContext.SetData("CloudLauncher.DisplayFont", heading);
        if (Environment.GetEnvironmentVariable("CL_SHOTS_SYSTEM") is { Length: > 0 } plain)
        {
            AppContext.SetData("CloudLauncher.SystemFont", plain);
            AppContext.SetData("CloudLauncher.MonoFont", "Cascadia Mono");
            AppContext.SetData("CloudLauncher.ConsoleFont", "Consolas");
        }
        Out = args.Length > 0 ? Path.GetFullPath(args[0]) : Directory.GetCurrentDirectory();
        var scenario = args.Length > 1 ? args[1] : "sharing";
        Directory.CreateDirectory(Out);
        _log = new StreamWriter(Path.Combine(Out, $"log-{scenario}.txt"), append: false) { AutoFlush = true };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("UNHANDLED(domain) " + e.ExceptionObject);
        try
        {
            Seed.Profile(ProfileDir, PacksRoot, Port);
            FakeServer.Start(Port, Log);
            UiThread.Post = action => Dispatcher.UIThread.Post(action);
            UiThread.HasAccess = () => Dispatcher.UIThread.CheckAccess();
            MinecraftAccountService.OAuthProviderOverride = DeviceCodeSignIn.CreateProvider();
            Avalonia.Logging.Logger.Sink = new Complaints();

            var builder = AppBuilder.Configure<App>();
            (Real ? builder.UsePlatformDetect().With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
                    : builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }))
                .WithLauncherFonts()
                .SetupWithoutStarting();
            Dispatcher.UIThread.UnhandledException += (_, e) => { Log("UNHANDLED(dispatcher) " + e.Exception); e.Handled = true; };

            // The seeded session is in the Windows launcher's own secret store, which this build does not read.
            if (!App.State.Api.IsSignedIn && !Seed.SignedOut)
                App.State.Api.SetTokens(new CloudLauncher.Shared.TokenResponse("showcase-access", "showcase-refresh",
                    DateTimeOffset.UtcNow.AddYears(50), "mara", FakeWorld.Mara));
            MenuBase.OpenedEvent.AddClassHandler<System.Windows.Controls.ContextMenu>((menu, _) => LastMenu = menu);
            ThemeService.ApplyLook(App.State.Settings);
            CloudLauncher.Views.DeviceCodeCard.Install();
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
        finally { try { Directory.Delete(ProfileDir, recursive: true); } catch { } }
    }

    public static void Log(string s) { lock (LogGate) _log?.WriteLine($"{Clock.Elapsed.TotalMilliseconds,9:0.0} {s}"); }

    /// <summary>What Avalonia itself complains about: a binding that finds nothing, a template without its part.</summary>
    private sealed class Complaints : Avalonia.Logging.ILogSink
    {
        private readonly Dictionary<string, int> _seen = [];

        public bool IsEnabled(Avalonia.Logging.LogEventLevel level, string area) => level >= Avalonia.Logging.LogEventLevel.Warning;
        public void Log(Avalonia.Logging.LogEventLevel level, string area, object? source, string messageTemplate) => Note(level, area, source, messageTemplate, []);
        public void Log(Avalonia.Logging.LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues) => Note(level, area, source, messageTemplate, propertyValues);

        private void Note(Avalonia.Logging.LogEventLevel level, string area, object? source, string template, object?[] values)
        {
            var i = 0;
            var text = System.Text.RegularExpressions.Regex.Replace(template, @"\{[^}]*\}", _ => i < values.Length ? values[i++]?.ToString() ?? "null" : "?");
            var line = $"avalonia {level} [{area}] {source?.GetType().Name} {(source as StyledElement)?.Name}: {text}";
            lock (_seen)
            {
                _seen[line] = _seen.GetValueOrDefault(line) + 1;
                if (_seen[line] > 1) return;
            }
            Program.Log(line);
        }
    }

    /// <summary>Runs the dispatcher's own loop for <paramref name="ms"/>: loads finish, bindings settle, timers tick, frames are drawn.</summary>
    /// <remarks>RunJobs alone never fires timers; the main loop does. The headless renderer only draws when its render timer is
    /// pushed, hence the 16 ms ticker.</remarks>
    public static void Pump(int ms)
    {
        using var stop = new CancellationTokenSource(ms);
        if (Real) { Dispatcher.UIThread.MainLoop(stop.Token); return; }
        var ticker = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render,
            (_, _) => AvaloniaHeadlessPlatform.ForceRenderTimerTick());
        ticker.Start();
        try { Dispatcher.UIThread.MainLoop(stop.Token); }
        finally { ticker.Stop(); }
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Saves an element as PNG at <paramref name="scale"/> times its size.</summary>
    /// <remarks>What is on the window comes from the frame the renderer drew, as a person would see it; the rest (past the fold,
    /// or larger) is drawn once more on its own.</remarks>
    public static void Shoot(Control element, string name, double scale = 2)
    {
        ShootOnce(element, name, scale);
        ScenarioProbe.InEachState(element, state => ShootOnce(element, $"{name}.{state}", scale));
    }

    private static readonly Pointer TestMouse = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);

    /// <summary>Puts a control into a state that only a mouse or a keyboard brings about, or out of it.</summary>
    public static void Put(Control on, string state, bool now)
    {
        void Set(Type owner, string property) => owner.GetProperty(property)!.SetValue(on, now);
        if (state is "hover" or "pressed")
            on.RaiseEvent(new PointerEventArgs(now ? InputElement.PointerEnteredEvent : InputElement.PointerExitedEvent, on, TestMouse, on, default, 0, new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None));
        if (state == "pressed" && on is Button) Set(typeof(Button), "IsPressed");
        if (state != "focus" || !on.Focusable) return;
        Set(typeof(InputElement), "IsFocused");
        Set(typeof(InputElement), "IsKeyboardFocusWithin");
        foreach (var name in new[] { ":focus", ":focus-within" }) ((IPseudoClasses)on.Classes).Set(name, now);
    }

    private static void ShootOnce(Control element, string name, double scale)
    {
        ScenarioProbe.Write(element);
        var path = Path.Combine(Out, name + ".png");
        ScenarioProbe.WriteTree(element, Path.ChangeExtension(path, ".tree"));
        int w = (int)Math.Ceiling(element.Bounds.Width * scale), h = (int)Math.Ceiling(element.Bounds.Height * scale);
        if (w <= 0 || h <= 0) { Log($"nothing to shoot for {name}"); return; }
        if (!Real && scale == 1 && TopLevel.GetTopLevel(element) is Window top && Avalonia.VisualExtensions.TranslatePoint(element, default, top) is { } at
            && at.X >= 0 && at.Y >= 0 && at.X + w <= top.ClientSize.Width + 0.5 && at.Y + h <= top.ClientSize.Height + 0.5)
        {
            using var frame = top.CaptureRenderedFrame();
            if (frame is not null)
            {
                using var cut = new RenderTargetBitmap(new PixelSize(w, h));
                using (var g = cut.CreateDrawingContext())
                    g.DrawImage(frame, new Rect(at.X, at.Y, w, h), new Rect(0, 0, w, h));
                cut.Save(path);
                Log($"shot {path} {w}x{h}");
                return;
            }
        }
        using var own = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scale, 96 * scale));
        own.Render(element);
        own.Save(path);
        Log($"shot {path} {w}x{h} (drawn on its own)");
    }

    public static MainWindow MakeShell(double w, double h) => new() { Width = w, Height = h };

    public static void Click(Control root, string name)
    {
        if (root.FindName(name) is Button b) b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, b));
        else Log("no button " + name);
    }

    /// <summary>The menu opened last.</summary>
    public static System.Windows.Controls.ContextMenu? LastMenu;

    /// <summary>A right click on an element, as a mouse makes it: in its middle, or near the start of one too long to be seen whole.</summary>
    public static void RightClick(Control on)
    {
        var spot = new Point(Math.Min(on.Bounds.Width / 2, 150), Math.Min(on.Bounds.Height / 2, 150));
        Avalonia.Controls.ControlExtensions.BringIntoView(on, new Rect(spot, new Size(1, 1)));
        Pump(350);
        if (TopLevel.GetTopLevel(on) is not { } top || Avalonia.VisualExtensions.TranslatePoint(on, spot, top) is not { } at) return;
        var under = top.InputHitTest(at) as Visual;
        if (under is null || under != on && !on.IsVisualAncestorOf(under) && !under.IsVisualAncestorOf(on)) Log($"a right click on {on.GetType().Name} {on.Name} {(on as TextBlock)?.Text} at {at} does not reach it");
        if (Real && !OperatingSystem.IsWindows())
        {
            if (under is not InputElement hit) return;
            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
            hit.RaiseEvent(new PointerPressedEventArgs(hit, pointer, top, at, 0, new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed), KeyModifiers.None));
            hit.RaiseEvent(new PointerReleasedEventArgs(hit, pointer, top, at, 0, new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.RightButtonReleased), KeyModifiers.None, MouseButton.Right));
            Pump(50);
            return;
        }
        if (Real)
        {
            // Posted to the window itself: a hidden desktop gets no input of its own.
            var place = (nint)((int)(at.Y * top.RenderScaling) << 16 | (int)(at.X * top.RenderScaling) & 0xFFFF);
            foreach (var (message, buttons) in new[] { (0x200u, 0), (0x204u, 2), (0x205u, 0) }) PostMessageW(top.TryGetPlatformHandle()!.Handle, message, buttons, place);
            Pump(50);
            return;
        }
        top.MouseMove(at);
        top.MouseDown(at, MouseButton.Right);
        top.MouseUp(at, MouseButton.Right);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint w, nint l);

    public static KeyEventArgs KeyArgs(Visual on, Key key, bool preview = false) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = on };

    /// <summary>The left button coming up, for a page's own handler.</summary>
    public static System.Windows.Input.MouseButtonEventArgs LeftUp()
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        var top = Application.Current!.OpenWindows().Last();
        var up = new PointerReleasedEventArgs(top, pointer, top, default, 0, new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None, MouseButton.Left);
        return new System.Windows.Input.MouseButtonEventArgs(up, MouseButton.Left, 1, System.Windows.Input.MouseButtonState.Released);
    }

    /// <summary>A JPEG whose EXIF orientation says how it must be turned to be seen upright.</summary>
    public static void SaveJpeg(byte[] bgra, int w, int h, ushort orientation, string path)
    {
        using var bmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(bgra, 0, bmp.GetPixels(), bgra.Length);
        using var data = bmp.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 95);
        var jpeg = data.ToArray();
        // An EXIF block of one tag, right after the start marker.
        byte[] exif = [.. "Exif\0\0MM\0*\0\0\0\b"u8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, (byte)(orientation >> 8), (byte)orientation, 0, 0, 0, 0, 0, 0];
        var length = exif.Length + 2;
        File.WriteAllBytes(path, [.. jpeg[..2], 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. exif, .. jpeg[2..]]);
    }

    public static IEnumerable<T> Find<T>(AvaloniaObject root) => root is Visual v ? v.GetVisualDescendants().OfType<T>() : [];
}
