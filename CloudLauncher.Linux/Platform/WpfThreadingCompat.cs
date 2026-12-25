// The few WPF threading types the shared services use to get back onto the UI thread
// (Application.Current.Dispatcher, DispatcherTimer, DispatcherPriority), provided for the Linux launcher
// on top of Avalonia's dispatcher. They keep WPF's names and namespaces so the service files compile
// here unchanged; nothing else of WPF is imitated, and nothing outside the shared services should use
// them (the Linux views talk to Avalonia directly).

using AvDispatcher = Avalonia.Threading.Dispatcher;
using AvPriority = Avalonia.Threading.DispatcherPriority;
using AvTimer = Avalonia.Threading.DispatcherTimer;

namespace System.Windows
{
    /// <summary>Stands in for WPF's <c>Application</c>: <see cref="Current"/> is non-null once the Avalonia
    /// application runs, and its <see cref="Dispatcher"/> is the UI thread's.</summary>
    public sealed class Application
    {
        private static readonly Application Instance = new();

        public static Application? Current => Avalonia.Application.Current is null ? null : Instance;

        public Threading.Dispatcher Dispatcher => Threading.Dispatcher.UI;

        private static Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime? Desktop =>
            Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;

        /// <summary>The application's own resources: read through everything merged into them, as WPF's indexer does.</summary>
        public AppResources Resources { get; } = new();

        private Window? _main;
        public Window? MainWindow
        {
            get => Desktop?.MainWindow as Window ?? _main;
            set { _main = value; if (Desktop is { } d) d.MainWindow = value; }
        }

        public IReadOnlyList<Avalonia.Controls.Window> Windows => CloudLauncher.Wpf.WindowList.OpenWindows(Avalonia.Application.Current!);

        public object? TryFindResource(object key) => CloudLauncher.Wpf.Resources.Find(null, key);
        public object FindResource(object key) => TryFindResource(key) ?? throw new KeyNotFoundException($"'{key}' resource not found.");

        public void Shutdown(int exitCode = 0) => Desktop?.Shutdown(exitCode);

        /// <summary>The desktop is about to end the session.</summary>
        public event SessionEndingCancelEventHandler? SessionEnding
        {
            add { if (_ending is null && Desktop is { } d) d.ShutdownRequested += (_, e) => _ending?.Invoke(this, new SessionEndingCancelEventArgs()); _ending += value; }
            remove => _ending -= value;
        }
        private SessionEndingCancelEventHandler? _ending;
    }

    public sealed class AppResources
    {
        public object? this[object key]
        {
            get => CloudLauncher.Wpf.Resources.Find(null, key);
            set => Avalonia.Application.Current!.Resources[key] = value;
        }

        public bool Contains(object key) => this[key] is not null;
        public void Remove(object key) => Avalonia.Application.Current!.Resources.Remove(key);
    }
}

namespace System.Windows.Threading
{
    public enum DispatcherPriority
    {
        Invalid = -1,
        Inactive = 0,
        SystemIdle = 1,
        ApplicationIdle = 2,
        ContextIdle = 3,
        Background = 4,
        Input = 5,
        Loaded = 6,
        Render = 7,
        DataBind = 8,
        Normal = 9,
        Send = 10
    }

    /// <summary>The UI thread's dispatcher, the only one there is here.</summary>
    public sealed class Dispatcher
    {
        internal static readonly Dispatcher UI = new();

        private Dispatcher() { }

        public static Dispatcher CurrentDispatcher => UI;

        /// <summary>The UI dispatcher on the UI thread; null on any other thread (WPF answers null for a
        /// thread that never made a dispatcher, and the services read that as "no UI here").</summary>
        public static Dispatcher? FromThread(Thread thread) =>
            Avalonia.Application.Current is not null && AvDispatcher.UIThread.CheckAccess()
            && thread == Thread.CurrentThread ? UI : null;

        public bool HasShutdownStarted => Avalonia.Application.Current is null;

        public bool CheckAccess() => AvDispatcher.UIThread.CheckAccess();

        public void VerifyAccess() => AvDispatcher.UIThread.VerifyAccess();

        public DispatcherOperation BeginInvoke(Action action) => Queue(action, AvPriority.Normal);

        public DispatcherOperation BeginInvoke(DispatcherPriority priority, Delegate method) =>
            Queue(() => method.DynamicInvoke(), Map(priority));

        public DispatcherOperation BeginInvoke(Delegate method, params object?[] args) =>
            Queue(() => method.DynamicInvoke(args), AvPriority.Normal);

        public DispatcherOperation BeginInvoke(Action action, DispatcherPriority priority) => Queue(action, Map(priority));

        private static DispatcherOperation Queue(Action action, AvPriority priority)
        {
            var operation = new DispatcherOperation();
            AvDispatcher.UIThread.Post(AfterLayout(() => operation.Run(action), priority), priority);
            return operation;
        }

