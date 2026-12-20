using System.Runtime.InteropServices;
using Roadworks.Geometry;

namespace Roadworks.Planning;

/// <summary>A cell's two numbers as one, mixed so that a dictionary finds it quickly. No two cells have the same.</summary>
internal static class CellKey
{
    public static long Of(long x, long z) => (x << 32 | (uint)z) * -7046029254386353131;
}

/// <summary>Things with a box, found by place. Asking makes no garbage, and several threads may ask at once.</summary>
internal sealed class Grid<T>(double cell)
{
    private readonly record struct Entry(int Item, int Next);
    private readonly Dictionary<long, (int First, int Last)> _cells = [];
    private readonly List<Entry> _entries = [];
    private readonly List<(T Item, P2 Min, P2 Max)> _items = [];

    private int Of(double v) => (int)Math.Floor(v / cell);

    public void Add(P2 min, P2 max, T item)
    {
        int i = _items.Count;
        _items.Add((item, min, max));
        for (int x = Of(min.X); x <= Of(max.X); x++)
            for (int z = Of(min.Z); z <= Of(max.Z); z++)
            {
                ref var ends = ref CollectionsMarshal.GetValueRefOrAddDefault(_cells, CellKey.Of(x, z), out bool known);
                if (known) _entries[ends.Last] = _entries[ends.Last] with { Next = _entries.Count };
                ends = (known ? ends.First : _entries.Count, _entries.Count);
                _entries.Add(new(i, -1));
            }
    }

    /// <summary>Everything whose box touches this one, each thing once, in a fixed order.</summary>
    public Found In(P2 min, P2 max) => new(this, min, max);

    public struct Found
    {
        private readonly Grid<T> _grid;
        private readonly P2 _min, _max;
        private readonly int _x0, _z0, _x1, _z1;
        private int _x, _z, _entry;

        internal Found(Grid<T> grid, P2 min, P2 max)
        {
            (_grid, _min, _max) = (grid, min, max);
            (_x0, _z0, _x1, _z1) = (grid.Of(min.X), grid.Of(min.Z), grid.Of(max.X), grid.Of(max.Z));
            (_x, _z, _entry) = (_x0, _z0 - 1, -1);
            Current = default!;
        }

        public readonly Found GetEnumerator() => this;
        public T Current { get; private set; }

        public bool MoveNext()
        {
            while (true)
            {
                while (_entry >= 0)
                {
                    var (i, next) = _grid._entries[_entry];
                    _entry = next;
                    var (item, a, b) = _grid._items[i];
                    // something in several cells counts in the first of those asked about
                    if (_x != Math.Max(_x0, _grid.Of(a.X)) || _z != Math.Max(_z0, _grid.Of(a.Z))) continue;
                    if (!(a.X <= _max.X && b.X >= _min.X && a.Z <= _max.Z && b.Z >= _min.Z)) continue;
                    Current = item;
                    return true;
                }
                if (_z < _z1) _z++;
                else if (_x < _x1) { _x++; _z = _z0; }
                else return false;
                _entry = _grid._cells.TryGetValue(CellKey.Of(_x, _z), out var ends) ? ends.First : -1;
            }
        }

        public readonly List<T> ToList()
        {
            var list = new List<T>();
            foreach (var item in this) list.Add(item);
            return list;
        }
    }
}

/// <summary>Finds vertices near a spot or along a line. Asking makes no garbage.</summary>
internal sealed class PointGrid(List<Mm> points, long cell)
{
    private readonly Dictionary<long, (int First, int Last)> _cells = [];
    /// <summary>For every vertex the next one in its cell; a vertex can be in the grid once.</summary>
    private readonly List<int> _next = [];

    private static long Floor(long v, long c) => v >= 0 ? v / c : -((-v + c - 1) / c);
    private long CellOf(int i) => CellKey.Of(Floor(points[i].X, cell), Floor(points[i].Z, cell));

    /// <summary>Empties it, to be used again.</summary>
    public void Clear() { _cells.Clear(); _next.Clear(); }

    public void Add(int i)
    {
        while (_next.Count <= i) _next.Add(-1);
        _next[i] = -1;
        ref var ends = ref CollectionsMarshal.GetValueRefOrAddDefault(_cells, CellOf(i), out bool known);
        if (known && ends.First >= 0) { _next[ends.Last] = i; ends.Last = i; } else ends = (i, i);
    }

