using System.Security.Cryptography;
using TeeForge.Broadcasting;
using TeeForge.Hashing;

namespace Xur.IO;

public sealed class SourceReadException(string message, Exception inner) : IOException(message, inner);

public sealed record TransferReceipt(long Bytes, string Sha256);

/// <summary>Bounded transfers that leave caller streams open.</summary>
public static class StreamTransfer
{
    /// <summary>Copy exactly the expected byte count without computing a digest.</summary>
    public static async Task CopyExactly(Stream source, Stream destination, long length, CancellationToken cancellationToken,
        Action<long>? progress = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        using var bounded = new BoundedReadStream(source, length, null, progress);
        await bounded.CopyToAsync(destination, cancellationToken);
        if (bounded.BytesRead != length) throw new EndOfStreamException("The source ended before the expected length.");
    }

    public static async Task<TransferReceipt> Copy(Stream source, Stream destination, long limit,
        TimeSpan? idleTimeout = null, CancellationToken cancellationToken = default, uint? expectedCrc32 = null,
        Action<long>? progress = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        using var bounded = new BoundedReadStream(source, limit, idleTimeout, progress);
        TeeHashResults hashes;
        try
        {
            TeeHashAlgorithm[] algorithms = expectedCrc32.HasValue ? [TeeHashAlgorithm.SHA256, TeeHashAlgorithm.Crc32] : [TeeHashAlgorithm.SHA256];
            hashes = await bounded.CopyToAsync(algorithms, destination, cancellationToken: cancellationToken);
        }
        catch (AggregateException error)
        {
            // TeeForge reports broadcast failures as aggregates. Preserve the
            // source/destination distinction so only interrupted reads retry.
            cancellationToken.ThrowIfCancellationRequested();
            var failures = error.Flatten().InnerExceptions.Where(e => e is not OperationCanceledException).Distinct().ToArray();
            if (failures.Length == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            throw new IOException("Transfer failed", error);
        }
        if (!hashes.IsComplete) throw new IOException("Transfer did not reach source EOF");
        // TeeForge/System.IO.Hashing expose the CRC-32 digest in little-endian order.
        if (expectedCrc32 is { } checksum && (bounded.BytesRead != limit ||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hashes[TeeHashAlgorithm.Crc32].Bytes.Span) != checksum))
            throw new InvalidDataException("ZIP entry length or CRC-32 does not match its contents");
        return new(bounded.BytesRead, hashes[TeeHashAlgorithm.SHA256].Hex.ToLowerInvariant());
    }

    public static async Task<bool> Verify(Stream copy, TransferReceipt expected, CancellationToken cancellationToken,
        Action<long>? progress = null)
    {
        using var input = new BoundedReadStream(copy, expected.Bytes, null, progress);
        var hash = await SHA256.HashDataAsync(input, cancellationToken);
        return input.BytesRead == expected.Bytes && Convert.ToHexStringLower(hash) == expected.Sha256;
    }

    sealed class BoundedReadStream(Stream inner, long limit, TimeSpan? idleTimeout, Action<long>? progress) : Stream
    {
        public long BytesRead { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            // Read one extra byte to detect overlong chunked responses instead of silently truncating.
            var remaining = limit - BytesRead;
            var allowed = remaining < buffer.Length ? (int)remaining + 1 : buffer.Length;
            using var deadline = idleTimeout.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
            if (idleTimeout is { } timeout) deadline!.CancelAfter(timeout);
            int count;
            try { count = await inner.ReadAsync(buffer[..allowed], deadline?.Token ?? cancellationToken); }
            catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
            { throw new SourceReadException("Source read timed out", error); }
            catch (Exception error) when (error is IOException or HttpRequestException)
            { throw new SourceReadException("Source read failed", error); }
            BytesRead += count;
            if (BytesRead > limit) throw new InvalidDataException("Transfer exceeds allowed size");
            if (count != 0) progress?.Invoke(BytesRead);
            return count;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
