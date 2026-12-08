using Avalonia.Media.Imaging;

namespace BiliExtractor.Desktop.Services;

public sealed class ThumbnailImageCache : IDisposable
{
    public const int MaxEntries = 64;

    public static ThumbnailImageCache Shared { get; } = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _lru = new();
    private readonly List<WeakReference<Bitmap>> _known = new();
    private bool _disposed;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public Bitmap? Get(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            if (_entries.TryGetValue(path, out var existing))
            {
                Touch(existing);
                return existing.Bitmap;
            }
        }

        if (!File.Exists(path))
        {
            return null;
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

        lock (_gate)
        {
            if (_disposed)
            {
                bitmap.Dispose();
                return null;
            }

            if (_entries.TryGetValue(path, out var existing))
            {
                bitmap.Dispose();
                Touch(existing);
                return existing.Bitmap;
            }

            var node = _lru.AddFirst(path);
            _entries[path] = new CacheEntry(bitmap, node);
            _known.Add(new WeakReference<Bitmap>(bitmap));
            TrimKnown();
            TrimToCapacity();
            return bitmap;
        }
    }

    public void Release(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        lock (_gate)
        {
            Remove(path);
        }
    }

    public void Release(IEnumerable<string?> paths)
    {
        lock (_gate)
        {
            foreach (var path in paths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    Remove(path);
                }
            }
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

            // 只移出强引用缓存，不立即 Dispose：Image 控件可能仍引用该 Bitmap。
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
        List<WeakReference<Bitmap>> toDispose;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            toDispose = new List<WeakReference<Bitmap>>(_known);
            _entries.Clear();
            _lru.Clear();
            _known.Clear();
        }

        foreach (var reference in toDispose)
        {
            if (reference.TryGetTarget(out var bitmap))
            {
                bitmap.Dispose();
            }
        }
    }

    private sealed class CacheEntry
    {
        public CacheEntry(Bitmap bitmap, LinkedListNode<string> node)
        {
            Bitmap = bitmap;
            Node = node;
        }

        public Bitmap Bitmap { get; }

        public LinkedListNode<string> Node { get; }
    }
}