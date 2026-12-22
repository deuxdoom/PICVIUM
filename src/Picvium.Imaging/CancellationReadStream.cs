namespace Picvium.Imaging;

/// <summary>Checks cancellation between bounded input reads, including codecs that do not report progress.</summary>
internal sealed class CancellationReadStream(Stream source, CancellationToken token) : Stream
{
    private const int ChunkSize = 64 * 1024;
    public override bool CanRead => source.CanRead;
    public override bool CanSeek => source.CanSeek;
    public override bool CanWrite => false;
    public override long Length => source.Length;
    // Native seek/tell callbacks cannot propagate a managed cancellation exception. Only Read throws it.
    public override long Position { get => source.Position; set => source.Position = value; }
    public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            token.ThrowIfCancellationRequested();
            var read = source.Read(buffer.Slice(total, Math.Min(ChunkSize, buffer.Length - total)));
            if (read == 0) break;
            total += read;
        }
        token.ThrowIfCancellationRequested();
        return total;
    }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    // The decoder owns the original stream; disposing this wrapper leaves it open.
}
