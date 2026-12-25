// WPF lays a page out in fractions of a pixel and puts edges on whole pixels only while it draws. Avalonia rounds every size up
// as it lays out, and every text once more, so a page grows by a pixel with each line. Here nothing is rounded during layout, texts
// are as large as they are, and after each layout what is drawn moves to the nearest whole pixel, each edge by itself.
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace CloudLauncher.Wpf
{
    internal static class Exact
    {
        private sealed class Place
        {
            /// <summary>Where layout put the element in its parent, and where it was moved to.</summary>
            public Point Real, Shown = new(double.NaN, double.NaN);
            public Size Drawn;
            public Vector Shift;
            /// <summary>Whether <see cref="Overflow"/> has cut it off.</summary>
            public bool Cut;
        }

        private static readonly ConditionalWeakTable<Visual, Place> Places = [];
        private static readonly ConditionalWeakTable<TopLevel, object> Watched = [];

        public static void Install()
        {
            Layoutable.UseLayoutRoundingProperty.OverrideDefaultValue<Control>(false);
            // A window has whole pixels only.
            Layoutable.UseLayoutRoundingProperty.OverrideDefaultValue<WindowBase>(true);
            Tabs.Install();
            Letters.Install();
        }

        public static void Watch(TopLevel top)
        {
            if (Watched.TryAdd(top, top)) top.LayoutUpdated += (_, _) => Settle(top);
        }

        /// <summary>The size an element is drawn with: one that is drawn on whole pixels reaches from its left edge's to its right edge's.</summary>
        public static Size DrawnSize(Visual visual) => Places.TryGetValue(visual, out var place) && place.Drawn != default ? place.Drawn : visual.Bounds.Size;

        /// <summary>How far from its place an element with lines of its own to go by is drawn, so that it covers whole pixels.</summary>
        public static Vector Shift(Visual visual) => Places.TryGetValue(visual, out var place) ? place.Shift : default;

        private static void Settle(TopLevel top)
        {
            foreach (var child in top.GetVisualChildren()) Settle(child, default, default, top.RenderScaling);
        }

        /// <param name="real">Where the parent stands on the screen by layout, in pixels.</param>
        /// <param name="shown">Where it is shown.</param>
        /// <param name="scale">Pixels in one unit of the parent's.</param>
        private static void Settle(Visual visual, Point real, Point shown, double scale)
        {
            // What is hidden has not been laid out; it is looked at when it shows.
            if (!visual.IsVisible) return;
            var bounds = visual.Bounds;
            if (!Places.TryGetValue(visual, out var place)) Places.Add(visual, place = new Place());
            if (bounds.Position != place.Shown) place.Real = bounds.Position;
            if (visual is Layoutable element) Overflow(element, bounds.Size, place);
            var at = real + place.Real * scale;
            var snaps = Snaps(visual);
            var to = snaps ? Whole(at) : at;
            var moved = (to - shown) / scale;
            if (moved != bounds.Position) SetBounds(visual, new Rect(moved, bounds.Size));
            place.Shown = visual.Bounds.Position;
            var inside = visual.GetVisualParent() is LayoutTransformControl { LayoutTransform: { Value: { M12: 0, M21: 0, M11: > 0 } m } } ? scale * m.M11 : scale;
            if (visual is System.Windows.Controls.Border)
            {
                var end = Whole(at + new Point(bounds.Width, bounds.Height) * inside);
                var start = Whole(at);
                var lines = !snaps && HasLines(visual);
                var drawn = snaps || lines ? new Size(Math.Max(0, end.X - start.X) / inside, Math.Max(0, end.Y - start.Y) / inside) : default;
                var shift = lines ? (start - at) / inside : default;
                if (drawn != place.Drawn || shift != place.Shift) { (place.Drawn, place.Shift) = (drawn, shift); visual.InvalidateVisual(); }
            }
            // A drawing that is scaled to its place is not made of whole pixels.
            if (visual is Viewbox) return;
            foreach (var child in visual.GetVisualChildren()) Settle(child, at, to, inside);
        }

        /// <summary>WPF draws on whole pixels what asks for it. All else is drawn where layout put it; a text finds its line of pixels by itself.</summary>
        private static bool Snaps(Visual visual) => visual is StyledElement element and not (TextBlock or TextPresenter) && El.GetSnaps(element);

        /// <summary>The pixel-cornered border brings lines of its own to go by: only what it draws is moved, not where it is cut off.</summary>
        private static bool HasLines(Visual visual) => visual is CloudLauncher.Controls.SlateBorder { BorderThickness.IsUniform: true } slate
            && slate.CornerRadius != default && CloudLauncher.Services.LookState.Current.IsSlate;

        /// <summary>An element that is larger than its place: WPF starts it at the left or top edge, where Avalonia centres it, and cuts off
        /// what does not fit.</summary>
        private static void Overflow(Layoutable element, Size size, Place place)
        {
            if (Slot(element) is not { } slot) return;
            var m = element.Margin;
            double w = Math.Max(0, slot.Width - m.Left - m.Right), h = Math.Max(0, slot.Height - m.Top - m.Bottom);
            double most = WpfLayout.Limits(element.Width, element.MinWidth, element.MaxWidth).Max, tallest = WpfLayout.Limits(element.Height, element.MinHeight, element.MaxHeight).Max;
            bool wide = Math.Min(size.Width, most) > w + 0.01, high = Math.Min(size.Height, tallest) > h + 0.01;
            var beyond = size.Width > most + 0.01 || size.Height > tallest + 0.01;
            // A canvas shows what stands over its edges.
            if (!wide && !high && !beyond || element is Canvas)
            {
                if (place.Cut) { place.Cut = false; element.Clip = null; }
                return;
            }
            if (wide && element.HorizontalAlignment == HorizontalAlignment.Stretch) place.Real = place.Real.WithX(slot.X + m.Left);
            if (high && element.VerticalAlignment == VerticalAlignment.Stretch) place.Real = place.Real.WithY(slot.Y + m.Top);
            if (!place.Cut && element.Clip is not null) return;
            var room = wide || high ? new Rect(slot.X + m.Left - place.Real.X, slot.Y + m.Top - place.Real.Y, w, h) : new Rect(size);
            if (beyond) room = room.Intersect(new Rect(0, 0, Math.Min(most, size.Width), Math.Min(tallest, size.Height)));
            if (place.Cut && element.Clip is RectangleGeometry { Rect: var now } && now == room) return;
            place.Cut = true;
            element.Clip = new RectangleGeometry(room);
        }

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_PreviousArrange")]
        private static extern Rect? Slot(Layoutable element);

        /// <summary>The nearest whole pixel. WPF counts in single precision there, and a place right between two pixels goes to the next one.</summary>
        private static Point Whole(Point p) => new(MathF.Floor((float)p.X + 0.5f), MathF.Floor((float)p.Y + 0.5f));

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Bounds")]
        internal static extern void SetBounds(Visual visual, Rect bounds);

        // ── texts ──

        /// <summary>WPF sets texts in steps of a 300th of a pixel: every letter is as wide, and every line as high, as a whole number of them.</summary>
        public static double Step(double value) => Math.Round(value * 300) * (1.0 / 300);

        /// <summary>A text's size as WPF counts it: the space a line was broken at does not count.</summary>
        public static Size Measure(TextLayout layout, Thickness padding)
        {
            double width = 0, height = 0;
            var lines = layout.TextLines;
            for (var i = 0; i < lines.Count; i++)
            {
                width = Math.Max(width, i == lines.Count - 1 || lines[i].NewLineLength > 0 ? lines[i].WidthIncludingTrailingWhitespace : lines[i].Width);
                height += Step(lines[i].Height);
            }
            return new Size(width + padding.Left + padding.Right, height + padding.Top + padding.Bottom);
        }

        /// <summary>The room a text is set in: a hair more than it asked for, or the last word of a line would not fit for a rounding error;
        /// and as high as it likes, since WPF leaves out lines only where it may write "..." instead.</summary>
        public static Size Room(Size constraint, TextTrimming trimming)
        {
            const double hair = 0.01;
            return new Size(constraint.Width > 0 ? constraint.Width + hair : constraint.Width,
                trimming == TextTrimming.None ? double.PositiveInfinity : constraint.Height > 0 ? constraint.Height + hair : constraint.Height);
        }

        private sealed class Dots(TextRunProperties look) : ITextSource
        {
            public TextRun GetTextRun(int at) => at == 0 ? new TextCharacters("\u2026", look) : new TextEndOfParagraph();
        }

        /// <summary>Where the last line that fits is not the last one there is, WPF fills it to its end before it writes "...", and Avalonia
        /// stops at the word where the line would have been broken. Where not even "..." fits, WPF writes it all the same, Avalonia nothing.</summary>
        public static TextLayout FillLast(TextLayout layout, ITextSource source, int length, Avalonia.Controls.TextBlock text, double width)
        {
            if (text.TextTrimming == TextTrimming.None || length == 0 || layout.TextLines is not TextLine[] { Length: > 0 } lines) return layout;
            for (var i = 0; i < lines.Length; i++)
                if (lines[i] is { HasCollapsed: true, TextRuns.Count: 0 })
                {
                    var words = new GenericTextRunProperties(new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontFeatures, text.FontSize, text.TextDecorations, text.Foreground);
                    if (TextFormatter.Current.FormatLine(new Dots(words), 0, double.PositiveInfinity,
                            new GenericTextParagraphProperties(text.FlowDirection, TextAlignment.Left, true, false, words, TextWrapping.NoWrap, text.LineHeight, 0, text.LetterSpacing)) is { } dots) lines[i] = dots;
                }
            if (text.TextWrapping == TextWrapping.NoWrap) return layout;
            var last = lines[^1];
            if (last.FirstTextSourceIndex + last.Length >= length || last.NewLineLength > 0 || double.IsInfinity(width)) return layout;
            var plain = new GenericTextRunProperties(new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontFeatures, text.FontSize, text.TextDecorations, text.Foreground);
            var whole = new GenericTextParagraphProperties(text.FlowDirection, text.TextAlignment, true, false, plain, TextWrapping.NoWrap, text.LineHeight, 0, text.LetterSpacing);
            if (TextFormatter.Current.FormatLine(source, last.FirstTextSourceIndex, width, whole) is not { HasOverflowed: true } line) return layout;
            lines[^1] = line.Collapse(text.TextTrimming.CreateCollapsingProperties(new TextCollapsingCreateInfo(width, plain, text.FlowDirection)));
            return layout;
        }

        /// <summary>What a control makes of words it is given as its content.</summary>
        public sealed class Words : IDataTemplate
        {
            public bool Match(object? data) => data is not null and not Control;
            public Control? Build(object? data)
            {
                var text = new System.Windows.Controls.TextBlock();
                text.Bind(Avalonia.Controls.TextBlock.TextProperty, text.GetObservable(StyledElement.DataContextProperty, x => x?.ToString()));
                return text;
            }
        }
    }

    /// <summary>The words of a text box: a line is as high as <see cref="Exact.Step"/> makes it.</summary>
    public sealed class TextLines : TextPresenter
    {
        protected override Type StyleKeyOverride => typeof(TextPresenter);

        protected override Size MeasureOverride(Size available)
        {
            var size = base.MeasureOverride(available);
            double height = 0;
            foreach (var line in TextLayout.TextLines) height += Exact.Step(line.Height);
            return Math.Abs(height - size.Height) < 0.5 ? size.WithHeight(height) : size;
        }
    }

    /// <summary>Letters as wide as WPF sets them (<see cref="Exact.Step"/>). A tab goes to the next multiple of four letter heights, where
    /// Avalonia makes each one four spaces wide.</summary>
    internal sealed class Tabs(ITextShaperImpl inner) : ITextShaperImpl
    {
        public static void Install()
        {
            if (AvaloniaLocator.Current.GetService<ITextShaperImpl>() is { } shaper and not Tabs) AvaloniaLocator.CurrentMutable.Bind<ITextShaperImpl>().ToConstant(new Tabs(shaper));
        }

        public ShapedBuffer ShapeText(ReadOnlyMemory<char> text, TextShaperOptions options)
        {
            var shaped = inner.ShapeText(text, options);
            for (var i = 0; i < shaped.Length; i++)
            {
                var glyph = shaped[i];
                shaped[i] = new GlyphInfo(glyph.GlyphIndex, glyph.GlyphCluster, Exact.Step(glyph.GlyphAdvance), glyph.GlyphOffset);
            }
            if (!text.Span.Contains('\t') || !shaped.IsLeftToRight) return shaped;
            var letters = text.Span;
            var (stop, x) = (options.FontRenderingEmSize * 4, 0.0);
            var first = shaped.Length > 0 ? shaped[0].GlyphCluster : 0;
            for (var i = 0; i < shaped.Length; i++)
            {
                var glyph = shaped[i];
                var at = glyph.GlyphCluster - first;
                if (at >= 0 && at < letters.Length && letters[at] == '\t')
                    shaped[i] = glyph = new GlyphInfo(glyph.GlyphIndex, glyph.GlyphCluster, stop - x % stop, glyph.GlyphOffset);
                x += glyph.GlyphAdvance;
            }
            return shaped;
        }
    }

    /// <summary>The same on a control whose words may name an access key ("_Save").</summary>
    public sealed class AccessWords : IDataTemplate
    {
        public bool Match(object? data) => data is string;
        public Control? Build(object? data)
        {
            var text = new System.Windows.Controls.AccessText();
            text.Bind(Avalonia.Controls.TextBlock.TextProperty, text.GetObservable(StyledElement.DataContextProperty, x => x?.ToString()));
            return text;
        }
    }
}

