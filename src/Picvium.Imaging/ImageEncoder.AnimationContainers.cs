using System.Buffers.Binary;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

public static partial class ImageEncoder
{
    private static byte[] EncodeAnimationStill(IAnimationSource animation,int index,SaveFormatInfo format,int quality,ImageSaveOptions options,CancellationToken token)
    {
        using var image=AnimationFrame(animation,index,token); Prepare(image,format,quality,options);
        void Progress(object? sender,ProgressEventArgs e) => e.Cancel=token.IsCancellationRequested;
        image.Progress+=Progress;
        try { return image.ToByteArray(format.Coder); } finally { image.Progress-=Progress; }
    }
    private static void WriteGifFrames(IAnimationSource animation,IReadOnlyList<IImageProfile> profiles,string path,ImageSaveOptions options,CancellationToken token)
    {
        if (animation.Size.Width>ushort.MaxValue || animation.Size.Height>ushort.MaxValue || animation.PlayCount>65536) throw new ArgumentOutOfRangeException(nameof(animation));
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var writer=new BinaryWriter(output); writer.Write("GIF89a"u8); writer.Write((ushort)animation.Size.Width); writer.Write((ushort)animation.Size.Height); writer.Write(new byte[] {0x70,0,0});
        if (animation.PlayCount!=1)
        { writer.Write(new byte[] {0x21,0xFF,11}); writer.Write("NETSCAPE2.0"u8); writer.Write(new byte[] {3,1}); writer.Write((ushort)(animation.PlayCount==0 ? 0 : animation.PlayCount-1)); writer.Write((byte)0); }
        var delays=animation.Delays;
        for(var index=0;index<animation.FrameCount;index++)
        {
            token.ThrowIfCancellationRequested(); var gif=EncodeAnimationStill(animation,index,ForExtension("gif")!,0,options,token);
            if (gif.Length<13) throw new InvalidDataException("Invalid encoded GIF.");
            var globalLength=(gif[10]&0x80)!=0 ? 3<<((gif[10]&7)+1) : 0; var position=13+globalLength; var transparent=false; byte transparentIndex=0;
            while(position<gif.Length && gif[position]==0x21)
            {
                if (position+2>=gif.Length) throw new InvalidDataException("Truncated GIF extension.");
                if (gif[position+1]==0xF9 && position+7<gif.Length && gif[position+2]==4) { transparent=(gif[position+3]&1)!=0; transparentIndex=gif[position+6]; }
                position+=2;
                while(position<gif.Length) { var count=gif[position++]; if(count==0) break; position=checked(position+count); }
            }
            if(position+10>=gif.Length || gif[position]!=0x2C) throw new InvalidDataException("GIF has no encoded image.");
            writer.Write(new byte[] {0x21,0xF9,4,(byte)(8|(transparent ? 1 : 0))});
            writer.Write((ushort)Math.Clamp(Math.Round(delays[index].TotalMilliseconds/10),1,ushort.MaxValue)); writer.Write(transparentIndex); writer.Write((byte)0);
            var descriptor=gif.AsSpan(position,10).ToArray(); var local=(descriptor[9]&0x80)!=0;
            if(!local)
            {
                if(globalLength==0) throw new InvalidDataException("GIF has no color table.");
                descriptor[9]=(byte)(descriptor[9]|0x80|(gif[10]&7));
            }
            writer.Write(descriptor); if(!local) writer.Write(gif.AsSpan(13,globalLength)); position+=10;
            if(local) { var size=3<<((descriptor[9]&7)+1); writer.Write(gif.AsSpan(position,size)); position+=size; }
            if(position>=gif.Length) throw new InvalidDataException("GIF has no LZW data."); writer.Write(gif[position++]);
            while(position<gif.Length)
            { var count=gif[position++]; writer.Write(count); if(count==0) break; if(count>gif.Length-position) throw new InvalidDataException("Truncated GIF LZW data."); writer.Write(gif.AsSpan(position,count)); position+=count; }
        }
        writer.Write((byte)0x3B); output.Flush(true);
    }
    private static void WriteWebpFrames(IAnimationSource animation,IReadOnlyList<IImageProfile> profiles,string path,int quality,ImageSaveOptions options,CancellationToken token)
    {
        if(animation.PlayCount>ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(animation));
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write("RIFF\0\0\0\0WEBP"u8);
        var exif=profiles.FirstOrDefault(p=>p.Name=="exif")?.ToByteArray(); var xmp=profiles.FirstOrDefault(p=>p.Name=="xmp")?.ToByteArray();
        var header=new byte[10]; header[0]=(byte)(0x02|0x10|0x20|(exif is not null ? 0x08 : 0)|(xmp is not null ? 0x04 : 0));
        static void U24(Span<byte> target,int value) { target[0]=(byte)value; target[1]=(byte)(value>>8); target[2]=(byte)(value>>16); }
        U24(header.AsSpan(4),animation.Size.Width-1); U24(header.AsSpan(7),animation.Size.Height-1); WriteRiffChunk(output,"VP8X"u8,header);
        WriteRiffChunk(output,"ICCP"u8,ColorProfiles.SRGB.ToByteArray());
        var control=new byte[6]; BinaryPrimitives.WriteUInt16LittleEndian(control.AsSpan(4),(ushort)animation.PlayCount); WriteRiffChunk(output,"ANIM"u8,control);
        var delays=animation.Delays;
        for(var index=0;index<animation.FrameCount;index++)
        {
            token.ThrowIfCancellationRequested(); var webp=EncodeAnimationStill(animation,index,ForExtension("webp")!,quality,options,token);
            using var frame=new MemoryStream(); var info=new byte[16]; U24(info.AsSpan(6),animation.Size.Width-1); U24(info.AsSpan(9),animation.Size.Height-1);
            U24(info.AsSpan(12),(int)Math.Clamp(Math.Round(delays[index].TotalMilliseconds),1,16777215)); info[15]=2; frame.Write(info);
            var position=12; var found=false;
            while(position+8<=webp.Length)
            {
                var length=BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(position+4)); var size=8L+length+(length&1);
                if(size>int.MaxValue || position+size>webp.Length) throw new InvalidDataException("Invalid encoded WebP chunk.");
                var type=webp.AsSpan(position,4);
                if(type.SequenceEqual("VP8 "u8) || type.SequenceEqual("VP8L"u8) || type.SequenceEqual("ALPH"u8)) { frame.Write(webp.AsSpan(position,(int)size)); found=true; }
                position+=(int)size;
            }
            if(!found) throw new InvalidDataException("WebP has no frame bitstream."); WriteRiffChunk(output,"ANMF"u8,frame.ToArray());
        }
        if(exif is not null) WriteRiffChunk(output,"EXIF"u8,exif); if(xmp is not null) WriteRiffChunk(output,"XMP "u8,xmp);
        if(output.Length-8>uint.MaxValue) throw new IOException("The animated WebP exceeds RIFF's size limit.");
        output.Position=4; Span<byte> sizeBytes=stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(sizeBytes,(uint)(output.Length-8)); output.Write(sizeBytes); output.Flush(true);
    }
    private static void WriteRiffChunk(Stream output,ReadOnlySpan<byte> type,ReadOnlySpan<byte> payload)
    {
        output.Write(type); Span<byte> length=stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(length,(uint)payload.Length); output.Write(length); output.Write(payload); if(payload.Length%2!=0) output.WriteByte(0);
    }
}
