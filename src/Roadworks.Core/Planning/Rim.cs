using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Planning;

/// <summary>
/// Walks along the edge of the carriageway and lays the strips beside it: shoulder, kerb, verge, pavement outside, bike
/// lanes inside (D7). Each piece of edge knows which road's side it is; the pieces in between are corners, where
/// the strips of one road run over into those of the next.
/// </summary>
internal sealed class Rim
{
    /// <summary>A piece of the carriageway's edge, walked with the road on the right.</summary>
    private sealed class Piece
    {
        public P2 A, B;
        public Chain? Chain;
        public bool Right;
        public double SA, SB;
        public bool Cut;          // the straight end of a road that goes on in another piece of the map
        public Edging EA, EB;
        public Surface Shoulder = Surface.Gravel, Pavement = Surface.Paving;
        public double BikeA, BikeB;
        public double Length => P2.Distance(A, B);
        public P2 Along => (B - A).Unit();
        public P2 Out => -(B - A).Unit().Right;
    }

    private readonly List<List<Piece>> _rings = [];
    private readonly List<Chain> _chains;

    /// <summary>For each chain, the stretches where its left (0) or right (1) edge really is the edge of the carriageway.</summary>
    public Dictionary<(int Chain, bool Right), List<(double From, double To)>> Exposed { get; } = [];

    /// <summary>
    /// Kerb lines with their height at both ends, to give every raised vertex its height. Where a kerb is lowered, the
    /// lines are cut there, and <paramref name="pins"/> gets short lines across kerb and pavement: the plan must have
    /// vertices on them, or a straight kerb would run on without noticing.
    /// </summary>
    public List<KerbLine> KerbLines(IReadOnlyList<Drop> drops, List<(P2, P2)> pins)
    {
        var lines = new List<KerbLine>();
        var of = drops.ToLookup(d => (d.Chain.Index, d.Right));
        foreach (var p in _rings.SelectMany(r => r))
        {
            if (!(p.EA.Height > 0 || p.EB.Height > 0 || p.EA.Pavement > 0 || p.EA.Verge > 0)) continue;
            var mine = p.Chain == null ? [] : of[(p.Chain.Index, p.Right)].Where(d => Math.Max(p.SA, p.SB) > d.From - Slope && Math.Min(p.SA, p.SB) < d.To + Slope).ToList();
            if (mine.Count == 0) { lines.Add(new(p.A, p.B, p.EA.Height, p.EB.Height, 0, 0)); continue; }
            double lo = Math.Min(p.SA, p.SB), hi = Math.Max(p.SA, p.SB);
            var at = mine.SelectMany(d => new[] { d.From - Slope, d.From, d.To, d.To + Slope }).Where(s => s > lo + 0.02 && s < hi - 0.02)
                .Select(s => (s - p.SA) / (p.SB - p.SA)).Append(0).Append(1).Distinct().Order().ToList();
            double Lower(double t)
            {
                double s = p.SA + (p.SB - p.SA) * t, h = p.EA.Height + (p.EB.Height - p.EA.Height) * t;
                return mine.Max(d => Math.Max(0, h - d.Height) * Math.Clamp(1 - Math.Max(d.From - s, s - d.To) / Slope, 0, 1));
            }
            for (int i = 0; i + 1 < at.Count; i++)
            {
                double H(double t) => p.EA.Height + (p.EB.Height - p.EA.Height) * t;
                lines.Add(new(P2.Lerp(p.A, p.B, at[i]), P2.Lerp(p.A, p.B, at[i + 1]), H(at[i]), H(at[i + 1]), Lower(at[i]), Lower(at[i + 1])));
                if (i > 0) { var q = P2.Lerp(p.A, p.B, at[i]); pins.Add((q - p.Out * 0.05, q + p.Out * (Math.Max(p.EA.Outermost, p.EB.Outermost) + 0.05))); }
            }
        }
        return lines;
    }

    /// <summary>A kerb comes back to its height over this distance.</summary>
    private const double Slope = 1;

    private readonly bool _parapets;

