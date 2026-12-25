// Moving a table's column by its title, as WPF's DataGridColumnHeadersPresenter does it (dotnet/wpf, MIT licence): the title follows the
// pointer half see-through, a blue line stands where the column would go.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace System.Windows.Controls
{
    public partial class DataGrid
    {
        private Carried? _carried;

        public event EventHandler<DataGridColumnEventArgs>? ColumnReordered;

        /// <summary>The titles' own area, which stays where it is as they scroll sideways.</summary>
        internal Visual? Titles => _headerRow;

        /// <summary>Shows the title at the pointer.</summary>
        /// <param name="at">The pointer in <see cref="Titles"/>.</param>
        /// <param name="held">How far right of the title's left edge it was taken.</param>
        internal void Carry(DataGridColumnHeader title, Point at, double held)
        {
            if (_headerRow is not { } row) return;
            if (_carried is null) row.Children.Add(_carried = new Carried(title));
            _carried.IsVisible = Near(title, at);
            (_carried.X, _carried.Line) = (at.X - held, Place(title, at.X).X);
            _carried.InvalidateVisual();
        }

        /// <summary>Lets the title go; with a place to go to, its column moves there.</summary>
        internal void Drop(DataGridColumnHeader title, Point? at)
        {
            if (_carried is { } carried) _headerRow?.Children.Remove(carried);
            _carried = null;
            if (at is not { } p || !Near(title, p) || title.Column is not { } column) return;
            var to = Place(title, p.X).Index;
            if (to < 0 || to == Columns.IndexOf(column)) return;
            Columns.Move(Columns.IndexOf(column), to);
            ColumnReordered?.Invoke(this, new DataGridColumnEventArgs(column));
        }

        /// <summary>The pointer may leave the titles by two of their heights.</summary>
        private static bool Near(DataGridColumnHeader title, Point at) => at.Y >= -2 * title.Bounds.Height && at.Y <= 3 * title.Bounds.Height;

        /// <summary>The column's new place, and where its left edge would be.</summary>
        private (int Index, double X) Place(DataGridColumnHeader title, double x)
        {
            if (_headers is not { } titles || _headerRow is not { } row) return (-1, 0);
            if (x < 0) return (0, 0);
            var from = Columns.IndexOf(title.Column!);
            double right = 0;
            for (var i = 0; i < titles.Children.Count; i++)
            {
                var (at, other) = (Columns.IndexOf(titles.Columns[i]), titles.Children[i]);
                var left = other.TranslatePoint(default, row)?.X ?? right;
                right = left + other.Bounds.Width;
                if (x <= left) return (at, left);
                if (x > right) continue;
                if (x >= (left + right) / 2) (at, left) = (at + 1, right);
                return (from < at ? at - 1 : at, left);
            }
            return (Columns.Count - 1, right);
        }

        private sealed class Carried : Control
        {
            private static readonly IBrush Blue = new SolidColorBrush(Color.FromRgb(0, 0, 128)).ToImmutable();
            private static readonly IPen Edge = new Pen(new SolidColorBrush(Color.FromRgb(0x68, 0x8C, 0xAF))).ToImmutable();
            private readonly DataGridColumnHeader _title;
            private readonly VisualBrush _picture;
            public double X, Line;

            public Carried(DataGridColumnHeader title)
            {
                _title = title;
                _picture = new VisualBrush(title) { Stretch = Stretch.Fill };
                IsHitTestVisible = false;
            }

            public override void Render(DrawingContext context)
            {
                var size = _title.Bounds.Size;
                using (context.PushOpacity(0.6))
                {
                    context.FillRectangle(_picture, new Rect(X + 1, 1, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 2)));
                    context.DrawRectangle(Edge, new Rect(X + 0.5, 0.5, Math.Max(0, size.Width - 1), Math.Max(0, size.Height - 1)));
                }
                context.FillRectangle(Blue, new Rect(Line - 1, 0, 2, size.Height));
            }
        }
    }
}
