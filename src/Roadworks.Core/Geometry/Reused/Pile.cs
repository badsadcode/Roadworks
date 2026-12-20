namespace Roadworks.Geometry.Reused;

/// <summary>A list whose memory is used again: emptying it keeps its array, so the next job finds it ready.</summary>
internal sealed class Pile<T>
{
    private T[] _items = new T[16];

    public int Count { get; private set; }
    public ref T this[int i] => ref _items[i];
    public Span<T> Span => _items.AsSpan(0, Count);

    public int Add(in T item)
    {
        if (Count == _items.Length) Array.Resize(ref _items, Count * 2);
        _items[Count] = item;
        return Count++;
    }

    public void Clear() => Count = 0;
    /// <summary>Forgets everything from this place on.</summary>
    public void Cut(int count) => Count = count;

    /// <summary>Makes it this long, with the same thing everywhere.</summary>
    public void Fill(int count, T item)
    {
        if (count > _items.Length) _items = new T[Math.Max(count, _items.Length * 2)];
        Count = count;
        Span.Fill(item);
    }
}

/// <summary>Finds numbers by the spot they belong to. The caller compares; this only says which ones are worth comparing.</summary>
internal sealed class SpotTable
{
    private readonly Pile<int> _first = new(), _next = new();
    private int _mask;

    /// <summary>Empties it and makes room for about this many.</summary>
    public void Start(int expected)
    {
        int size = 16;
        while (size < expected * 2) size *= 2;
        _first.Fill(size, -1);
        _next.Clear();
        _mask = size - 1;
    }

    public static int Hash(double x, double z)
    {
        // minus zero is zero
        ulong h = (ulong)BitConverter.DoubleToInt64Bits(x + 0.0) * 0x9E3779B97F4A7C15UL ^ (ulong)BitConverter.DoubleToInt64Bits(z + 0.0) * 0xC2B2AE3D27D4EB4FUL;
        h ^= h >> 29;
        h *= 0xBF58476D1CE4E5B9UL;
        return (int)(h >> 32);
    }

    public int First(int hash) => _first[hash & _mask];
    public int Next(int i) => _next[i];

    /// <summary>Adds the next number: the first call is 0, then 1, and so on.</summary>
    public void Add(int hash)
    {
        ref int first = ref _first[hash & _mask];
        int i = _next.Add(first);
        first = i;
    }
}