    public Rim(Region road, List<Chain> chains, bool parapets)
    {
        _chains = chains;
        _parapets = parapets;
        var keys = new Grid<P2>(8);
        var lines = new Grid<(Chain Chain, int Segment)>(8);
        foreach (var c in chains)
        {
            foreach (double s in c.Changes().Append(0).Append(c.Length))
                foreach (bool right in new[] { false, true })
                {
                    double h = c.Half(s);
                    P2 p = c.Beside(s, right ? h : -h);
                    keys.Add(p, p, p);
                }
            double widest = c.Sections.Max(s => s.Type.Half) * 1.2 + 0.1;
            for (int i = 0; i + 1 < c.Points.Count; i++)
            {
                P2 a = c.Points[i], b = c.Points[i + 1], m = new(widest, widest);
                lines.Add(new P2(Math.Min(a.X, b.X), Math.Min(a.Z, b.Z)) - m, new P2(Math.Max(a.X, b.X), Math.Max(a.Z, b.Z)) + m, (c, i));
            }
        }
        foreach (var ring in road.Rings)
        {
            var list = new List<Piece>();
            for (int i = 0; i < ring.Count; i++) Cut(ring[i], ring[(i + 1) % ring.Count], keys, list);
            foreach (var p in list) Recognise(p, lines);
            if (list.Count > 2) { _rings.Add(list); Dress(list); }
        }
        foreach (var p in _rings.SelectMany(r => r))
        {
            if (p.Chain != null)
            {
                var key = (p.Chain.Index, p.Right);
                if (!Exposed.TryGetValue(key, out var l)) Exposed[key] = l = [];
                l.Add((Math.Min(p.SA, p.SB), Math.Max(p.SA, p.SB)));
            }
        }
        foreach (var l in Exposed.Values) Join(l);
    }

    private static void Join(List<(double From, double To)> l)
    {
        l.Sort();
        for (int i = 1; i < l.Count;)
            if (l[i].From <= l[i - 1].To + 0.05) { l[i - 1] = (l[i - 1].From, Math.Max(l[i - 1].To, l[i].To)); l.RemoveAt(i); }
            else i++;
    }

    /// <summary>Stretches of a chain where both its edges are free: between its junctions.</summary>
    public List<(double From, double To)> Free(Chain c)
    {
        var result = new List<(double, double)>();
        if (!Exposed.TryGetValue((c.Index, false), out var left) || !Exposed.TryGetValue((c.Index, true), out var right)) return result;
        foreach (var a in left)
            foreach (var b in right)
            {
                double from = Math.Max(a.From, b.From), to = Math.Min(a.To, b.To);
                if (to - from > 0.05) result.Add((from, to));
            }
        result.Sort();
        return result;
    }

    // ---- which road is this?

    private static void Cut(P2 a, P2 b, Grid<P2> keys, List<Piece> to)
    {
        double l = P2.Distance(a, b);
        if (l < 1e-4) return;
        var at = new List<double> { 0, 1 };
        P2 m = new(0.02, 0.02);
        if (l > 0.05)
            foreach (var k in keys.In(new P2(Math.Min(a.X, b.X), Math.Min(a.Z, b.Z)) - m, new P2(Math.Max(a.X, b.X), Math.Max(a.Z, b.Z)) + m))
                if (k.ToSegment(a, b, out double t) < 0.01 && t * l > 0.01 && (1 - t) * l > 0.01) at.Add(t);
        at.Sort();
        P2 last = a;
        for (int i = 1; i < at.Count; i++)
        {
            if (i < at.Count - 1 && (at[i] - at[i - 1]) * l < 0.01) continue;
            P2 p = i == at.Count - 1 ? b : P2.Lerp(a, b, at[i]);
            to.Add(new Piece { A = last, B = p });
            last = p;
        }
    }