        public void Invoke(Action action)
        {
            if (CheckAccess()) action();
            else AvDispatcher.UIThread.Invoke(action);
        }

        public T Invoke<T>(Func<T> func) => CheckAccess() ? func() : AvDispatcher.UIThread.Invoke(func);

        public DispatcherOperation InvokeAsync(Action action, DispatcherPriority priority = DispatcherPriority.Normal) => Queue(action, Map(priority));

        public DispatcherOperation<T> InvokeAsync<T>(Func<T> func, DispatcherPriority priority = DispatcherPriority.Normal) =>
            new(AvDispatcher.UIThread.InvokeAsync(func, Map(priority)).GetTask());

        /// <summary>In WPF whatever waits for Loaded or Input finds the windows laid out. Here layout is part of drawing the next frame, and
        /// that gives way to such calls while frames follow each other closely.</summary>
        private static Action AfterLayout(Action action, AvPriority priority)
        {
            if (priority != AvPriority.Loaded && priority != AvPriority.Input) return action;
            return () => { LayOut(); action(); };
        }

        private static void LayOut()
        {
            foreach (var window in Application.Current?.Windows ?? [])
                if (Manager(window) is Avalonia.Layout.LayoutManager layout && Queued(layout)) layout.ExecuteLayoutPass();
        }

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "get_LayoutManager")]
        private static extern Avalonia.Layout.ILayoutManager Manager(Avalonia.Controls.TopLevel window);

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_queued")]
        private static extern ref bool Queued(Avalonia.Layout.LayoutManager layout);

        /// <summary>Lets everything more urgent than <paramref name="priority"/> run first.</summary>
        public static Yielded Yield(DispatcherPriority priority = DispatcherPriority.Background) => new(Map(priority));

        public readonly struct Yielded(AvPriority priority) : System.Runtime.CompilerServices.INotifyCompletion
        {
            public Yielded GetAwaiter() => this;
            public bool IsCompleted => false;
            public void GetResult() { }
            public void OnCompleted(Action continuation) => AvDispatcher.UIThread.Post(AfterLayout(continuation, priority), priority);
        }

        internal static AvPriority Map(DispatcherPriority priority) => priority switch
        {
            DispatcherPriority.Send => AvPriority.Send,
            DispatcherPriority.Normal => AvPriority.Normal,
            DispatcherPriority.DataBind or DispatcherPriority.Render => AvPriority.Render,
            DispatcherPriority.Loaded => AvPriority.Loaded,
            DispatcherPriority.Input => AvPriority.Input,
            DispatcherPriority.Background => AvPriority.Background,
            DispatcherPriority.ContextIdle => AvPriority.ContextIdle,
            DispatcherPriority.ApplicationIdle => AvPriority.ApplicationIdle,
            DispatcherPriority.SystemIdle => AvPriority.SystemIdle,
            _ => AvPriority.Normal
        };
    }

    /// <summary>A call queued on the UI thread: awaitable, and it can be taken back while it waits.</summary>
    public class DispatcherOperation
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _aborted;

        internal void Run(Action action)
        {
            if (_aborted) return;
            try { action(); }
            catch (Exception e) { _done.TrySetException(e); _ = _done.Task.Exception; throw; }
            _done.TrySetResult();
            Completed?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler? Completed;
        public Task Task => _done.Task;
        public System.Runtime.CompilerServices.TaskAwaiter GetAwaiter() => Task.GetAwaiter();
        public bool Abort() { if (_done.Task.IsCompleted) return false; _aborted = true; return _done.TrySetCanceled(); }
    }

    public sealed class DispatcherOperation<T>(Task<T> task)
    {
        public Task<T> Task { get; } = task;
        public System.Runtime.CompilerServices.TaskAwaiter<T> GetAwaiter() => Task.GetAwaiter();
    }

    /// <summary>WPF's <c>DispatcherTimer</c> shape over Avalonia's: ticks on the UI thread.</summary>
    public sealed class DispatcherTimer
    {
        private readonly AvTimer _timer;

        public DispatcherTimer() : this(DispatcherPriority.Background) { }

        public DispatcherTimer(DispatcherPriority priority) => _timer = Make(priority);

        public DispatcherTimer(DispatcherPriority priority, Dispatcher dispatcher) => _timer = Make(priority);

        private AvTimer Make(DispatcherPriority priority)
        {
            var timer = new AvTimer(Dispatcher.Map(priority));
            timer.Tick += (_, e) => Tick?.Invoke(this, e);
            return timer;
        }

        public Dispatcher Dispatcher => Dispatcher.UI;

        public TimeSpan Interval
        {
            get => _timer.Interval;
            set => _timer.Interval = value;
        }

        public bool IsEnabled
        {
            get => _timer.IsEnabled;
            set => _timer.IsEnabled = value;
        }

        public object? Tag { get; set; }

        public event EventHandler? Tick;

        public void Start() => _timer.Start();

        public void Stop() => _timer.Stop();
    }
}
