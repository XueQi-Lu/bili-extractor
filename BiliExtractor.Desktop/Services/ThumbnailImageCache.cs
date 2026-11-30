using Avalonia.Media.Imaging;

namespace BiliExtractor.Desktop.Services;

public sealed class ThumbnailImageCache : IDisposable
{
    public const int MaxEntries = 64;

    public static ThumbnailImageCache Shared { get; } = new();

    private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _lru = new();
    private readonly List<WeakReference<Bitmap>> _known = new();
    private bool _disposed;

    public int Count => _entries.Count;

    public Bitmap? Get(string path)
    {
        if (_disposed || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        if (_entries.TryGetValue(path, out var existing))
        {
            if (existing.Reference.TryGetTarget(out var cached))
            {
                Touch(existing);
                return cached;
            }

            Remove(path);
        }

        Bitmap bitmap;
        try
        {
            bitmap = new Bitmap(path);
        }
        catch (Exception)
        {
            return null;
        }

        var node = _lru.AddFirst(path);
        _entries[path] = new CacheEntry(new WeakReference<Bitmap>(bitmap), node);
        _known.Add(new WeakReference<Bitmap>(bitmap));
        TrimKnown();
        TrimToCapacity();
        return bitmap;
    }

    public void Release(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            Remove(path);
        }
    }

    public void Release(IEnumerable<string?> paths)
    {
        foreach (var path in paths)
        {
            Release(path);
        }
    }

    private void TrimToCapacity()
    {
        while (_entries.Count > MaxEntries)
        {
            var oldest = _lru.Last;
            if (oldest is null)
            {
                break;
            }

            // 只移出缓存，不立即 Dispose：Image 控件可能仍引用该 Bitmap。
            Remove(oldest.Value);
        }
    }

    private void Touch(CacheEntry entry)
    {
        _lru.Remove(entry.Node);
        _lru.AddFirst(entry.Node);
    }

    private void Remove(string path)
    {
        if (_entries.Remove(path, out var entry))
        {
            _lru.Remove(entry.Node);
        }
    }

    private void TrimKnown()
    {
        _known.RemoveAll(reference => !reference.TryGetTarget(out _));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (var reference in _known)
        {
            if (reference.TryGetTarget(out var bitmap))
            {
                bitmap.Dispose();
            }
        }

        _entries.Clear();
        _lru.Clear();
        _known.Clear();
    }

    private sealed class CacheEntry
    {
        public CacheEntry(WeakReference<Bitmap> reference, LinkedListNode<string> node)
        {
            Reference = reference;
            Node = node;
        }

        public WeakReference<Bitmap> Reference { get; }

        public LinkedListNode<string> Node { get; }
    }
}