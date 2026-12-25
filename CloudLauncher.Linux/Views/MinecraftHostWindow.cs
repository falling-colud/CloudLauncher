using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>The window that holds the game with the instance beside it. Not on Linux yet: its setting is hidden (App.axaml.cs), so
/// nothing opens it, and the pages that ask whether they stand in one get a no.</summary>
public sealed class MinecraftHostWindow : System.Windows.Window
{
    internal const double DefaultRightPanelWidth = 640;
    public MinecraftHostWindow(MainWindow shell, PackDetail pack, System.Diagnostics.Process process) { }
    public void OpenModExplorerForPack(PackDetail pack, Services.ModSummary? showMod = null) { }
    public void OpenResourcePackExplorerForPack(PackDetail pack) { }
    public void OpenLocalResourcePackDetail(string key, string title) { }
    public void OpenModDetail(Guid modId, string title) { }
    public void OpenResourcePackDetail(Guid packId, string title) { }
    public void RunMinecraftCommand(string command) { }
}