    private static void Recognise(Piece p, Grid<(Chain, int)> lines)
    {
        P2 mid = (p.A + p.B) * 0.5;
        double best = 0.012;
        foreach (var (c, i) in lines.In(mid, mid))
        {
            P2 a = c.Points[i], b = c.Points[i + 1], d = (b - a).Unit();
            double s = P2.Dot(mid - a, d), l = c.At[i + 1] - c.At[i], side = P2.Cross(d, mid - a);
            // the straight end of a road that goes on in another piece
            foreach (bool first in new[] { true, false })
            {
                if (first ? i != 0 || !c.CutStart : i != c.Points.Count - 2 || !c.CutEnd) continue;
                double end = first ? 0 : c.Length, h = c.Half(end);
                if (mid.ToSegment(c.Beside(end, -h), c.Beside(end, h), out double t) < 0.01 && t is > 0.001 and < 0.999 && Math.Abs(P2.Dot(p.Along, d)) < 0.5) { p.Chain = null; p.Cut = true; return; }
            }
            // the road lies to the right of the edge, so the edge runs against the chain on its right-hand side
            bool right = side > 0;
            if (Math.Abs(P2.Dot(p.Along, d)) < 0.9 || P2.Dot(p.Along, d) > 0 == right) continue;
            // this piece of line's own piece of edge: shorter than the line inside a bend, longer outside
            double sa = c.At[i], sb = c.At[i + 1], sign = right ? 1 : -1;
            P2 ea = c.Beside(sa, sign * c.Half(sa)), eb = c.Beside(sb, sign * c.Half(sb));
            double off = mid.ToSegment(ea, eb, out _);
            if (off >= best - 1e-6) continue;
            best = off;
            p.Chain = c; p.Right = right;
            p.A.ToSegment(ea, eb, out double ta); p.B.ToSegment(ea, eb, out double tb);
            p.SA = sa + ta * l; p.SB = sa + tb * l;
        }
    }

    // ---- what lies beside it?

    private void Dress(List<Piece> ring)
    {
        foreach (var p in ring)
        {
            if (p.Chain is not { } c) continue;
            // read just inside the piece: at its very end the next section may begin
            double m = (p.SA + p.SB) / 2, a = p.SA + Math.Clamp(m - p.SA, -1e-4, 1e-4), b = p.SB + Math.Clamp(m - p.SB, -1e-4, 1e-4);
            p.EA = c.Edge(a, p.Right); p.EB = c.Edge(b, p.Right);
            p.BikeA = c.Bike(a, p.Right); p.BikeB = c.Bike(b, p.Right);
            var side = c.SectionAt(m).Side(p.Right);
            p.Shoulder = side.ShoulderSurface; p.Pavement = side.PavementSurface;
        }
        int first = ring.FindIndex(p => p.Chain != null || p.Cut), n = ring.Count;
        if (first < 0)
        {
            // an inner edge made of corners only: like the nearest road
            P2 p = ring[0].A;
            var c = _chains.OrderBy(c => Enumerable.Range(0, c.Points.Count - 1).Min(i => p.ToSegment(c.Points[i], c.Points[i + 1], out _))).ThenBy(c => c.Index).First();
            var e = Edging.Of(c.Sections[0].Side(true));
            foreach (var q in ring) { q.EA = q.EB = e; q.Pavement = c.Sections[0].Side(true).PavementSurface; q.Shoulder = c.Sections[0].Side(true).ShoulderSurface; }
            return;
        }
        for (int k = 1; k <= n; k++)
        {
            int i = (first + k) % n;
            if (ring[i].Chain != null || ring[i].Cut) continue;
            int count = 0;
            while (ring[(i + count) % n] is { Chain: null, Cut: false }) count++;
            var before = ring[(i + n - 1) % n]; var after = ring[(i + count) % n];
            double total = Enumerable.Range(0, count).Sum(j => ring[(i + j) % n].Length), done = 0;
            for (int j = 0; j < count; j++)
            {
                var p = ring[(i + j) % n];
                p.EA = Between(before, after, done / total);
                done += p.Length;
                p.EB = Between(before, after, done / total);
                var like = before.EB.Pavement > 0 || (after.EA.Pavement == 0 && before.EB.Shoulder > 0) ? before : after;
                p.Pavement = like.Pavement; p.Shoulder = like.Shoulder;
            }
            k += count - 1;
        }
    }

