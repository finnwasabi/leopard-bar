namespace LeopardBar.Core.Panel;

/// <summary>
/// A wire-ready image frame. Pooled buffers avoid a large-object-heap allocation per frame (300 KB at 60 fps would
/// otherwise force frequent gen 2 collections). The session owns a submitted buffer and returns it to its pool once
/// it was written and superseded, or replaced before it was written.
/// </summary>
public sealed class FrameBuffer
{
    internal FrameBuffer(byte[] data, int length, FramePool? pool)
    {
        Data = data;
        Length = length;
        Pool = pool;
    }

    public byte[] Data { get; }

    public int Length { get; set; }

    internal FramePool? Pool { get; }

    public ReadOnlySpan<byte> Span => Data.AsSpan(0, Length);

    public Span<byte> Writable => Data.AsSpan(0, Length);

    /// <summary>Wraps an array that is not pooled (tests, one-off frames).</summary>
    public static FrameBuffer FromArray(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new FrameBuffer(data, data.Length, null);
    }
}

/// <summary>A small thread-safe pool of frame buffers. Capacity grows to the largest frame requested.</summary>
public sealed class FramePool
{
    private readonly Stack<FrameBuffer> _free = new();
    private readonly object _gate = new();
    private int _created;

    public int Created => Volatile.Read(ref _created);

    public FrameBuffer Rent(int length)
    {
        lock (_gate)
        {
            while (_free.Count > 0)
            {
                FrameBuffer b = _free.Pop();
                if (b.Data.Length >= length)
                {
                    b.Length = length;
                    return b;
                }
            }
        }

        Interlocked.Increment(ref _created);

        // Round up to 64 KB so slowly growing frames do not keep allocating.
        int capacity = (length + 0xFFFF) & ~0xFFFF;
        return new FrameBuffer(new byte[capacity], length, this);
    }

    internal void Return(FrameBuffer buffer)
    {
        lock (_gate)
        {
            if (_free.Count < 8)
            {
                _free.Push(buffer);
            }
        }
    }
}
