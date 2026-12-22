using System.Diagnostics;
using ImageMagick;

namespace Picvium.Imaging.Tests;

public sealed class DecodeReadCancellationTests
{
    [Theory]
    [InlineData("pillow.bmp", MagickFormat.Bmp)]
    [InlineData("orient-1.jpg", MagickFormat.Jpeg)]
    public void CancellationDuringInputReadAbortsAndDoesNotLeakItsHandlerIntoTheNextRead(string name, MagickFormat format)
    {
        ImagingEngine.EnsureInitialized();
        using var image = new MagickImage();
        using var cancellation = new CancellationTokenSource();
        using var file = File.OpenRead(TestImages.FixturePath(name));
        using var stream = new CancelOnReadStream(file, cancellation.Cancel);
        var clock = Stopwatch.StartNew();
        var exception = Assert.ThrowsAny<OperationCanceledException>(() =>
            ImageDecoder.ReadWithCancellation(image, stream, new MagickReadSettings { Format = format }, cancellation.Token));
        Assert.True(stream.ReadCalls > 0);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 2);
        stream.Position = 0;
        ImageDecoder.ReadWithCancellation(image, stream, new MagickReadSettings { Format = format }, CancellationToken.None);
        Assert.True(image.Width > 0 && image.Height > 0);
        var staleCancellation = false;
        image.Progress += (_, args) => staleCancellation |= args.Cancel;
        image.Flip();
        Assert.False(staleCancellation);
    }

    private sealed class CancelOnReadStream(Stream source, Action cancel) : Stream
    {
        private Action? _cancel = cancel;
        internal int ReadCalls { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => source.CanSeek;
        public override bool CanWrite => false;
        public override long Length => source.Length;
        public override long Position { get => source.Position; set => source.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            var read = source.Read(buffer); ReadCalls++;
            Interlocked.Exchange(ref _cancel, null)?.Invoke();
            return read;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
