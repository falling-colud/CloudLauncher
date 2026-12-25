// The system dialogs and the clipboard with WPF's blocking calls: a call runs the launcher's own loop until its answer is there.
using System.Windows;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Wpf;

namespace CloudLauncher.Wpf
{
    public static class Blocking
    {
        /// <summary>Waits for a UI task on the UI thread without stopping the launcher.</summary>
        public static T Wait<T>(Task<T> task)
        {
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
                Avalonia.Threading.Dispatcher.UIThread.PushFrame(frame);
            }
            return task.GetAwaiter().GetResult();
        }

        public static void Wait(Task task) => Wait(task.ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }, TaskContinuationOptions.ExecuteSynchronously));

        internal static Avalonia.Controls.Window? Front => Avalonia.Application.Current?.OpenWindows().LastOrDefault(w => w.IsVisible);
    }
}

namespace System.Windows
{
    public enum MessageBoxButton { OK, OKCancel, YesNoCancel = 3, YesNo }
    public enum MessageBoxImage { None, Error = 16, Question = 32, Warning = 48, Information = 64 }
    public enum MessageBoxResult { None, OK, Cancel, Yes = 6, No }

    public static class MessageBox
    {
        public static MessageBoxResult Show(string text, string caption = "", MessageBoxButton button = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None) =>
            Show(Blocking.Front, text, caption, button, icon);

        public static MessageBoxResult Show(Avalonia.Controls.Window? owner, string text, string caption = "", MessageBoxButton button = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None)
        {
            var result = button is MessageBoxButton.OK ? MessageBoxResult.OK : button is MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.Cancel;
            var window = new Window
            {
                Title = caption, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, MaxWidth = 520, MinWidth = 280, Owner = owner
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 20, 0, 0) };
            foreach (var (label, value) in button switch
            {
                MessageBoxButton.OK => new[] { ("OK", MessageBoxResult.OK) },
                MessageBoxButton.OKCancel => [("OK", MessageBoxResult.OK), ("Cancel", MessageBoxResult.Cancel)],
                MessageBoxButton.YesNo => [("Yes", MessageBoxResult.Yes), ("No", MessageBoxResult.No)],
                _ => [("Yes", MessageBoxResult.Yes), ("No", MessageBoxResult.No), ("Cancel", MessageBoxResult.Cancel)]
            })
            {
                var b = new Button { Content = label, MinWidth = 76, IsDefault = row.Children.Count == 0, IsCancel = value is MessageBoxResult.Cancel or MessageBoxResult.No };
                if (CloudLauncher.Wpf.Resources.Find(window, row.Children.Count == 0 ? "AccentButton" : "SubtleButton") is Avalonia.Styling.ControlTheme theme) b.Theme = theme;
                b.Click += (_, _) => { result = value; window.Close(); };
                row.Children.Add(b);
            }
            window.Content = new StackPanel { Margin = new Thickness(24), Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, row } };
            window.ShowDialog();
            return result;
        }
    }

    public static class Clipboard
    {
        private static IClipboard? Now => Blocking.Front?.Clipboard;

        public static void SetText(string text) { if (Now is { } c) _ = c.SetTextAsync(text); }
        public static string GetText() => Now is { } c ? Blocking.Wait(c.TryGetTextAsync()) ?? "" : "";
        public static bool ContainsText() => GetText().Length > 0;
        public static void Clear() { if (Now is { } c) _ = c.ClearAsync(); }

        /// <summary>Puts a picture on the clipboard, as the PNG every Linux program asks for.</summary>
        public static void SetImage(Media.Imaging.BitmapSource image) { if (Now is { } c && image.Bitmap is { } b) _ = c.SetBitmapAsync(b); }
    }

    public static class SystemParameters
    {
        public static double MinimumHorizontalDragDistance => 4;
        public static double MinimumVerticalDragDistance => 4;
        public static double VerticalScrollBarWidth => 17;
        public static Rect WorkArea => Blocking.Front?.Screens is { } s && (s.ScreenFromWindow(Blocking.Front!) ?? s.Primary) is { } screen
            ? new Rect(screen.WorkingArea.X / screen.Scaling, screen.WorkingArea.Y / screen.Scaling, screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling)
            : new Rect(0, 0, 1920, 1040);
        public static double PrimaryScreenWidth => WorkArea.Width;
        public static double PrimaryScreenHeight => WorkArea.Height;
    }

    public static class SystemColors
    {
        public static object HighlightBrushKey => "SystemHighlightBrush";
        public static object HighlightTextBrushKey => "SystemHighlightTextBrush";
    }
}

namespace Microsoft.Win32
{
    /// <summary>"Zip archives (*.zip)|*.zip|All files|*.*" as Avalonia's file types.</summary>
    internal static class Filters
    {
        public static IReadOnlyList<FilePickerFileType>? Parse(string? filter)
        {
            if (string.IsNullOrEmpty(filter)) return null;
            var parts = filter.Split('|');
            var types = new List<FilePickerFileType>();
            for (var i = 0; i + 1 < parts.Length; i += 2)
                types.Add(new FilePickerFileType(parts[i]) { Patterns = parts[i + 1].Split(';').Select(p => p.Trim() is "*.*" ? "*" : p.Trim()).ToList() });
            return types;
        }

