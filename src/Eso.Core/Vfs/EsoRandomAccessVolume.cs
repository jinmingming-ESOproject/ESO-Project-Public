using Eso.Core.Crypto;
using Eso.Core.Format;

namespace Eso.Core.Vfs;

/// <summary>
/// 按需解密的只读卷视图。它持有一个 <see cref="EsoContainer"/> 和已解锁的 DEK，
/// 只在实际读取某个偏移时解密对应的 64KB 块，不会把整个 ISO 解密到磁盘。
/// </summary>
public sealed class EsoRandomAccessVolume : IDisposable
{
    private const int CacheChunks = 64; // 64 * 64KB = 4MB

    private readonly EsoContainer _container;
    private readonly byte[] _dek;
    private readonly Dictionary<int, byte[]> _cache = new();
    private readonly Queue<int> _cacheOrder = new();
    private bool _disposed;

    private EsoRandomAccessVolume(EsoContainer container, EsoUnlockedKey unlocked)
    {
        _container = container;
        _dek = unlocked.Dek;
        Role = unlocked.Role;
    }

    public string FilePath => _container.FilePath;
    public long Length => _container.PlainLength;
    public EsoKeyRole Role { get; }
    public byte[]? UiManifest => _container.UiManifest;

    public static EsoRandomAccessVolume Open(string esoPath, string key)
    {
        var container = EsoContainer.Open(esoPath);
        try
        {
            var unlocked = EsoCrypto.Unlock(container.Header, key);
            container.VerifySample(unlocked.Dek);
            return new EsoRandomAccessVolume(container, unlocked);
        }
        catch
        {
            container.Dispose();
            throw;
        }
    }

    /// <summary>读取明文 ISO 的任意区间；offset 相对 ISO 起始。</summary>
    public int ReadInto(long offset, Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (offset >= Length || destination.Length == 0) return 0;

        lock (_cache)
        {
            long position = offset;
            int copied = 0;
            int chunkSize = (int)_container.Header.ChunkSize;
            while (copied < destination.Length && position < Length)
            {
                int chunkIndex = (int)(position / chunkSize);
                int inChunk = (int)(position % chunkSize);
                var chunk = GetChunk(chunkIndex);
                int take = Math.Min(chunk.Length - inChunk, destination.Length - copied);
                if (take <= 0) break;
                chunk.AsSpan(inChunk, take).CopyTo(destination[copied..]);
                position += take;
                copied += take;
            }
            return copied;
        }
    }

    public byte[] ReadBytes(long offset, int length)
    {
        if (length <= 0) return [];
        var buffer = new byte[length];
        int read = ReadInto(offset, buffer);
        if (read != length) Array.Resize(ref buffer, read);
        return buffer;
    }

    private byte[] GetChunk(int index)
    {
        if (_cache.TryGetValue(index, out var cached)) return cached;
        var chunk = _container.ReadChunk(index, _dek);
        _cache[index] = chunk;
        _cacheOrder.Enqueue(index);
        if (_cacheOrder.Count > CacheChunks)
        {
            var old = _cacheOrder.Dequeue();
            if (!_cacheOrder.Contains(old)) _cache.Remove(old);
        }
        return chunk;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_cache)
        {
            _cache.Clear();
            _cacheOrder.Clear();
        }
        _container.Dispose();
    }
}
