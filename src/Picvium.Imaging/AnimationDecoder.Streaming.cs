using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Animation;

namespace Picvium.Imaging;

public static partial class AnimationDecoder
{
    /// <summary>Uses bounded streaming composition when eager BGRA frames would exceed 512 MiB.</summary>
    public static IAnimationSource? Open(string path, CancellationToken token, AnimationLimits? limits = null, bool preferStreaming = false)
    {
        limits ??= AnimationLimits.Default; token.ThrowIfCancellationRequested(); ImagingEngine.EnsureInitialized();
        byte[] bytes;
        using (var input = File.OpenRead(path))
        {
            if (input.Length > limits.MaxFileBytes) throw TooLarge("The animation file exceeds its size limit.");
            // The viewer already decoded the still frame. A normal PNG/WebP need
            // not be read and allocated in full a second time merely to start playback.
            Span<byte> header = stackalloc byte[ImageFormats.HeaderLength];
            var read = input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            token.ThrowIfCancellationRequested();
            if (IsStillRasterHeader(header[..read], input.Length)) return null;
            bytes = GC.AllocateUninitializedArray<byte>(checked((int)input.Length));
            header[..read].CopyTo(bytes);
            for (var offset=read;offset<bytes.Length;)
            { token.ThrowIfCancellationRequested(); var count=Math.Min(65536,bytes.Length-offset); input.ReadExactly(bytes.AsSpan(offset,count)); offset+=count; }
        }
        token.ThrowIfCancellationRequested();
        var format=ImageFormats.Detect(bytes.AsSpan(0,Math.Min(bytes.Length,ImageFormats.HeaderLength)),Path.GetExtension(path),bytes.Length);
        var container=format switch
        {
            ImageFileFormat.Gif => GifDemuxer.Read(bytes), ImageFileFormat.Png => ApngDemuxer.Read(bytes,limits.MaxFileBytes),
            ImageFileFormat.WebP => WebPDemuxer.Read(bytes), ImageFileFormat.Ani => AniDemuxer.Read(bytes), _ => null,
        };
        if (format==ImageFileFormat.JpegXl)
        {
            using var ping=new MagickImageCollection(); ping.Ping(bytes,new MagickReadSettings { Format=MagickFormat.Jxl });
            if (ping.Count<2) return null;
            var size=new ImagePixelSize((int)ping[0].Width,(int)ping[0].Height);
            if (!preferStreaming && size.PixelCount*4*ping.Count<=limits.MaxFrameBytes) return FromEngineFrames(bytes,limits,token);
            CheckStreamingCanvas(size,ping.Count);
            var delays=ping.Select(i=>FrameDelay.Normalize(TimeSpan.FromMilliseconds(i.AnimationDelay*1000d/(i.AnimationTicksPerSecond>0 ? i.AnimationTicksPerSecond : 100)))).ToArray();
            return new StreamingAnimation(format.Value,size,delays,(int)ping[0].AnimationIterations,false,null,bytes);
        }
        if (container is null || container.Frames.Count<2) return null;
        if (!preferStreaming && container.Canvas.PixelCount*4*container.Frames.Count<=limits.MaxFrameBytes) return Compose(container,format!.Value,limits,token);
        CheckStreamingCanvas(container.Canvas,container.Frames.Count);
        if (container.Frames.Any(f=>(long)f.Area.Width*f.Area.Height*4>(128L<<20))) throw TooLarge("An animation frame exceeds the streaming buffer limit.");
        return new StreamingAnimation(format!.Value,container.Canvas,container.Frames.Select(f=>FrameDelay.Normalize(f.Delay)).ToArray(),container.PlayCount,container.Truncated,container,null);
    }

    // Incomplete headers and unfamiliar layouts always go through the full demuxer.
    internal static bool IsStillRasterHeader(ReadOnlySpan<byte> header, long size)
    {
        if (header.Length >= 33 && header[0] == 0x89 && header[1..8].SequenceEqual("PNG\r\n\u001a\n"u8))
        {
            if (!header[8..16].SequenceEqual("\0\0\0\rIHDR"u8)) return false;
            // APNG's acTL must precede the first IDAT, including when the default
            // image is not part of the animation and the first fcTL arrives later.
            var offset = 33;
            while (offset <= header.Length - 8)
            {
                var length = BinaryPrimitives.ReadUInt32BigEndian(header[offset..]);
                var end = offset + 12L + length;
                var type = header.Slice(offset + 4, 4);
                if (type.SequenceEqual("IDAT"u8)) return end + 12 <= size;
                if (end > header.Length || type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8)
                    || type.SequenceEqual("fdAT"u8) || type.SequenceEqual("IEND"u8)) return false;
                offset = (int)end;
            }
        }
        if (header.Length >= 30 && header.StartsWith("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8)
            && 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == size)
        {
            var chunk = header[12..16];
            var length = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
            if (chunk.SequenceEqual("VP8X"u8)) return length == 10 && (header[20] & 2) == 0;
            return (chunk.SequenceEqual("VP8 "u8) || chunk.SequenceEqual("VP8L"u8))
                && 20L + length + (length & 1) == size;
        }
        return false;
    }
    private static void CheckStreamingCanvas(ImagePixelSize size,int count)
    {
        ImageDecoder.CheckLimits(size,ImageDecodeLimits.Default);
        if (size.PixelCount*4>(128L<<20) || (ulong)count>EngineSecurityPolicy.ListLength) throw TooLarge("The animation exceeds the streaming canvas or frame-count limit.");
    }
}