        public static async Task<IStorageFolder?> Folder(IStorageProvider provider, string? path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return null;
            return await provider.TryGetFolderFromPathAsync(new Uri(path));
        }
    }

    public abstract class CommonDialog
    {
        public string Title { get; set; } = "";
        public string InitialDirectory { get; set; } = "";
        public object? Tag { get; set; }
        public bool? ShowDialog() => ShowDialog(null);
        public bool? ShowDialog(Avalonia.Controls.Window? owner) =>
            (owner ?? Blocking.Front) is { StorageProvider: { } provider } ? Blocking.Wait(Run(provider)) : false;
        protected abstract Task<bool> Run(IStorageProvider provider);
    }

    public abstract class FileDialog : CommonDialog
    {
        public string FileName { get; set; } = "";
        public string[] FileNames { get; set; } = [];
        public string SafeFileName => Path.GetFileName(FileName);
        public string Filter { get; set; } = "";
        public int FilterIndex { get; set; } = 1;
        public string DefaultExt { get; set; } = "";
        public bool AddExtension { get; set; } = true;
        public bool CheckFileExists { get; set; }
        public bool CheckPathExists { get; set; }
        public bool RestoreDirectory { get; set; }
    }

    public sealed class OpenFileDialog : FileDialog
    {
        public bool Multiselect { get; set; }
        protected override async Task<bool> Run(IStorageProvider provider)
        {
            var picked = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Title is "" ? "Open" : Title, AllowMultiple = Multiselect, FileTypeFilter = Filters.Parse(Filter),
                SuggestedStartLocation = await Filters.Folder(provider, InitialDirectory)
            });
            FileNames = picked.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
            if (FileNames.Length == 0) return false;
            FileName = FileNames[0];
            return true;
        }
    }

    public sealed class SaveFileDialog : FileDialog
    {
        public bool OverwritePrompt { get; set; } = true;
        protected override async Task<bool> Run(IStorageProvider provider)
        {
            var ext = DefaultExt.TrimStart('.');
            var picked = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Title is "" ? "Save as" : Title, SuggestedFileName = Path.GetFileName(FileName), FileTypeChoices = Filters.Parse(Filter),
                DefaultExtension = ext, ShowOverwritePrompt = OverwritePrompt,
                SuggestedStartLocation = await Filters.Folder(provider, InitialDirectory is "" ? Path.GetDirectoryName(FileName) : InitialDirectory)
            });
            if (picked?.TryGetLocalPath() is not { } path) return false;
            if (AddExtension && ext.Length > 0 && Path.GetExtension(path).Length == 0) path += "." + ext;
            FileName = path;
            FileNames = [path];
            return true;
        }
    }

    public sealed class OpenFolderDialog : CommonDialog
    {
        public string FolderName { get; set; } = "";
        public string[] FolderNames { get; set; } = [];
        public bool Multiselect { get; set; }
        protected override async Task<bool> Run(IStorageProvider provider)
        {
            var picked = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Title is "" ? "Choose a folder" : Title, AllowMultiple = Multiselect, SuggestedStartLocation = await Filters.Folder(provider, InitialDirectory)
            });
            FolderNames = picked.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
            if (FolderNames.Length == 0) return false;
            FolderName = FolderNames[0];
            return true;
        }
    }
}

namespace System.Windows
{
    [Flags]
    public enum DragDropEffects { None = 0, Copy = 1, Move = 2, Link = 4, All = -2147483645, Scroll = int.MinValue }

    public static class DataFormats
    {
        public const string FileDrop = "FileDrop", Text = "Text", UnicodeText = "UnicodeText", StringFormat = "UnicodeText";
    }

    public interface IDataObject
    {
        object? GetData(string format);
        bool GetDataPresent(string format);
    }

    /// <summary>What a drag carries: objects by format name, and files for the desktop.</summary>
    public sealed class DataObject : IDataObject
    {
        internal readonly Dictionary<string, object> Values = [];
        public DataObject() { }
        public DataObject(string format, object data) => Values[format] = data;
        public void SetData(string format, object data) => Values[format] = data;
        public object? GetData(string format) => Values.GetValueOrDefault(format);
        public bool GetDataPresent(string format) => Values.ContainsKey(format);
    }

    public sealed class GiveFeedbackEventArgs(DragDropEffects effects) : EventArgs
    {
        public DragDropEffects Effects { get; } = effects;
        public bool UseDefaultCursors { get; set; }
        public bool Handled { get; set; }
    }

    public delegate void GiveFeedbackEventHandler(object sender, GiveFeedbackEventArgs e);

    public class DragEventArgs : Avalonia.Interactivity.RoutedEventArgs
    {
        private readonly Avalonia.Input.DragEventArgs _inner;
        internal DragEventArgs(Avalonia.Input.DragEventArgs inner)
        {
            _inner = inner;
            Effects = (DragDropEffects)(int)inner.DragEffects;
            AllowedEffects = Effects;
            KeyStates = inner.KeyModifiers;
            // The launcher's own drag hands over its objects; anything else is files or text from another program.
            Data = DragDrop.Current ?? (IDataObject)new Outside(inner);
        }