namespace System.Windows.Controls
{
    /// <summary>A text that takes exactly the room it needs.</summary>
    public class TextBlock : Avalonia.Controls.TextBlock
    {
        static TextBlock() => ClipToBoundsProperty.OverrideDefaultValue<TextBlock>(false);
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.TextBlock);

        protected override Size MeasureOverride(Size availableSize)
        {
            base.MeasureOverride(availableSize);
            return CloudLauncher.Wpf.Exact.Measure(TextLayout, Padding);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            base.ArrangeOverride(finalSize);
            return finalSize;
        }

        private CloudLauncher.Wpf.WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);

        /// <summary>No words are drawn as an invisible letter, and a font without that letter puts its box for missing ones there.</summary>
        protected override void RenderTextLayout(Avalonia.Media.DrawingContext context, Point origin)
        {
            if (!string.IsNullOrEmpty(Text) || Inlines is { Count: > 0 }) base.RenderTextLayout(context, origin);
        }

        protected override TextLayout CreateTextLayout(string? text)
        {
            var asked = _constraint;
            _constraint = CloudLauncher.Wpf.Exact.Room(asked, TextTrimming);
            try
            {
                var layout = base.CreateTextLayout(text);
                return _textRuns is { } runs
                    ? CloudLauncher.Wpf.Exact.FillLast(layout, new InlinesTextSource(runs), runs.Sum(r => r.Length), this, _constraint.Width)
                    : CloudLauncher.Wpf.Exact.FillLast(layout, new SimpleTextSource(text ?? "", new GenericTextRunProperties(new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
                        FontFeatures, FontSize, TextDecorations, Foreground)), text?.Length ?? 0, this, _constraint.Width);
            }
            finally { _constraint = asked; }
        }
    }

    public class AccessText : Avalonia.Controls.Primitives.AccessText
    {
        static AccessText() => ClipToBoundsProperty.OverrideDefaultValue<AccessText>(false);
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.Primitives.AccessText);

        protected override Size MeasureOverride(Size availableSize)
        {
            base.MeasureOverride(availableSize);
            return CloudLauncher.Wpf.Exact.Measure(TextLayout, Padding);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            base.ArrangeOverride(finalSize);
            return finalSize;
        }

        private CloudLauncher.Wpf.WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);

        /// <summary>No words are drawn as an invisible letter, and a font without that letter puts its box for missing ones there.</summary>
        protected override void RenderTextLayout(Avalonia.Media.DrawingContext context, Point origin)
        {
            if (!string.IsNullOrEmpty(Text) || Inlines is { Count: > 0 }) base.RenderTextLayout(context, origin);
        }

        protected override TextLayout CreateTextLayout(string? text)
        {
            var asked = _constraint;
            _constraint = CloudLauncher.Wpf.Exact.Room(asked, TextTrimming);
            try { return base.CreateTextLayout(text); }
            finally { _constraint = asked; }
        }
    }
}