    /// <summary>The strips on a corner between two roads: what both have runs over from one to the other; what only one has goes round and ends.</summary>
    private static Edging Between(Piece before, Piece after, double t)
    {
        if (before.Cut || after.Cut) return before.Cut ? (after.Cut ? default : after.EA) : before.EB;
        Edging a = before.EB, b = after.EA;
        double Both(double p, double q) => p > 0 && q > 0 ? p + (q - p) * t : 0;
        double Any(double p, double q) => p > 0 && q > 0 ? p + (q - p) * t : Math.Max(p, q);
        bool kerb = a.Kerb > 0 || b.Kerb > 0 || a.Pavement > 0 || b.Pavement > 0;
        double pavement = Any(a.Pavement, b.Pavement), verge = Both(a.Verge, b.Verge);
        return new(kerb ? Both(a.Shoulder, b.Shoulder) : Any(a.Shoulder, b.Shoulder), Any(a.Kerb, b.Kerb), verge, pavement, Any(a.Height, b.Height));
    }

    // ---- laying the strips

    /// <summary>A strip along part of a ring: distance along the ring, and the strip's outer distance there.</summary>
    private sealed class Run
    {
        public List<(double U, double R)> Width = [];
        public Surface Surface;
        public bool Closed, RoundStart, RoundEnd;
        public double From => Width[0].U;
        public double To => Width[^1].U;
        public double At(double u)
        {
            if (u <= From) return Width[0].R;
            int i = Width.FindIndex(w => w.U >= u);
            if (i < 0) return Width[^1].R;
            if (i == 0) return Width[0].R;
            var (u0, r0) = Width[i - 1]; var (u1, r1) = Width[i];
            return u1 - u0 < 1e-9 ? r1 : r0 + (r1 - r0) * (u - u0) / (u1 - u0);
        }
    }

    public enum Layer { Shoulder, Kerb, Verge, Pavement, Parapet }

    private static double Get(Edging e, Layer l) => l switch { Layer.Shoulder => e.Shoulder, Layer.Kerb => e.Kerb, Layer.Verge => e.Verge, Layer.Pavement => e.Pavement, _ => e.Outermost + ParapetWidth };

    public const double ParapetWidth = 0.3;

    /// <summary>The ground each surface of a strip claims, counted from the carriageway's edge (the strips further in are claimed on top of it).</summary>
    public Dictionary<Surface, List<P2[]>> Strips(Layer layer)
    {
        var result = new Dictionary<Surface, List<P2[]>>();
        if (layer == Layer.Parapet && !_parapets) return result;
        foreach (var ring in _rings)
        {
            var at = new double[ring.Count + 1];
            for (int i = 0; i < ring.Count; i++) at[i + 1] = at[i] + ring[i].Length;
            foreach (var run in Runs(ring, at, layer))
            {
                if (!result.TryGetValue(run.Surface, out var pieces)) result[run.Surface] = pieces = [];
                Lay(ring, at, run, pieces, +1);
            }
        }
        return result;
    }

    private static List<Run> Runs(List<Piece> ring, double[] at, Layer layer)
    {
        int n = ring.Count;
        double total = at[n];
        Surface SurfaceOf(Piece p) => layer == Layer.Shoulder ? p.Shoulder : layer == Layer.Pavement ? p.Pavement : Surface.Grass;
        bool Has(int i) => !ring[i % n].Cut && Get(ring[i % n].EA, layer) > 0 && Get(ring[i % n].EB, layer) > 0;
        bool Joined(int i) => Has(i) && Has(i + 1) && SurfaceOf(ring[i % n]) == SurfaceOf(ring[(i + 1) % n]); // piece i goes on into i+1
        var runs = new List<Run>();
        int start = Enumerable.Range(0, n).Where(i => Has(i) && !Joined(i + n - 1)).DefaultIfEmpty(-1).First();
        if (start < 0)
        {
            if (!Has(0)) return runs;
            var all = new Run { Closed = true, Surface = SurfaceOf(ring[0]) };
            for (int i = 0; i < n; i++) { all.Width.Add((at[i], Get(ring[i].EA, layer))); all.Width.Add((at[i + 1], Get(ring[i].EB, layer))); }
            Smooth(all);
            runs.Add(all);
            return runs;
        }
        for (int k = start; k < start + n;)
        {
            if (!Has(k)) { k++; continue; }
            var run = new Run { Surface = SurfaceOf(ring[k % n]) };
            int first = k;
            while (true)
            {
                double turn = k >= n ? total : 0;
                run.Width.Add((at[k % n] + turn, Get(ring[k % n].EA, layer)));
                run.Width.Add((at[k % n + 1] + turn, Get(ring[k % n].EB, layer)));
                if (k + 1 >= start + n || !Joined(k)) break;
                k++;
            }
            k++;
            Smooth(run);
            // how it ends: flush against a strip about as wide that follows, round otherwise
            if (layer is not (Layer.Kerb or Layer.Parapet))
            {
                var before = ring[(first + n - 1) % n]; var after = ring[k % n];
                End(run, before.Cut, before.EB.Outermost, true);
                End(run, after.Cut, after.EA.Outermost, false);
            }
            runs.Add(run);
        }
        return runs;

        void End(Run run, bool cut, double next, bool atStart)
        {
            double r = atStart ? run.Width[0].R : run.Width[^1].R;
            if (cut || next >= r * 0.8) return;
            if (atStart) run.RoundStart = true; else run.RoundEnd = true;
            if (layer == Layer.Shoulder) return;
            // end a little earlier, so that the rounding stays beside the kerb
            double take = Math.Min(r, 0.4 * (run.To - run.From));
            double from = run.From + (atStart ? take : 0), to = run.To - (atStart ? 0 : take);
            double rf = run.At(from), rt = run.At(to);
            run.Width = [(from, rf), .. run.Width.Where(w => w.U > from && w.U < to), (to, rt)];
        }
    }