        public IDataObject Data { get; }
        public DragDropEffects Effects { get; set; }
        public DragDropEffects AllowedEffects { get; }
        public Avalonia.Input.KeyModifiers KeyStates { get; }
        public Point GetPosition(Avalonia.Visual relativeTo) => _inner.GetPosition(relativeTo);

        private sealed class Outside(Avalonia.Input.DragEventArgs e) : IDataObject
        {
            public object? GetData(string format) => format switch
            {
                DataFormats.FileDrop => e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray() is { Length: > 0 } files ? files : null,
                DataFormats.UnicodeText or DataFormats.Text => e.DataTransfer.TryGetText(),
                _ => null
            };
            public bool GetDataPresent(string format) => format == DataFormats.FileDrop ? e.DataTransfer.Contains(DataFormat.File)
                : format is DataFormats.UnicodeText or DataFormats.Text && e.DataTransfer.Contains(DataFormat.Text);
        }
    }

    /// <summary>GiveFeedback on a control: += and -= on it.</summary>
    public readonly struct FeedbackSlot(Control source)
    {
        private readonly Control _source = source;
        public static FeedbackSlot operator +(FeedbackSlot slot, GiveFeedbackEventHandler handler) { DragDrop.Feedback.GetOrCreateValue(slot._source).Add(handler); return slot; }
        public static FeedbackSlot operator -(FeedbackSlot slot, GiveFeedbackEventHandler handler) { DragDrop.Feedback.GetOrCreateValue(slot._source).Remove(handler); return slot; }
    }

    public static class DragDrop
    {
        internal static DataObject? Current { get; private set; }

        /// <summary>Told while a drag runs, by the element it started from (WPF's GiveFeedback).</summary>
        internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, List<GiveFeedbackEventHandler>> Feedback = new();

        public static DragDropEffects DoDragDrop(Control source, object data, DragDropEffects allowed)
        {
            if (Mouse.LastPress is not { } press) return DragDropEffects.None;
            Current = data as DataObject ?? new DataObject(DataFormats.Text, data);
            try
            {
                var carried = new DataTransfer();
                if (Current.GetData(DataFormats.FileDrop) is string[] files && TopLevel.GetTopLevel(source)?.StorageProvider is { } provider)
                    foreach (var file in files)
                        if (Blocking.Wait(Item(provider, file)) is { } item) carried.Add(DataTransferItem.CreateFile(item));
                // Something has to travel for the target to be asked at all.
                if (carried.Items.Count == 0) carried.Add(DataTransferItem.CreateText("cloudlauncher"));
                using var follow = Follow(source);
                return (DragDropEffects)(int)Blocking.Wait(Avalonia.Input.DragDrop.DoDragDropAsync(press, carried, (Avalonia.Input.DragDropEffects)((int)allowed & 7)));
            }
            finally { Current = null; }
        }

        private static async Task<IStorageItem?> Item(IStorageProvider provider, string path) =>
            Directory.Exists(path) ? await provider.TryGetFolderFromPathAsync(new Uri(path)) : await provider.TryGetFileFromPathAsync(new Uri(path));

        private static IDisposable Follow(Control source)
        {
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), Avalonia.Threading.DispatcherPriority.Input, (_, _) =>
            {
                if (!Feedback.TryGetValue(source, out var told)) return;
                foreach (var handler in told.ToList()) handler(source, new GiveFeedbackEventArgs(DragDropEffects.Move));
            });
            timer.Start();
            return new Stop(timer);
        }
        private sealed class Stop(DispatcherTimer timer) : IDisposable { public void Dispose() => timer.Stop(); }
    }
}

namespace System.Windows.Documents
{
    /// <summary>Something drawn over an element, on top of the page.</summary>
    public abstract class Adorner : Control
    {
        protected Adorner(Control adornedElement) { AdornedElement = adornedElement; IsHitTestVisible = false; }
        public Control AdornedElement { get; }
    }

    public sealed class AdornerLayer
    {
        private readonly Avalonia.Controls.Primitives.AdornerLayer _layer;
        private AdornerLayer(Avalonia.Controls.Primitives.AdornerLayer layer) => _layer = layer;
        public static AdornerLayer? GetAdornerLayer(Avalonia.Visual v) => Avalonia.Controls.Primitives.AdornerLayer.GetAdornerLayer(v) is { } l ? new AdornerLayer(l) : null;

        public void Add(Adorner adorner)
        {
            Avalonia.Controls.Primitives.AdornerLayer.SetAdornedElement(adorner, adorner.AdornedElement);
            Avalonia.Controls.Primitives.AdornerLayer.SetIsClipEnabled(adorner, false);
            _layer.Children.Add(adorner);
        }

        public void Remove(Adorner adorner) => _layer.Children.Remove(adorner);
        public void Update() => _layer.InvalidateArrange();
    }
}
