// Ported from CloudLauncher/Views/RichDescriptionOptions.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
namespace CloudLauncher.Views;

public sealed class RichDescriptionOptions
{
    public bool EnableCommandRun { get; init; }
    public Action<string>? OnCommandRun { get; init; }
}
