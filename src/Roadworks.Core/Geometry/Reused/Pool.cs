using System.Collections.Concurrent;

namespace Roadworks.Geometry.Reused;

/// <summary>
/// Things with memory worth keeping, for any thread to borrow. The one given back last goes out first, so that a few get
/// large and not all of them; what is more than <paramref name="most"/> is forgotten.
/// </summary>
internal sealed class Pool<T>(Func<T> make, int most) where T : class
{
    private readonly ConcurrentStack<T> _free = new();

    public T Borrow() => _free.TryPop(out var t) ? t : make();
    public void Forget() => _free.Clear();
    public void Return(T t) { if (_free.Count < most) _free.Push(t); }
}
