// Ported from CloudLauncher/ISidePanelBackHandler.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
namespace CloudLauncher;

/// <summary>
/// Implemented by a side-panel <see cref="System.Windows.Controls.Page"/> that wants first go at the
/// Back button, e.g. to step back through its own state before the panel pops. Return true if Back
/// was handled, false to let the panel close as usual.
/// </summary>
public interface ISidePanelBackHandler
{
    bool TryHandleBack();
}
