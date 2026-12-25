// Links inside text. Avalonia's inlines take no mouse, so the text block that shows them asks its layout what is under it.
using System.Runtime.CompilerServices;
using System.Windows.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;

namespace System.Windows.Documents
{
    public class Hyperlink : Span
    {
        public Hyperlink() => TextDecorations = Avalonia.Media.TextDecorations.Underline;
        public Hyperlink(Inline child) : this() => Inlines.Add(child);

        public event EventHandler<RoutedEventArgs>? Click;
        public object? ToolTip { get; set; }
        public Uri? NavigateUri { get; set; }

        internal void RaiseClick() => Click?.Invoke(this, new RoutedEventArgs { Source = this });

        protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
        {
            base.OnAttachedToLogicalTree(e);
            for (StyledElement? at = Parent; at is not null; at = at.Parent)
                if (at is TextBlock text) { CloudLauncher.Wpf.LinkMouse.Watch(text); return; }
        }
    }
}

namespace CloudLauncher.Wpf
{
    /// <summary>The mouse over the links of a text block: the hand, the link's own tooltip, the click.</summary>
    internal static class LinkMouse
    {
        private sealed class State { public Hyperlink? Over, Pressed; public Cursor? Before; public object? Tip; }
        private static readonly ConditionalWeakTable<TextBlock, State> Watched = new();

        public static void Watch(TextBlock text)
        {
            if (Watched.TryGetValue(text, out _)) return;
            var state = new State { Before = text.Cursor, Tip = ToolTip.GetTip(text) };
            Watched.Add(text, state);
            text.PointerMoved += (_, e) => Hover(text, state, At(text, e.GetPosition(text)));
            text.PointerExited += (_, _) => Hover(text, state, null);
            text.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
                state.Pressed = e.GetCurrentPoint(text).Properties.IsLeftButtonPressed ? At(text, e.GetPosition(text)) : null, RoutingStrategies.Bubble, true);
            text.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
            {
                var pressed = state.Pressed;
                state.Pressed = null;
                // Text marked with the mouse ends in a release too, and that is no click.
                if (pressed is null || At(text, e.GetPosition(text)) != pressed || text is SelectableTextBlock { SelectedText.Length: > 0 }) return;
                e.Handled = true;
                pressed.RaiseClick();
            }, RoutingStrategies.Bubble, true);
        }

        private static void Hover(TextBlock text, State state, Hyperlink? link)
        {
            if (link == state.Over) return;
            state.Over = link;
            text.Cursor = link is null ? state.Before : new Cursor(StandardCursorType.Hand);
            ToolTip.SetIsOpen(text, false);
            ToolTip.SetTip(text, link?.ToolTip ?? state.Tip);
        }

        /// <summary>The link at a point of the text block, or null.</summary>
        private static Hyperlink? At(TextBlock text, Point point)
        {
            if (text.Inlines is not { Count: > 0 } inlines) return null;
            var hit = text.TextLayout.HitTestPoint(point - new Point(text.Padding.Left, text.Padding.Top));
            if (!hit.IsInside) return null;
            var at = 0;
            for (StyledElement? found = Find(inlines, hit.CharacterHit.FirstCharacterIndex, ref at); found is not null and not TextBlock; found = found.Parent)
                if (found is Hyperlink link) return link;
            return null;
        }

        private static Inline? Find(InlineCollection inlines, int index, ref int at)
        {
            foreach (var inline in inlines)
            {
                if (inline is Span span)
                {
                    if (Find(span.Inlines, index, ref at) is { } inside) return inside;
                    continue;
                }
                // What each kind takes up in the text the layout was made from.
                at += inline switch { Run run => run.Text?.Length ?? 0, LineBreak => Environment.NewLine.Length, InlineUIContainer => 1, _ => 0 };
                if (index < at) return inline;
            }
            return null;
        }
    }
}