    /// <summary>Where the width jumps (two roads side by side with different pavements), makes it a ramp.</summary>
    private static void Smooth(Run run)
    {
        for (int i = 0; i + 1 < run.Width.Count; i++)
        {
            var (u, r) = run.Width[i]; var (v, q) = run.Width[i + 1];
            double step = Math.Abs(r - q);
            if (v - u > 1e-6 || step < 0.02) continue;
            double w = Math.Min(step * 1.5, Math.Min(u - run.From, run.To - u) * 0.9);
            if (w < 0.1) continue;
            double a = run.At(u - w), b = run.At(u + w);
            run.Width.RemoveAll(x => x.U > u - w && x.U < u + w);
            int at = run.Width.FindIndex(x => x.U >= u + w);
            run.Width.InsertRange(at, [(u - w, a), (u + w, b)]);
            i = at;
        }
    }

    /// <summary>Turns a run into pieces: a strip beside the edge, outwards (+1) or inwards (-1).</summary>
    private static void Lay(List<Piece> ring, double[] at, Run run, List<P2[]> to, int side)
    {
        int n = ring.Count;
        double total = at[n];
        P2 SideOf(Piece p) => p.Out * side;
        // the spots along the run: every corner of the ring and every change of width
        var spots = new List<(P2 P, double U, int Piece)>();
        int i = 0;
        double wrap = 0;
        while (at[i + 1] + wrap <= run.From + 1e-7) { i++; if (i == n) { i = 0; wrap += total; } }
        double u = run.From;
        while (true)
        {
            double end = Math.Min(at[i + 1] + wrap, run.To);
            var cuts = new List<double> { u };
            foreach (var w in run.Width) if (w.U > cuts[^1] + 0.005 && w.U < end - 0.005) cuts.Add(w.U);
            foreach (double c in cuts) spots.Add((P2.Lerp(ring[i].A, ring[i].B, (c - wrap - at[i]) / (at[i + 1] - at[i])), c, i));
            u = end;
            if (u >= run.To - 1e-7) { spots.Add((P2.Lerp(ring[i].A, ring[i].B, (u - wrap - at[i]) / (at[i + 1] - at[i])), u, i)); break; }
            if (++i == n) { i = 0; wrap += total; }
        }
        const double gentle = 0.4; // radians: up to here neighbours share a slanted edge, beyond it a fan fills the gap
        var ribbon = new Shapes.Ribbon(to);
        for (int k = 0; k + 1 < spots.Count; k++)
        {
            var p = ring[spots[k].Piece];
            P2 m = SideOf(p), a = spots[k].P, b = spots[k + 1].P;
            P2 ma = m, mb = m;
            Piece? prev = k > 0 ? ring[spots[k - 1].Piece] : run.Closed ? ring[(spots[0].Piece + n - 1) % n] : null;
            Piece? next = k + 2 < spots.Count ? ring[spots[k + 1].Piece] : run.Closed ? ring[spots[0].Piece] : null;
            if (prev != null && prev != p && Math.Abs(Angle(prev.Along, p.Along)) < gentle) ma = Slant(prev, p);
            if (next != null && next != p)
            {
                double turn = Angle(p.Along, next.Along);
                if (Math.Abs(turn) < gentle) mb = Slant(p, next);
                else if (turn * side > 0) Shapes.AddFan(to, b, m, turn, run.At(spots[k + 1].U)); // the ring bends away from the strip
            }
            // at a cut the strip ends on the cut's own line
            if (k == 0 && !run.Closed && ring[(spots[0].Piece + n - 1) % n] is { Cut: true } c0 && P2.Distance(a, p.A) < 0.01) ma = Flush(c0.Along, m);
            if (k + 2 == spots.Count && !run.Closed && ring[(spots[k].Piece + 1) % n] is { Cut: true } c1 && P2.Distance(b, p.B) < 0.01) mb = Flush(c1.Along, m);
            // pieces reach a little over the edge, under the claim on the other side of it
            ribbon.Add(a - ma * 0.05, a + ma * run.At(spots[k].U), b - mb * 0.05, b + mb * run.At(spots[k + 1].U));
        }
        ribbon.Flush();
        if (run.RoundStart) Round(spots[0].P, spots[0].Piece, run.Width[0].R, true);
        if (run.RoundEnd) Round(spots[^1].P, spots[^1].Piece, run.Width[^1].R, false);

        static P2 Flush(P2 cut, P2 m)
        {
            double dot = P2.Dot(cut, m);
            return cut * (1 / (Math.Abs(dot) < 0.5 ? Math.CopySign(0.5, dot) : dot));
        }
        P2 Slant(Piece a, Piece b)
        {
            P2 s = -Chain.Mitre(a.Along, b.Along);
            return s * side;
        }
        void Round(P2 p, int piece, double r, bool start)
        {
            // a quarter disc, or more when the edge turns away just there
            P2 m = SideOf(ring[piece]);
            double turn = start ? -Math.PI / 2 : Math.PI / 2;
            int other = start ? (piece + n - 1) % n : (piece + 1) % n;
            bool atEnd = P2.Distance(p, start ? ring[piece].A : ring[piece].B) < 0.01;
            if (atEnd)
            {
                double bend = start ? Angle(ring[other].Along, ring[piece].Along) : Angle(ring[piece].Along, ring[other].Along);
                if (bend > 0) turn += start ? -bend : bend;
            }
            Shapes.AddFan(to, p, m, turn * side, r);
        }
    }