internal sealed class StreamingAnimation(ImageFileFormat format, ImagePixelSize size, IReadOnlyList<TimeSpan> delays, int plays,
    bool truncated, AnimationContainer? container, byte[]? engineBytes) : IAnimationSource
{
    private readonly object _sync=new();
    private AnimationContainer? _container=container;
    private byte[]? _engineBytes=engineBytes, _profile;
    private AnimationCanvas? _canvas;
    private int _current=-1;
    private bool _disposed;
    public ImageFileFormat Format => format;
    public ImagePixelSize Size => size;
    public int FrameCount => delays.Count;
    public int PlayCount => plays;
    public bool IsTruncated { get; private set; }=truncated;
    public bool IsStreaming => true;
    public IReadOnlyList<TimeSpan> Delays => delays;
    public void ApplyDisplayProfile(byte[]? profile,CancellationToken token) { token.ThrowIfCancellationRequested(); lock(_sync) _profile=profile?.ToArray(); }
    public byte[] ReadFrame(int index,CancellationToken token)
    {
        lock(_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed,this); ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index,(uint)FrameCount,nameof(index)); token.ThrowIfCancellationRequested();
            byte[] result;
            if (_engineBytes is not null)
            {
                using var image=new MagickImage();
                void Progress(object? sender,ProgressEventArgs e) => e.Cancel=token.IsCancellationRequested;
                image.Progress+=Progress;
                try
                {
                    image.Read(_engineBytes,new MagickReadSettings { Format=MagickFormat.Jxl,FrameIndex=(uint)index,FrameCount=1 });
                    if (image.Width!=Size.Width || image.Height!=Size.Height) throw new ImageDecodeException(ImageDecodeFailure.Corrupt,"The JPEG XL frame does not cover its canvas.");
                    ImageColorManagement.Normalize(image,token); result=new byte[checked((int)Size.PixelCount*4)];
                    var pin=GCHandle.Alloc(result,GCHandleType.Pinned); try { PixelExport.CopyBgra(image,pin.AddrOfPinnedObject(),Size.Width*4,token); } finally { pin.Free(); }
                }
                catch (MagickException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
                finally { image.Progress-=Progress; }
            }
            else
            {
                if (_canvas is null || index<_current) { _canvas=new AnimationCanvas(Size); _current=-1; }
                for (var next=_current+1;next<=index;next++)
                {
                    token.ThrowIfCancellationRequested(); var frame=_container!.Frames[next]; var count=checked(frame.Area.Width*frame.Area.Height*4); var buffer=ArrayPool<byte>.Shared.Rent(count);
                    try
                    {
                        using var image=AnimationDecoder.ReadFrame(frame,next,token);
                        var pin=GCHandle.Alloc(buffer,GCHandleType.Pinned); try { PixelExport.CopyBgra(image,pin.AddrOfPinnedObject(),frame.Area.Width*4,token); } finally { pin.Free(); }
                        _canvas.Draw(buffer.AsSpan(0,count),frame.Area,frame.Blend,frame.Disposal); _current=next;
                    }
                    catch (Exception ex) when (ex is MagickException or ImageDecodeException) { IsTruncated=true; throw; }
                    finally { ArrayPool<byte>.Shared.Return(buffer); }
                }
                result=_canvas.Pixels.ToArray();
            }
            return ImageColorManagement.ForDisplay(result,Size.Width,Size.Height,_profile,token);
        }
    }
    public void CopyFrameTo(int index,nint destination,int rowBytes)
    {
        ArgumentOutOfRangeException.ThrowIfZero(destination); ArgumentOutOfRangeException.ThrowIfLessThan(rowBytes,Size.Width*4);
        var pixels=ReadFrame(index,CancellationToken.None);
        for(var y=0;y<Size.Height;y++) Marshal.Copy(pixels,y*Size.Width*4,destination+(nint)y*rowBytes,Size.Width*4);
    }
    public void Dispose() { lock(_sync) { _disposed=true; _container=null; _engineBytes=null; _profile=null; _canvas=null; } }
}
