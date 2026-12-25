// Ported from CloudLauncher/Controls/StableTabPanel.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using Orientation = Avalonia.Layout.Orientation;
using WrapPanel = System.Windows.Controls.WrapPanel;
using System.Windows;
using System.Windows.Controls;

namespace CloudLauncher.Controls;

/// <summary>
/// Tab header panel that wraps like <see cref="TabPanel"/> but keeps tab order stable
/// when the selected tab changes (WPF's TabPanel moves the selected tab to the front).
/// </summary>
public class StableTabPanel : WrapPanel
{
    public StableTabPanel()
    {
        this.Orientation = Orientation.Horizontal;
    }
}
