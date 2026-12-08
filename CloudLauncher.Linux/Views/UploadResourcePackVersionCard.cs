using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using CloudLauncher.Shared;
using static CloudLauncher.Views.HostedUi;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>Collects what a hosted resource pack version carries: the version string, release channel,
/// Minecraft versions and changelog. The Windows launcher's UploadResourcePackVersionDialog.</summary>
public sealed class UploadResourcePackVersionCard : UserControl
{
    private readonly TaskCompletionSource<CreateResourcePackVersionRequest?> _tcs = new();
    private readonly string _fileName;
    private readonly TextBox _version = Box(64);
    private readonly ComboBox _channel = ChannelBox();
    private readonly TextBox _changelog = Box(4096, multiline: true, minHeight: 86, maxHeight: 140);
    private readonly TextBox _mcVersions = Box(256);
    private readonly TextBlock _status = Text("", "caption", trim: true);
    private readonly Button _upload = new() { Content = "Upload", IsEnabled = false };

    private UploadResourcePackVersionCard(string filePath, string suggestedVersion, string? mcVersionsCsv)
    {
        _fileName = Path.GetFileName(filePath);
        long? size = null;
        try { size = new FileInfo(filePath).Length; } catch { /* the label is not worth an error */ }

        var title = Text("Upload version", "h2");
        var sub = Text(size is long bytes ? $"{_fileName} · {FormatSize(bytes)}" : _fileName, "muted", trim: true);
        sub.Margin = new Thickness(0, 2, 0, 14);

        _version.Text = suggestedVersion;
        _mcVersions.Text = mcVersionsCsv ?? "";
        ToolTip.SetTip(_version, "The version string collaborators will see, e.g. 1.2.0");

        var versionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,14,150"), Margin = new Thickness(0, 0, 0, 12) };
        var channelField = Field("Channel", _channel, margin: new Thickness(0));
        Grid.SetColumn(channelField, 2);
        versionRow.Children.Add(Field("Version", _version, margin: new Thickness(0)));
        versionRow.Children.Add(channelField);

        var form = new StackPanel
        {
            Children =
            {
                versionRow,
                Field("Changelog", _changelog, "What changed in this build - shown next to the version everywhere it is listed"),
                Field("Minecraft versions", _mcVersions, "Comma-separated, e.g. 1.21.1, 1.21", new Thickness(0))
            }
        };

        var cancel = new Button { Content = "Cancel" };
        cancel.Classes.Add("ghost");
        _upload.Classes.Add("primary");
        cancel.Click += (_, _) => _tcs.TrySetResult(null);
        _upload.Click += (_, _) => OnUpload();
        _version.TextChanged += (_, _) => _upload.IsEnabled = !string.IsNullOrWhiteSpace(_version.Text);
        _upload.IsEnabled = !string.IsNullOrWhiteSpace(_version.Text);

        _status.MaxWidth = 280;
        _status.HorizontalAlignment = HorizontalAlignment.Left;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, _upload }
        };
        var footer = new Grid { Margin = new Thickness(0, 14, 0, 0), Children = { _status, buttons } };

        Content = new Border
        {
            Width = 560,
            Classes = { "dialog" },
            Child = new StackPanel { Children = { title, sub, form, footer } }
        };
    }

    private void OnUpload()
    {
        var version = (_version.Text ?? "").Trim();
        if (version.Length == 0)
        {
            SetLine(_status, "A version string is required.", true);
            return;
        }
        var mc = (_mcVersions.Text ?? "").Trim();
        var changelog = (_changelog.Text ?? "").Trim();
        _tcs.TrySetResult(new CreateResourcePackVersionRequest(
            version,
            changelog.Length == 0 ? null : changelog,
            ChannelOf(_channel),
            _fileName,
            mc.Length == 0 ? null : mc));
    }

    /// <summary>The request to post, or null when the card was cancelled.</summary>
    public static async Task<CreateResourcePackVersionRequest?> ShowAsync(string filePath, string suggestedVersion, string? mcVersionsCsv)
    {
        var card = new UploadResourcePackVersionCard(filePath, suggestedVersion, mcVersionsCsv);
        return await MainWindow.Current.ShowCardAsync(card, card._tcs.Task, () => card._tcs.TrySetResult(null));
    }
}
