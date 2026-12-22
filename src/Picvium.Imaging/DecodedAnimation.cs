using System.Runtime.InteropServices;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

/// <summary>Bounds for decoding all frames of an animation up front.</summary>
public sealed record AnimationLimits(long MaxFrameBytes, long MaxFileBytes)
{
    /// <summary>
    /// 512 MiB of composed 8-bit BGRA frames (for example 1 000 frames of 360 x 360) and files up to 256 MiB.
    /// Larger animations show their first frame only (D-030).
    /// </summary>
    public static AnimationLimits Default { get; } = new(512L << 20, 256L << 20);
}

/// <summary>
/// Composed animation frames (8-bit BGRA, straight alpha, canvas size) in native memory, released by
/// <see cref="Dispose"/> rather than by the garbage collector.
/// </summary>
public sealed unsafe class DecodedAnimation : IAnimationSource
{
    private readonly nuint _frameBytes;
    private readonly long _totalBytes;
    private readonly TimeSpan[] _delays;
    private byte* _frames;

    internal DecodedAnimation(ImageFileFormat format, ImagePixelSize size, int capacity, int playCount)
    {
        Format = format;
        Size = size;
        PlayCount = playCount;
        _frameBytes = (nuint)size.Width * (nuint)size.Height * 4;
        _totalBytes = (long)_frameBytes * capacity;
        _delays = new TimeSpan[capacity];
        _frames = (byte*)NativeMemory.Alloc((nuint)_totalBytes);
        GC.AddMemoryPressure(_totalBytes);
    }

    ~DecodedAnimation() => Free();

    public ImageFileFormat Format { get; }

    public ImagePixelSize Size { get; }
    public bool IsStreaming => false;
    public byte[] ReadFrame(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var result = new byte[checked((int)Size.PixelCount * 4)];
        fixed (byte* pixels = result) CopyFrameTo(index, (nint)pixels, Size.Width * 4);
        return result;
    }

    public int FrameCount { get; private set; }

    /// <summary>Display time per frame, already normalized (<see cref="FrameDelay.Normalize"/>).</summary>
    public IReadOnlyList<TimeSpan> Delays => _delays.AsSpan(0, FrameCount).ToArray();

    /// <summary>How many times the animation plays; 0 = forever.</summary>
    public int PlayCount { get; }

    /// <summary>The file ended early or a later frame was damaged; only the readable frames are kept.</summary>
    public bool IsTruncated { get; private set; }

    public void ApplyDisplayProfile(byte[]? profile, CancellationToken token)
    {
        if (profile is null) return;
        ObjectDisposedException.ThrowIf(_frames is null, this);
        for (var i = 0; i < FrameCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var pixels = new ReadOnlySpan<byte>(_frames + (nuint)i * _frameBytes, (int)_frameBytes).ToArray();
            var converted = ImageColorManagement.ForDisplay(pixels, Size.Width, Size.Height, profile, token);
            converted.CopyTo(new Span<byte>(_frames + (nuint)i * _frameBytes, (int)_frameBytes));
        }
    }

    internal void SetFrame(int index, ReadOnlySpan<byte> pixels, TimeSpan delay)
    {
        ObjectDisposedException.ThrowIf(_frames is null, this);
        pixels[..(int)_frameBytes].CopyTo(new Span<byte>(_frames + (nuint)index * _frameBytes, (int)_frameBytes));
        _delays[index] = delay;
    }

    internal void Complete(int frameCount, bool truncated)
    {
        FrameCount = frameCount;
        IsTruncated = truncated;
    }

    /// <summary>Writes frame <paramref name="index"/> as BGRA rows; bytes past <c>Width * 4</c> are untouched.</summary>
    public void CopyFrameTo(int index, nint destination, int rowBytes)
    {
        ObjectDisposedException.ThrowIf(_frames is null, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)FrameCount, nameof(index));
        ArgumentOutOfRangeException.ThrowIfZero(destination);
        var packedRow = Size.Width * 4;
        ArgumentOutOfRangeException.ThrowIfLessThan(rowBytes, packedRow);
        var source = _frames + (nuint)index * _frameBytes;
        for (var y = 0; y < Size.Height; y++)
            Buffer.MemoryCopy(source + y * packedRow, (byte*)destination + (nint)y * rowBytes, packedRow, packedRow);
    }

    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    private void Free()
    {
        if (_frames is null)
            return;
        NativeMemory.Free(_frames);
        _frames = null;
        GC.RemoveMemoryPressure(_totalBytes);
    }
}
