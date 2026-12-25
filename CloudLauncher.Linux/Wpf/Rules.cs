// What every element does differently in WPF than in Avalonia, put in place once, before the first control is made.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace CloudLauncher.Wpf;

internal static class WpfRules
{
    public static void Install(Application app)
    {
        Exact.Install();
        app.DataTemplates.Add(new Exact.Words());
        System.Windows.Controls.VirtualizingStackPanel.Install(app.Styles);

        // Avalonia cuts every templated control off at its edges. In WPF a shadow may stick out, and what does not
        // fit its place is cut there (Exact.Overflow).
        Visual.ClipToBoundsProperty.OverrideDefaultValue<ContentControl>(false);
        Visual.ClipToBoundsProperty.OverrideDefaultValue<ItemsControl>(false);
        Visual.ClipToBoundsProperty.OverrideDefaultValue<RangeBase>(false);
        Visual.ClipToBoundsProperty.OverrideDefaultValue<TextBox>(false);
        Visual.ClipToBoundsProperty.OverrideDefaultValue<Thumb>(false);

        // An element someone made and gave to a control inherits from that control (its logical parent), not from where a template
        // happens to show it: the icon font on an icon button's presenter is for the text the presenter makes itself, and what is
        // in a tab is as bold as the tab.
        ContentPresenter.ChildProperty.Changed.AddClassHandler<ContentPresenter>((presenter, e) =>
        {
            if (e.NewValue is Control { Parent: Control owner } child && owner != presenter) ((ISetInheritanceParent)child).SetParent(owner);
        });

        // An empty box holds "" in WPF, and that is what the hints over the launcher's boxes ask for.
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<TextBox>((box, _) =>
        {
            if (box.Text is null && BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty) is null) box.SetCurrentValue(TextBox.TextProperty, "");
        });

        // WPF paints the selection over the letters, so they take on some of its colour; Avalonia paints it behind them.
        TextPresenter.SelectionBrushProperty.Changed.AddClassHandler<TextPresenter>((text, _) => Tint(text));
        Avalonia.Controls.Documents.TextElement.ForegroundProperty.Changed.AddClassHandler<TextPresenter>((text, _) => Tint(text));

        // Whether a screen's red, green and blue stand side by side is not known here, and pixel letters show it at once.
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<TopLevel>((top, _) =>
        {
            RenderOptions.SetTextRenderingMode(top, TextRenderingMode.Antialias);
            Exact.Watch(top);
        });
    }

    private static void Tint(TextPresenter text)
    {
        if (text.SelectionBrush is not ISolidColorBrush over || text.Foreground is not ISolidColorBrush letters) return;
        double part = over.Opacity * over.Color.A / 255;
        byte Mix(byte under, byte above) => (byte)Math.Round(under + (above - under) * part);
        var (a, b) = (letters.Color, over.Color);
        text.SelectionForegroundBrush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(a.A, Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B)), letters.Opacity);
    }
}
