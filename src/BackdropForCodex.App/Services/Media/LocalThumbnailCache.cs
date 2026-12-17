namespace BackdropForCodex.App.Services.Media;

/// <summary>Small LRU for validated local previews. The caller synchronizes cache operations.</summary>
internal sealed class LocalThumbnailCache<TEntry>(int capacity) where TEntry : class
{
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> _order = [];

    public void Clear()
    {
        _entries.Clear();
        _order.Clear();
    }

    public TEntry? Get(string path)
    {
        if (!_entries.TryGetValue(path, out var node))
        {
            return null;
        }

        _order.Remove(node);
        _order.AddFirst(node);
        return node.Value.Value;
    }

    public void Set(string path, TEntry value)
    {
        if (_entries.Remove(path, out var previous))
        {
            _order.Remove(previous);
        }

        var node = _order.AddFirst(new Entry(path, value));
        _entries.Add(path, node);
        if (_entries.Count > capacity && _order.Last is { } oldest)
        {
            _order.RemoveLast();
            _entries.Remove(oldest.Value.Path);
        }
    }

    private sealed record Entry(string Path, TEntry Value);
}
