using Avalonia;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

// The four layouts of the graph canvas, ported from the Windows launcher's ModGraphView. Each places the
// nodes (and the boxes, wheels and rules behind them) and returns the size of what it drew.
public sealed partial class ModGraphCanvas
{
    /// <summary>Places a node at (x, y).</summary>
    private GNode Place(PackMod m, double x, double y)
    {
        var node = new GNode { Mod = m, X = x, Y = y, Thickness = PriorityPalette.IsEmphasized(m.Priority) ? 2 : 1 };
        _nodes.Add(node);
        _byMod[m] = node;
        return node;
    }

    private (double w, double h) LayoutCategories()
    {
        const double clusterGap = 34;
        var groups = new Dictionary<string, List<PackMod>>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in _mods)
        {
            var cat = m.Meta.Categories.FirstOrDefault() ?? "Uncategorized";
            if (!groups.TryGetValue(cat, out var list)) groups[cat] = list = new();
            list.Add(m);
        }

        // Clusters follow the order set on the Categories page; anything not declared there trails after,
        // and "Uncategorized" always sits last.
        var declared = App.State.ModMetadata.Categories(_packId).Select(c => c.Name).ToList();
        int Rank(string key)
        {
            var i = declared.FindIndex(n => string.Equals(n, key, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? int.MaxValue : i;
        }

        var ordered = groups.Keys.Where(k => !string.Equals(k, "Uncategorized", StringComparison.OrdinalIgnoreCase))
            .OrderBy(Rank).ThenBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        if (groups.Keys.Any(k => string.Equals(k, "Uncategorized", StringComparison.OrdinalIgnoreCase)))
            ordered.Add("Uncategorized");

        // Clusters the user has dragged keep their saved spot; the rest flow left-to-right.
        double flowX = Origin, maxRight = 0, maxBottom = 0;
        foreach (var key in ordered)
        {
            var n = groups[key].Count;

            // A folded category keeps its header (and its place in the flow) and nothing else. Its mods are
            // simply not placed, which also drops their dependency lines.
            if (App.State.ModMetadata.IsCategoryCollapsed(_packId, key))
            {
                var collapsedW = Math.Clamp(120 + key.Length * 7.5, 190, 340);
                var collapsedH = HeaderH + 10;
                double cbx, cby;
                if (App.State.ModMetadata.TryGetCategoryPosition(_packId, key, out var csx, out var csy)) { cbx = csx; cby = csy; }
                else
                {
                    cbx = flowX; cby = Origin;
                    flowX += collapsedW + clusterGap;
                }
                _clusters.Add(new GCluster { Key = key, X = cbx, Y = cby, W = collapsedW, H = collapsedH, Collapsed = true, Count = n });
                maxRight = Math.Max(maxRight, cbx + collapsedW);
                maxBottom = Math.Max(maxBottom, cby + collapsedH);
                continue;
            }

            // Inside a cluster the mods are split into content-size bands, largest on the left, each its own
            // block of columns with a rule between. The meter on each node shows the band.
            var bands = groups[key]
                .GroupBy(z => z.ContentSize)
                .OrderByDescending(g => g.Key)
                .Select(g => g.OrderByDescending(z => z.Priority)
                              .ThenBy(z => z.DisplayName, StringComparer.OrdinalIgnoreCase).ToList())
                .ToList();

            // One shared column height across bands keeps the cluster rectangular instead of ragged.
            var rowsPerCol = Math.Clamp((int)Math.Ceiling(Math.Sqrt(n)), 1, 6);
            var bandCols = bands.Select(b => (int)Math.Ceiling(b.Count / (double)rowsPerCol)).ToList();
            var rows = bands.Max(b => Math.Min(b.Count, rowsPerCol));

            var cw = 0.0;
            for (var b = 0; b < bands.Count; b++)
            {
                cw += bandCols[b] * NodeW + (bandCols[b] - 1) * HGap;
                if (b < bands.Count - 1) cw += BandDividerGap;
            }
            var ch = rows * NodeH + (rows - 1) * VGap;
            var boxW = cw + InnerPad * 2;
            var boxH = HeaderH + ch + InnerPad * 2;

            double bx, by;
            if (App.State.ModMetadata.TryGetCategoryPosition(_packId, key, out var sx, out var sy)) { bx = sx; by = sy; }
            else
            {
                bx = flowX; by = Origin;
                flowX += boxW + clusterGap;
            }

            var cv = new GCluster { Key = key, X = bx, Y = by, W = boxW, H = boxH, Count = n };
            var x = bx + InnerPad;
            var top = by + HeaderH;
            for (var b = 0; b < bands.Count; b++)
            {
                var band = bands[b];
                for (var i = 0; i < band.Count; i++)
                {
                    int c = i / rowsPerCol, r = i % rowsPerCol;   // fill down a column, then across
                    cv.Nodes.Add(Place(band[i], x + c * (NodeW + HGap), top + r * (NodeH + VGap)));
                }

                x += bandCols[b] * NodeW + (bandCols[b] - 1) * HGap;
                if (b == bands.Count - 1) continue;
                cv.Dividers.Add(new GRule { X = x + BandDividerGap / 2, Y = top, H = ch });
                x += BandDividerGap;
            }

            _clusters.Add(cv);
            maxRight = Math.Max(maxRight, bx + boxW);
            maxBottom = Math.Max(maxBottom, by + boxH);
        }
        return (maxRight + Origin, maxBottom + Origin);
    }

    private (double w, double h) LayoutDependencies()
    {
        var graph = _graph ??= ModGraph.Build(_mods);
        var depth = new Dictionary<PackMod, int>();
        int Depth(PackMod m, HashSet<PackMod> stack)
        {
            if (depth.TryGetValue(m, out var cached)) return cached;
            if (!stack.Add(m)) return 0;
            var max = 0;
            foreach (var d in graph.DependenciesOf(m)) max = Math.Max(max, 1 + Depth(d, stack));
            stack.Remove(m);
            return depth[m] = max;
        }
        foreach (var m in _mods) Depth(m, new HashSet<PackMod>());
        var maxLayer = _mods.Max(m => depth[m]);

        var order = new Dictionary<int, List<PackMod>>();
        for (var d = 0; d <= maxLayer; d++)
            order[d] = _mods.Where(m => depth[m] == d).OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

        // Barycenter ordering: a few sweeps pulling each node next to its connected neighbours, which keeps
        // dependency lines short.
        var index = new Dictionary<PackMod, int>(_mods.Count);
        foreach (var lay in order.Values) for (var i = 0; i < lay.Count; i++) index[lay[i]] = i;

        var bary = new Dictionary<PackMod, double>(_mods.Count);
        for (var iter = 0; iter < 4; iter++)
        {
            for (var d = 0; d <= maxLayer; d++)
            {
                var lay = order[d];
                if (lay.Count < 2) continue;
                foreach (var m in lay) bary[m] = Bary(m);
                lay.Sort((a, b) => bary[a].CompareTo(bary[b]));
                for (var i = 0; i < lay.Count; i++) index[lay[i]] = i;
            }
        }

        double Bary(PackMod m)
        {
            double sum = 0; var count = 0;
            foreach (var nb in graph.DependenciesOf(m))
                if (index.TryGetValue(nb, out var ix)) { sum += ix; count++; }
            foreach (var nb in graph.DependentsOf(m))
                if (index.TryGetValue(nb, out var ix)) { sum += ix; count++; }
            return count == 0 ? index[m] : sum / count;
        }

        var maxCols = order.Values.Max(l => l.Count);
        var fullW = maxCols * NodeW + (maxCols - 1) * HGap;
        var rowH = NodeH + VGap * 3;
        for (var d = 0; d <= maxLayer; d++)
        {
            var lay = order[d];
            var y = Origin + (maxLayer - d) * rowH; // roots (deepest) on top
            var layW = lay.Count * NodeW + (lay.Count - 1) * HGap;
            var startX = Origin + (fullW - layW) / 2;
            for (var i = 0; i < lay.Count; i++)
                Place(lay[i], startX + i * (NodeW + HGap), y);
        }
        return (Origin * 2 + fullW, Origin * 2 + (maxLayer + 1) * rowH);
    }

    /// <summary>Radial dependency clusters: every mod that something needs is the hub of a wheel, with the
    /// mods that need it on rings around it. A mod needing several hubs goes in the wheel with the most
    /// dependents; its other lines cross wheels. Wheels are shelf-packed into a roughly square area so
    /// everything fits the viewport.</summary>
    private (double w, double h) LayoutCircles()
    {
        const double slot = NodeW + 16;      // arc length reserved per node on a ring
        const double ringGap = NodeW + 20;   // rings must clear a node's width, since nodes are wide and axis-aligned
        // Ring nodes at 3 and 9 o'clock sit beside the hub, so the first ring must clear a full node width
        // (184) plus a margin.
        const double firstRadius = 205;
        const double wheelPad = 26;
        const double wheelGap = 46;

        var graph = _graph ??= ModGraph.Build(_mods);
        var hubs = _mods.Where(m => graph.DependentsOf(m).Count > 0)
            .OrderByDescending(m => graph.DependentsOf(m).Count)
            .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var hubSet = new HashSet<PackMod>(hubs);
        var assigned = new HashSet<PackMod>();

        // Build the wheels: hub + rings of members, radius growing with the member count.
        var wheels = new List<(PackMod hub, List<List<PackMod>> rings, double radius)>();
        foreach (var hub in hubs)
        {
            var members = graph.DependentsOf(hub)
                .Where(d => !hubSet.Contains(d) && !assigned.Contains(d))
                .OrderBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var m in members) assigned.Add(m);

            var rings = new List<List<PackMod>>();
            var r = firstRadius;
            var remaining = members;
            while (remaining.Count > 0)
            {
                var cap = Math.Max(3, (int)Math.Floor(2 * Math.PI * r / slot));
                rings.Add(remaining.Take(cap).ToList());
                remaining = remaining.Skip(cap).ToList();
                r += ringGap;
            }
            var outer = rings.Count == 0 ? 0 : firstRadius + (rings.Count - 1) * ringGap;
            // Bounding radius: the outermost ring plus half a node so no node pokes out of the disc.
            var radius = rings.Count == 0 ? NodeW / 2 + 8 : outer + NodeW / 2 + wheelPad;
            wheels.Add((hub, rings, radius));
        }

        // Shelf-pack the wheels, biggest first, into a roughly square area.
        var totalArea = wheels.Sum(w => 4 * w.radius * w.radius);
        var largest = wheels.Count == 0 ? 0 : wheels.Max(w => 2 * w.radius);
        var rowLimit = Math.Max(largest, Math.Sqrt(totalArea) * 1.15);
        double x = Origin, y = Origin, rowH = 0, maxRight = 0, maxBottom = 0;
        foreach (var (hub, rings, radius) in wheels.OrderByDescending(w => w.radius))
        {
            var d = 2 * radius;
            if (x > Origin && x + d > Origin + rowLimit)
            {
                x = Origin;
                y += rowH + wheelGap;
                rowH = 0;
            }
            var cx = x + radius;
            var cy = y + radius;
            var wheel = new GWheel { Cx = cx, Cy = cy, Radius = radius, HasRings = rings.Count > 0 };
            for (var k = 0; k < rings.Count; k++) wheel.Rings.Add(firstRadius + k * ringGap);
            _wheels.Add(wheel);

            // Hub in the middle, members around it; alternate rings start half a step round so the spokes
            // don't line up into a single crowded column.
            Place(hub, cx - NodeW / 2, cy - NodeH / 2);
            for (var k = 0; k < rings.Count; k++)
            {
                var ring = rings[k];
                var r = firstRadius + k * ringGap;
                var step = 2 * Math.PI / ring.Count;
                var start = -Math.PI / 2 + (k % 2 == 1 ? step / 2 : 0);
                for (var i = 0; i < ring.Count; i++)
                {
                    var a = start + i * step;
                    Place(ring[i], cx + r * Math.Cos(a) - NodeW / 2, cy + r * Math.Sin(a) - NodeH / 2);
                }
            }

            x += d + wheelGap;
            rowH = Math.Max(rowH, d);
            maxRight = Math.Max(maxRight, cx + radius);
            maxBottom = Math.Max(maxBottom, cy + radius);
        }
        if (wheels.Count > 0) y += rowH + wheelGap;

        // Everything that neither needs nor is needed by another installed mod: a plain grid block.
        var singles = _mods.Where(m => !hubSet.Contains(m) && !assigned.Contains(m))
            .OrderByDescending(m => m.Priority)
            .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (singles.Count > 0)
        {
            var blockW = Math.Max(rowLimit, NodeW + InnerPad * 2);
            var cols = Math.Max(1, (int)((blockW - InnerPad * 2 + HGap) / (NodeW + HGap)));
            cols = Math.Min(cols, singles.Count);
            var rows = (int)Math.Ceiling(singles.Count / (double)cols);
            var boxW = cols * NodeW + (cols - 1) * HGap + InnerPad * 2;
            var boxH = HeaderH + rows * NodeH + (rows - 1) * VGap + InnerPad * 2;
            _boxes.Add(new GBox { Rect = new Rect(Origin, y, boxW, boxH), Label = "No dependencies" });
            for (var i = 0; i < singles.Count; i++)
            {
                int c = i % cols, rr = i / cols;
                Place(singles[i], Origin + InnerPad + c * (NodeW + HGap), y + HeaderH + rr * (NodeH + VGap));
            }
            maxRight = Math.Max(maxRight, Origin + boxW);
            maxBottom = Math.Max(maxBottom, y + boxH);
        }

        return (maxRight + Origin, maxBottom + Origin);
    }

    /// <summary>The free layout: saved positions where there are some, the rest in rows below.</summary>
    private (double w, double h) LayoutCustom()
    {
        double maxX = 0, maxY = 0;
        var unsaved = new List<PackMod>();
        foreach (var m in _mods)
        {
            if (App.State.ModMetadata.TryGetNodePosition(_packId, m.Key, out var x, out var y))
            {
                Place(m, x, y);
                maxX = Math.Max(maxX, x + NodeW);
                maxY = Math.Max(maxY, y + NodeH);
            }
            else unsaved.Add(m);
        }

        var avail = Bounds.Width > 80 ? Bounds.Width : 1000;
        var cols = Math.Max(1, (int)(avail / (NodeW + HGap)));
        var gy = maxY > 0 ? maxY + VGap * 2 : Origin;
        for (var i = 0; i < unsaved.Count; i++)
        {
            int r = i / cols, c = i % cols;
            var x = Origin + c * (NodeW + HGap);
            var y = gy + r * (NodeH + VGap);
            Place(unsaved[i], x, y);
            maxX = Math.Max(maxX, x + NodeW);
            maxY = Math.Max(maxY, y + NodeH);
        }
        return (maxX + Origin, maxY + Origin);
    }
}