    public void Remove(int i)
    {
        ref var ends = ref CollectionsMarshal.GetValueRefOrNullRef(_cells, CellOf(i));
        if (ends.First == i) { ends.First = _next[i]; return; }
        int before = ends.First;
        while (_next[before] != i) before = _next[before];
        _next[before] = _next[i];
        if (ends.Last == i) ends.Last = before;
    }

    private int First(long x, long z) => _cells.TryGetValue(CellKey.Of(x, z), out var ends) ? ends.First : -1;

    /// <summary>The nearest vertex closer than <paramref name="reach"/>, or -1.</summary>
    public int Nearest(Mm p, long reach)
    {
        int best = -1;
        long bestD = reach * reach;
        for (long x = Floor(p.X - reach, cell); x <= Floor(p.X + reach, cell); x++)
            for (long z = Floor(p.Z - reach, cell); z <= Floor(p.Z + reach, cell); z++)
                for (int i = First(x, z); i >= 0; i = _next[i])
                {
                    long dx = points[i].X - p.X, dz = points[i].Z - p.Z, d = dx * dx + dz * dz;
                    if (d < bestD || (d == bestD && best >= 0 && i < best)) { best = i; bestD = d; }
                }
        return best;
    }

    /// <summary>Vertices beside the line from a to b, closer than <paramref name="reach"/>.</summary>
    public void Along(Mm a, Mm b, long reach, List<int> found)
    {
        found.Clear();
        double dx = b.X - a.X, dz = b.Z - a.Z, l2 = dx * dx + dz * dz;
        if (l2 == 0) return;
        foreach (var (x, z) in Cells(a, b, reach, cell))
            for (int i = First(x, z); i >= 0; i = _next[i])
            {
                double px = points[i].X - a.X, pz = points[i].Z - a.Z, t = px * dx + pz * dz;
                if (t <= 0 || t >= l2) continue;
                double c = px * dz - pz * dx;
                if (c * c < (double)reach * reach * l2) found.Add(i);
            }
    }

    /// <summary>Vertices in the cells a box touches.</summary>
    public void In(Mm min, Mm max, List<int> found)
    {
        found.Clear();
        for (long x = Floor(min.X, cell); x <= Floor(max.X, cell); x++)
            for (long z = Floor(min.Z, cell); z <= Floor(max.Z, cell); z++)
                for (int i = First(x, z); i >= 0; i = _next[i]) found.Add(i);
    }

    /// <summary>The cells a line passes through, with some room on both sides.</summary>
    public static LineCells Cells(Mm a, Mm b, long room, long cell) => a.X > b.X ? new(b, a, room, cell) : new(a, b, room, cell);

    public struct LineCells
    {
        private readonly Mm _a, _b;
        private readonly long _room, _cell, _x1;
        private readonly double _slope;
        private long _x, _z, _z1;

        internal LineCells(Mm a, Mm b, long room, long cell)
        {
            (_a, _b, _room, _cell) = (a, b, room, cell);
            _slope = b.X == a.X ? 0 : (double)(b.Z - a.Z) / (b.X - a.X);
            (_x, _x1) = (Floor(a.X - room, cell) - 1, Floor(b.X + room, cell));
            (_z, _z1) = (0, -1);
        }

        public readonly LineCells GetEnumerator() => this;
        public readonly (long X, long Z) Current => (_x, _z);

        public bool MoveNext()
        {
            if (_z < _z1) { _z++; return true; }
            if (_x == _x1) return false;
            _x++;
            double from = Math.Max(_a.X, _x * _cell - _room), to = Math.Min(_b.X, (_x + 1) * _cell + _room);
            double z0, z1;
            if (_b.X == _a.X) { z0 = Math.Min(_a.Z, _b.Z); z1 = Math.Max(_a.Z, _b.Z); }
            else
            {
                // the first and last column may lie beside the line's end: take the end itself
                from = Math.Min(from, _b.X); to = Math.Max(to, _a.X);
                double p = _a.Z + (from - _a.X) * _slope, q = _a.Z + (to - _a.X) * _slope;
                z0 = Math.Min(p, q); z1 = Math.Max(p, q);
            }
            _z = Floor((long)Math.Floor(z0) - _room, _cell);
            _z1 = Floor((long)Math.Ceiling(z1) + _room, _cell);
            return true;
        }
    }
}
