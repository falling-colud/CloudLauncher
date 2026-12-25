// How wide a table's columns are, by the rules of WPF's DataGrid (dotnet/wpf, MIT licence): which column gives room, which one takes it, and in
// what order. The launcher's pages count on them, down to a column that is squeezed once and stays so, so they are followed step by step.
// A column has the width it is given (Value), the one it would like (DesiredValue) and the one it has (DisplayValue).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace System.Windows.Controls
{
    public partial class DataGrid
    {
        private static bool Near(double a, double b) => a == b || Math.Abs(a - b) < 1e-11 * (Math.Abs(a) + Math.Abs(b) + 10);
        private static bool Less(double a, double b) => a < b && !Near(a, b);
        private static bool Over(double a, double b) => a > b && !Near(a, b);
        private static bool Some(double a) => a > 1e-9;
        internal static double Fit(double width, DataGridColumn c) => Math.Min(Math.Max(width, c.MinWidth), c.MaxWidth);

        private bool _widthsAsked, _resetAutos;

        private List<DataGridColumn> Stars => Columns.Where(c => c.Shown && c.Width.IsStar).ToList();
        private double ColumnRoom => _scroll?.Viewport.Width ?? 0;
        private double UsedWidth => Columns.Where(c => c.Shown).Sum(c => c.Width.DisplayValue);

        /// <summary>Has all widths worked out anew before the next picture.</summary>
        internal void AskWidths(bool resetAutos = false)
        {
            _resetAutos |= resetAutos;
            if (_widthsAsked) return;
            _widthsAsked = true;
            Dispatcher.UIThread.Post(() => { WorkOutWidths(); WidthsMoved(); }, DispatcherPriority.Render);
        }

        private void WorkOutWidths()
        {
            if (Stars.Count > 0)
            {
                foreach (var c in Columns)
                    if (c.Shown && !c.Width.IsStar) c.Has(Fit(double.IsNaN(c.Width.DesiredValue) ? c.MinWidth : c.Width.DesiredValue, c));
                ShareAll(ColumnRoom);
            }
            else GrowAll();
            if (_resetAutos)
            {
                foreach (var c in Columns) if (c.Width.IsAuto) c.Width = DataGridLength.Auto;
                _resetAutos = false;
            }
            _widthsAsked = false;
        }

        /// <summary>The cells of every row, and the titles, have to be measured again.</summary>
        internal void WidthsMoved()
        {
            _headers?.InvalidateMeasure();
            _headers?.InvalidateArrange();
            foreach (var row in Rows) { row.Cells?.InvalidateMeasure(); row.Cells?.InvalidateArrange(); }
        }

        private double _roomBefore, _roomNow;
        private bool _roomMoves;

        /// <summary>The place for the rows became wider or narrower, by the window or by the bar at its side.</summary>
        private void RoomChanged(double from, double to)
        {
            if (_widthsAsked || Near(from, to)) return;
            _roomNow = to;
            if (_roomMoves) return;
            (_roomMoves, _roomBefore) = (true, from);
            Dispatcher.UIThread.Post(() =>
            {
                var change = _roomNow - _roomBefore;
                if (!Near(change, 0))
                {
                    WidthsMoved();
                    if (!_widthsAsked && Stars.Count > 0)
                    {
                        if (Some(change)) Give(null, change);
                        else if (Less(change, 0)) Take(null, -change, false, _roomNow);
                    }
                }
                _roomMoves = false;
            }, DispatcherPriority.Loaded);
        }

        /// <summary>A cell or title of a column that fits its content has been measured.</summary>
        internal void Wants(DataGridColumn c, bool title, double width)
        {
            var w = c.Width;
            if (!w.IsAuto && w.UnitType != (title ? DataGridLengthUnitType.SizeToHeader : DataGridLengthUnitType.SizeToCells)) return;
            if (!double.IsNaN(w.DesiredValue) && !Less(w.DesiredValue, width)) return;
            if (double.IsNaN(w.DisplayValue)) { c.Set(new(w.Value, w.UnitType, width, Fit(width, c))); return; }
            var wanted = Fit(w.DesiredValue, c);
            c.Set(new(w.Value, w.UnitType, width, w.DisplayValue));
            if (Near(wanted, w.DisplayValue)) Resize(c, width - w.DisplayValue, true);
        }

        /// <summary>A page has given a column another width.</summary>
        internal void WidthGiven(DataGridColumn c, DataGridLength old)
        {
            if (_widthsAsked) return;
            var w = c.Width;
            if (old.IsStar && !w.IsStar && Stars.Count == 0) GrowAll();
            else if (w.IsStar && !old.IsStar)
            {
                if (!PerStar(c, out _)) { WorkOutWidths(); return; }
                c.Set(new(w.Value, w.UnitType, w.DesiredValue, c.MinWidth + GiveOthers(null, old.DisplayValue - c.MinWidth)));
                ShareStars(ColumnRoom - Columns.Where(o => o.Shown && !o.Width.IsStar).Sum(o => o.Width.DisplayValue));
            }
            else if (w.IsStar) ShareStars(ColumnRoom - Columns.Where(o => o.Shown && !o.Width.IsStar).Sum(o => o.Width.DisplayValue));
            else if (Stars.Count > 0)
            {
                if (Over(w.DesiredValue, old.DisplayValue))
                {
                    var missing = Take(c, w.DesiredValue - old.DisplayValue, true, ColumnRoom);
                    if (Some(missing)) c.Has(Math.Max(w.DisplayValue - missing, c.MinWidth));
                }
                else if (Less(w.DesiredValue, old.DisplayValue)) Give(c, old.DisplayValue - Fit(w.DesiredValue, c));
            }
        }

        private void GrowAll()
        {
            foreach (var c in Columns)
                if (c.Shown && Over(c.Width.DesiredValue, c.Width.DisplayValue) && !Near(c.Width.DisplayValue, c.MaxWidth)) c.Has(Math.Min(c.Width.DesiredValue, c.MaxWidth));
        }

        // ── all at once ──

        private void ShareAll(double room)
        {
            var shown = Columns.Where(c => c.Shown).ToList();
            room = Math.Min(Math.Max(room, shown.Sum(c => c.MinWidth)), shown.Sum(c => c.MaxWidth));
            double stars = Stars.Sum(c => c.MinWidth), others = room - stars, used = shown.Where(c => !c.Width.IsStar).Sum(c => c.Width.DisplayValue);
            if (Less(others, used)) TakeOthers(null, used - others);
            ShareStars(stars + Math.Max(others - used, 0));
        }

        /// <summary>Shares room among the star columns by their numbers. One that would come out below its least or above its most width
        /// gets that, and the others share what is left. Returns what they use.</summary>
        private double ShareStars(double room)
        {
            var open = Stars;
            var least = new List<DataGridColumn>();
            double parts = open.Sum(c => c.Width.Value), used = 0;
            room = Math.Min(Math.Max(room, open.Sum(c => c.MinWidth)), open.Sum(c => c.MaxWidth));
            while (open.Count > 0)
            {
                var per = room / parts;
                for (var i = 0; i < open.Count; i++)
                {
                    var c = open[i];
                    if (!Over(c.MinWidth, room * c.Width.Value / parts)) continue;
                    room = Math.Max(0, room - c.MinWidth);
                    parts -= c.Width.Value;
                    open.RemoveAt(i--);
                    least.Add(c);
                }
                if (open.FirstOrDefault(c => Less(c.MaxWidth, room * c.Width.Value / parts)) is { } wide)
                {
                    open.Remove(wide);
                    room -= wide.MaxWidth;
                    used += wide.MaxWidth;
                    parts -= wide.Width.Value;
                    wide.Star(wide.MaxWidth, per * wide.Width.Value, wide.Width.Value);
                    foreach (var c in least) { open.Add(c); room += c.MinWidth; parts += c.Width.Value; }
                    least.Clear();
                    continue;
                }
                foreach (var c in least) { used += c.MinWidth; c.Star(c.MinWidth, c.Width.Value * per, c.Width.Value); }
                foreach (var c in open) { var w = room * c.Width.Value / parts; used += w; c.Star(w, c.Width.Value * per, c.Width.Value); }
                break;
            }
            return used;
        }

        // ── room to give away, room to find ──

        /// <summary>Gives room away: to the columns that have less than they would like, in equal steps, then to the stars.</summary>
        private double Give(DataGridColumn? except, double extra)
        {
            var (asked, room, used) = (extra, ColumnRoom, UsedWidth);
            if (except is null) extra = Math.Min(extra, Math.Max(0, room - used));
            else if (Over(used, room)) extra -= Math.Min(used - room, extra);
            extra = GiveOthers(except, extra);
            if (!Some(extra)) return extra;
            var stars = Stars;
            var now = stars.Sum(c => c.Width.DisplayValue);
            if (except is null || !stars.Contains(except)) now += extra;
            else if (!Near(asked, extra)) now -= asked - extra;
            return Math.Max(ShareStars(Math.Min(now, stars.Sum(c => c.MaxWidth))) - now, 0);
        }

        private double GiveOthers(DataGridColumn? except, double extra)
        {
            while (Some(extra))
            {
                var open = Columns.Where(c => c != except && c.Shown && !c.Width.IsStar && Less(c.Width.DisplayValue, c.Width.DesiredValue) && !Near(c.Width.DisplayValue, c.MaxWidth)).ToList();
                if (open.Count == 0) break;
                var step = open.Min(c => Math.Min(c.Width.DesiredValue, c.MaxWidth) - c.Width.DisplayValue);
                if (!Less(step * open.Count, extra)) (step, extra) = (extra / open.Count, 0);
                else extra -= step * open.Count;
                foreach (var c in open) if (Less(c.Width.DisplayValue, Math.Min(c.Width.DesiredValue, c.MaxWidth))) c.Has(c.Width.DisplayValue + step);
            }
            return extra;
        }

        /// <summary>Finds room: first what no column uses, then from the stars, then from the others in equal steps. Returns what is missing.</summary>
        private double Take(DataGridColumn? except, double take, bool alreadyUsed, double total)
        {
            take = Unused(alreadyUsed, take, total);
            if (Some(take))
            {
                var stars = Stars;
                var now = stars.Sum(c => c.Width.DisplayValue) + (except is not null && stars.Contains(except) ? take : 0) - take;
                take = Math.Max(ShareStars(Math.Max(now, stars.Sum(c => c.MinWidth))) - now, 0);
            }
            return TakeOthers(except, take);
        }

        private double Unused(bool alreadyUsed, double take, double total)
        {
            var used = UsedWidth;
            if (alreadyUsed) return total > used || Near(total, used) ? 0 : Math.Min(used - total, take);
            return Some(total - used) ? Math.Max(0, take - (total - used)) : take;
        }

        private double TakeOthers(DataGridColumn? except, double take)
        {
            while (Some(take))
            {
                var open = Columns.Where(c => c != except && c.Shown && !c.Width.IsStar && Over(c.Width.DisplayValue, c.MinWidth)).ToList();
                if (open.Count == 0) break;
                var step = open.Min(c => c.Width.DisplayValue - c.MinWidth);
                if (!Less(step * open.Count, take)) (step, take) = (take / open.Count, 0);
                else take -= step * open.Count;
                foreach (var c in open) c.Has(c.Width.DisplayValue - step);
            }
            return take;
        }

        /// <summary>What one star is worth, by the first star column that knows. False when there is no other star column.</summary>
        private bool PerStar(DataGridColumn? except, out double per)
        {
            (per, var any) = (0, false);
            foreach (var c in Columns)
            {
                if (c == except || !c.Shown || !c.Width.IsStar) continue;
                any = true;
                if (Near(c.Width.Value, 0) || Near(c.Width.DesiredValue, 0)) continue;
                per = c.Width.DesiredValue / c.Width.Value;
                break;
            }
            return any;
        }

        // ── one column grows or shrinks: by its content, or by the mouse at its edge ──

        internal void Resize(DataGridColumn c, double change, bool keepAuto)
        {
            var wanted = c.Width.DisplayValue + change;
            if (Less(wanted, c.MinWidth)) change = c.MinWidth - c.Width.DisplayValue;
            else if (Over(wanted, c.MaxWidth)) change = c.MaxWidth - c.Width.DisplayValue;
            var at = Columns.IndexOf(c);
            if (Some(change)) Wider(c, at, change, keepAuto);
            else if (Less(change, 0)) Narrower(c, at, -change, keepAuto);
        }

        private static void By(DataGridColumn c, double change, bool keepAuto)
        {
            var w = c.Width;
            var now = Fit(w.DisplayValue + change, c);
            if (w.IsStar) c.Star(now, now, now / (w.DesiredValue / w.Value));
            else if (!w.IsAbsolute && keepAuto) c.Has(now);
            else c.Set(new(now, DataGridLengthUnitType.Pixel, now, now));
        }

        private static bool Takes(DataGridColumn c) => c.Shown && c.CanUserResize;

        private void Wider(DataGridColumn c, int at, double change, bool keepAuto)
        {
            if (!PerStar(null, out var per)) { By(c, change, keepAuto); return; }
            var rest = Unused(false, change, ColumnRoom);
            if (Less(rest, change)) By(c, change - rest, keepAuto);
            rest = FromOthers(rest, true);
            while (Some(rest))
            {
                var open = Columns.Skip(at + 1).Where(o => Takes(o) && o.Width.IsStar && !Near(o.Width.Value, 0) && Over(o.Width.DisplayValue, o.MinWidth)).ToList();
                if (open.Count == 0) break;
                double parts = open.Sum(o => o.Width.Value), step = open.Min(o => (o.Width.DisplayValue - o.MinWidth) / o.Width.Value);
                double moved;
                if (Less(rest, step * parts)) (step, moved, rest) = (rest / parts, rest, 0);
                else { moved = step * parts; rest -= moved; }
                By(c, moved, keepAuto);
                foreach (var o in open) { var w = o.Width.DisplayValue - o.Width.Value * step; o.Star(Math.Max(w, o.MinWidth), w, w / per); }
            }
            FromOthers(rest, false);

            // From the last column back to this one: first only what a column has beyond its wish, later all it can spare.
            double FromOthers(double need, bool spare)
            {
                if (!Some(need)) return need;
                double got = 0;
                for (var i = Columns.Count - 1; i > at; i--)
                {
                    var o = Columns[i];
                    if (!Takes(o) || o.Width.IsStar) continue;
                    var has = o.Width.DisplayValue - (spare ? Math.Max(o.Width.DesiredValue, o.MinWidth) : o.MinWidth);
                    if (!Some(has)) continue;
                    var last = !Less(got + has, need);
                    if (last) has = need - got;
                    o.Has(o.Width.DisplayValue - has);
                    got += has;
                    if (last) break;
                }
                if (Some(got)) { By(c, got, keepAuto); need -= got; }
                return need;
            }
        }

        private void Narrower(DataGridColumn c, int at, double change, bool keepAuto)
        {
            if (!PerStar(null, out var per)) { By(c, -change, keepAuto); return; }
            var rest = ToOthers(change, false);
            while (Some(rest))
            {
                var open = Columns.Skip(at + 1).Where(o => Takes(o) && o.Width.IsStar && !Near(o.Width.Value, 0) && Less(o.Width.DisplayValue, o.MaxWidth)).ToList();
                if (open.Count == 0) break;
                double parts = open.Sum(o => o.Width.Value), step = open.Min(o => (o.MaxWidth - o.Width.DisplayValue) / o.Width.Value);
                double moved;
                if (Less(rest, step * parts)) (step, moved, rest) = (rest / parts, rest, 0);
                else { moved = step * parts; rest -= moved; }
                By(c, -moved, keepAuto);
                foreach (var o in open) { var w = o.Width.DisplayValue + o.Width.Value * step; o.Star(Math.Min(w, o.MaxWidth), w, w / per); }
            }
            rest = ToOthers(rest, true);
            if (Some(rest) && !c.Width.IsStar) By(c, -rest, keepAuto);

            double ToOthers(double spare, bool beyond)
            {
                if (!Some(spare)) return spare;
                double given = 0;
                for (var i = at + 1; i < Columns.Count; i++)
                {
                    var o = Columns[i];
                    var most = beyond ? o.MaxWidth : Math.Min(o.Width.DesiredValue, o.MaxWidth);
                    if (!Takes(o) || o.Width.IsStar || !Less(o.Width.DisplayValue, most)) continue;
                    var takes = most - o.Width.DisplayValue;
                    var last = !Less(given + takes, spare);
                    if (last) takes = spare - given;
                    o.Has(o.Width.DisplayValue + takes);
                    given += takes;
                    if (last) break;
                }
                if (Some(given)) { By(c, -given, keepAuto); spare -= given; }
                return spare;
            }
        }
    }

    /// <summary>The cells of a row, or the titles above them, side by side.</summary>
    internal sealed class DataGridCellsPanel(DataGrid grid, List<DataGridColumn> columns, bool titles) : Panel
    {
        public IReadOnlyList<DataGridColumn> Columns { get; } = columns;

        protected override Size MeasureOverride(Size available)
        {
            double height = 0, width = 0;
            for (var i = 0; i < Children.Count; i++)
            {
                var (cell, column) = (Children[i], Columns[i]);
                var own = column.Width.IsAuto || column.Width.UnitType == (titles ? DataGridLengthUnitType.SizeToHeader : DataGridLengthUnitType.SizeToCells);
                double natural = 0;
                if (own) { cell.Measure(new Size(double.PositiveInfinity, available.Height)); natural = cell.DesiredSize.Width; }
                if (natural == 0) cell.Measure(new Size(Limit(column), available.Height));
                grid.Wants(column, titles, natural == 0 ? cell.DesiredSize.Width : natural);
                var has = column.Width.DisplayValue;
                if (own && natural > has) cell.Measure(new Size(has, available.Height));
                width += double.IsNaN(has) ? cell.DesiredSize.Width : has;
                height = Math.Max(height, cell.DesiredSize.Height);
            }
            return new Size(width, titles ? height : height + 1);   // the line under the row
        }

        private double Limit(DataGridColumn c) => !double.IsNaN(c.Width.DisplayValue) ? c.Width.DisplayValue
            : c.Width.IsAbsolute || c.Width.IsStar || c.Width.UnitType == (titles ? DataGridLengthUnitType.SizeToCells : DataGridLengthUnitType.SizeToHeader) ? c.ActualWidth
            : double.PositiveInfinity;

        protected override Size ArrangeOverride(Size final)
        {
            var known = Columns.Where(c => !double.IsNaN(c.Width.DisplayValue)).ToList();
            var average = known.Count == 0 ? 0 : known.Average(c => c.Width.DisplayValue);
            double x = 0, height = titles ? final.Height : Math.Max(0, final.Height - 1);
            for (var i = 0; i < Children.Count; i++)
            {
                var w = Columns[i].Width.DisplayValue;
                if (double.IsNaN(w)) w = DataGrid.Fit(average, Columns[i]);
                Children[i].Arrange(new Rect(x, 0, w, height));
                x += w;
            }
            return final;
        }
    }
}