    /// <summary>The turn from one direction to another, positive to the right.</summary>
    private static double Angle(P2 a, P2 b) => Math.Atan2(P2.Cross(a, b), P2.Dot(a, b));

    /// <summary>For each chain and side, where the bike lane has its full width. Known after <see cref="BikeLanes"/>.</summary>
    public Dictionary<(int Chain, bool Right), List<(double From, double To)>> FullBikeLanes { get; } = [];

    private void Note(List<Piece> ring, double[] at, double from, double to)
    {
        int n = ring.Count;
        for (int turn = 0; turn < 2; turn++)
            for (int i = 0; i < n; i++)
            {
                double a = at[i] + turn * at[n], b = at[i + 1] + turn * at[n], u = Math.Max(a, from), v = Math.Min(b, to);
                var p = ring[i];
                if (v - u < 1e-6 || p.Chain == null) continue;
                double s = p.SA + (p.SB - p.SA) * (u - a) / (b - a), t = p.SA + (p.SB - p.SA) * (v - a) / (b - a);
                var key = (p.Chain.Index, p.Right);
                if (!FullBikeLanes.TryGetValue(key, out var l)) FullBikeLanes[key] = l = [];
                l.Add((Math.Min(s, t), Math.Max(s, t)));
            }
    }

    /// <summary>Bike lanes: strips inside the edge that narrow to a point where they end (D8).</summary>
    public List<P2[]> BikeLanes()
    {
        var to = new List<P2[]>();
        foreach (var ring in _rings)
        {
            int n = ring.Count;
            var at = new double[n + 1];
            for (int i = 0; i < n; i++) at[i + 1] = at[i] + ring[i].Length;
            bool Has(int i) => ring[i % n].BikeA > 0 && ring[i % n].BikeB > 0;
            int start = Enumerable.Range(0, n).Where(i => Has(i) && !Has(i + n - 1)).DefaultIfEmpty(-1).First();
            if (start < 0)
            {
                if (!Has(0)) continue;
                var all = new Run { Closed = true };
                for (int i = 0; i < n; i++) { all.Width.Add((at[i], ring[i].BikeA)); all.Width.Add((at[i + 1], ring[i].BikeB)); }
                Smooth(all);
                Lay(ring, at, all, to, -1);
                Note(ring, at, 0, at[n]);
                continue;
            }
            for (int k = start; k < start + n;)
            {
                if (!Has(k)) { k++; continue; }
                var run = new Run();
                bool cutBefore = ring[(k + n - 1) % n].Cut;
                for (; k < start + n && Has(k); k++)
                {
                    double turn = k >= n ? at[n] : 0;
                    run.Width.Add((at[k % n] + turn, ring[k % n].BikeA));
                    run.Width.Add((at[k % n + 1] + turn, ring[k % n].BikeB));
                }
                bool cutAfter = ring[k % n].Cut;
                Smooth(run);
                double a = run.Width[0].R * 3, b = run.Width[^1].R * 3;
                if (run.To - run.From < (cutBefore ? 0 : a) + (cutAfter ? 0 : b) + 3) continue;
                if (!cutBefore) Taper(run, a, true);
                if (!cutAfter) Taper(run, b, false);
                Lay(ring, at, run, to, -1);
                Note(ring, at, run.From + (cutBefore ? 0 : a), run.To - (cutAfter ? 0 : b));
            }
        }
        foreach (var l in FullBikeLanes.Values) Join(l);
        return to;

        static void Taper(Run run, double length, bool atStart)
        {
            if (atStart)
            {
                double u = run.From, r = run.At(u + length);
                run.Width = [(u, -0.04), (u + length, r), .. run.Width.Where(w => w.U > u + length)];
            }
            else
            {
                double u = run.To, r = run.At(u - length);
                run.Width = [.. run.Width.Where(w => w.U < u - length), (u - length, r), (u, -0.04)];
            }
        }
    }
}

/// <summary>A piece of kerb: its height at both ends, and how much lower it is there.</summary>
internal readonly record struct KerbLine(P2 A, P2 B, double HA, double HB, double LowerA, double LowerB);

/// <summary>A stretch of kerb that is lowered to a height.</summary>
internal sealed record Drop(Chain Chain, bool Right, double From, double To, double Height);

/// <summary>Things with a box, found by place.</summary>
internal sealed class Grid<T>(double cell)
{
    private readonly Dictionary<(int, int), List<int>> _cells = [];
    private readonly List<(T Item, P2 Min, P2 Max)> _items = [];

    private int Of(double v) => (int)Math.Floor(v / cell);

    public void Add(P2 min, P2 max, T item)
    {
        int i = _items.Count;
        _items.Add((item, min, max));
        for (int x = Of(min.X); x <= Of(max.X); x++)
            for (int z = Of(min.Z); z <= Of(max.Z); z++)
                if (_cells.TryGetValue((x, z), out var l)) l.Add(i); else _cells[(x, z)] = [i];
    }

    /// <summary>Everything whose box touches this one, each thing once, in a fixed order. Several threads may ask at once.</summary>
    public List<T> In(P2 min, P2 max)
    {
        var result = new List<T>();
        int x0 = Of(min.X), x1 = Of(max.X), z0 = Of(min.Z), z1 = Of(max.Z);
        var seen = x0 == x1 && z0 == z1 ? null : new HashSet<int>();
        for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
                if (_cells.TryGetValue((x, z), out var l))
                    foreach (int i in l)
                    {
                        if (seen != null && !seen.Add(i)) continue;
                        var (item, a, b) = _items[i];
                        if (a.X <= max.X && b.X >= min.X && a.Z <= max.Z && b.Z >= min.Z) result.Add(item);
                    }
        return result;
    }
}
