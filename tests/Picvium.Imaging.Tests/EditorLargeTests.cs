using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

// Explicit: these are real 48MP/8K workloads, selected once at a performance checkpoint.
public sealed class EditorLargeTests
{
    [Fact(Explicit=true)]
    public async Task FortyEightMegapixelQ16AlphaIccAndEightKExportKeepEditsDeterministic()
    {
        var report=Environment.GetEnvironmentVariable("PICVIUM_EDITOR_REPORT_DIRECTORY")
            ?? throw new InvalidOperationException("Set the report directory for this explicit workload.");
        Directory.CreateDirectory(report);var source=Path.Combine(report,"48mp-source.png");var token=TestContext.Current.CancellationToken;
        var phases=new List<object>();
        void Record(string phase,Stopwatch timer)
        {
            using var process=Process.GetCurrentProcess();process.Refresh();
            phases.Add(new{phase,milliseconds=timer.Elapsed.TotalMilliseconds,privateBytes=process.PrivateMemorySize64,workingSetBytes=process.WorkingSet64,peakWorkingSetBytes=process.PeakWorkingSet64});
            File.WriteAllText(Path.Combine(report,"large-phases.json"),JsonSerializer.Serialize(phases,new JsonSerializerOptions{WriteIndented=true}));
            TestContext.Current.TestOutputHelper!.WriteLine($"{phase}: {timer.Elapsed.TotalSeconds:F3}s, private {process.PrivateMemorySize64/1048576.0:F1} MiB");
        }
        var timer=Stopwatch.StartNew();
        using(var image=TestImages.Solid(0,0,0,8000,6000))
        {
            image.Alpha(AlphaAction.Set);image.ColorType=ColorType.TrueColorAlpha;image.Depth=16;image.SetProfile(ColorProfiles.AdobeRGB1998);
            using(var pixels=image.GetPixels())
            {
                var channels=(int)pixels.Channels;var row=new ushort[8000*channels];
                var r=(int)pixels.GetChannelIndex(PixelChannel.Red)!.Value;var g=(int)pixels.GetChannelIndex(PixelChannel.Green)!.Value;
                var b=(int)pixels.GetChannelIndex(PixelChannel.Blue)!.Value;var a=(int)pixels.GetChannelIndex(PixelChannel.Alpha)!.Value;
                for(var y=0;y<6000;y++)
                {
                    token.ThrowIfCancellationRequested();
                    for(var x=0;x<8000;x++){var i=x*channels;row[i+r]=(ushort)((x*7+y*3)%65535);row[i+g]=(ushort)((x*3+y*9)%65535);row[i+b]=(ushort)((x*5+y*7)%65535);row[i+a]=(ushort)(x==0?0:x<800?32767:65535);}
                    pixels.SetArea(0,y,8000,1,row);
                }
            }
            image.Write(source,MagickFormat.Png);
        }
        using(var original=new MagickImage(source))Assert.Equal(ColorProfiles.AdobeRGB1998.ToByteArray(),original.GetColorProfile()?.ToByteArray());
        Record("create-48mp-q16-alpha-icc",timer);var hash=SHA256.HashData(File.ReadAllBytes(source));
        // The source stays Adobe RGB. Working pixels (and their saved ICC) are normalized to sRGB.
        using (var original = new MagickImage(source))
            Assert.Equal(ColorProfiles.AdobeRGB1998.ToByteArray(), original.GetColorProfile()?.ToByteArray());
        await using var session=await ImageEditorSession.CreateAsync(source,null,token);
        timer.Restart();var basis=await session.RenderAsync([],token);Assert.Equal(new ImagePixelSize(8000,6000),basis.ImageSize);Assert.Equal(1600,basis.PixelSize.Width);Record("baseline-preview",timer);
        ImageEdit[] neutral=[ImageEdit.AdjustColor(new()),ImageEdit.Sharpen(new()),ImageEdit.Levels(new()),ImageEdit.Vibrance(new()),ImageEdit.ToneCurve(new()),ImageEdit.Blur(new()),ImageEdit.Vignette(new()),ImageEdit.Straighten(new()),ImageEdit.ShadowsHighlights(new()),ImageEdit.Clarity(new()),ImageEdit.AutoEnhance(new()),ImageEdit.NoiseReduction(new()),ImageEdit.FilmGrain(new()),ImageEdit.RedEye(new()),ImageEdit.SpotRepair(new())];
        timer.Restart();Assert.Equal(basis.Bgra,(await session.RenderAsync(neutral,token)).Bgra);Record("48mp-neutral-effects",timer);
        ImageEdit[] all=[ImageEdit.Resize(new(1280,960)),ImageEdit.Crop(new(4,4,1272,952)),ImageEdit.RotateRight,ImageEdit.RotateLeft,ImageEdit.Rotate180,ImageEdit.FlipHorizontal,ImageEdit.FlipVertical,
            ImageEdit.AdjustColor(new(){Brightness=2,Contrast=3,Exposure=.15,Gamma=1.05,Temperature=4,Tint=2,Hue=5,Saturation=6,Lightness=1}),
            ImageEdit.Levels(new(5,250,1.1)),ImageEdit.Vibrance(new(12)),ImageEdit.ToneCurve(new(){Points=[new(0,0),new(.4,.44),new(1,1)]}),
            ImageEdit.Sharpen(new(40,.8,.1)),ImageEdit.Blur(new(.3)),ImageEdit.ShadowsHighlights(new(20,15)),ImageEdit.Clarity(new(25,12)),ImageEdit.AutoEnhance(new(10)),
            ImageEdit.NoiseReduction(new(20,60)),ImageEdit.FilmGrain(new(5,1.5,42)),ImageEdit.RedEye(new(){Centers=[new(200,200)],Radius=16}),
            ImageEdit.SpotRepair(new(){Dabs=[new(new(40,40),new(100,100))],Radius=16}),ImageEdit.Vignette(new(15)),ImageEdit.Straighten(new(2,true)),ImageEdit.BlackWhite(new())];
        var history=new EditHistory();foreach(var edit in all)history.Apply(edit);
        timer.Restart();var integrated=await session.RenderAsync(history.Edits,token);Assert.Equal(history.SizeAfter(basis.ImageSize),integrated.ImageSize);Record("22-cpu-feature-groups-combined",timer);
        timer.Restart();Assert.True(history.Undo());Assert.NotEqual(integrated.Bgra,(await session.RenderAsync(history.Edits,token)).Bgra);Assert.True(history.Redo());
        Assert.Equal(integrated.Bgra,(await session.RenderAsync(history.Edits,token)).Bgra);Record("combined-undo-redo-determinism",timer);
        var integratedOutput=Path.Combine(report,"combined-q16.png");timer.Restart();await session.SaveAsync(history.Edits,integratedOutput,ImageEncoder.ForExtension("png")!,0,token);
        using(var saved=new MagickImage(integratedOutput)){Assert.Equal(16U,saved.Depth);Assert.True(saved.HasAlpha);Assert.Equal(ColorProfiles.SRGB.ToByteArray(),saved.GetColorProfile()?.ToByteArray());}
        await using(var output=await ImageEditorSession.CreateAsync(integratedOutput,null,token))Assert.Equal(integrated.Bgra,(await output.RenderAsync([],token)).Bgra);Record("combined-q16-alpha-icc-export",timer);
        timer.Restart();var filtered=await session.RenderAsync([ImageEdit.NoiseReduction(new(35,70)),ImageEdit.Clarity(new(15,32)),ImageEdit.FilmGrain(new(2,1.5,42)),ImageEdit.AutoEnhance(new(10))],token);
        Assert.Equal(basis.ImageSize,filtered.ImageSize);Assert.NotEqual(basis.Bgra,filtered.Bgra);Record("48mp-four-real-filters-preview",timer);
        timer.Restart();var eightK=Path.Combine(report,"8k-q16.png");await session.SaveAsync([ImageEdit.Resize(new(7680,4320)),ImageEdit.FilmGrain(new(1,2,42))],eightK,ImageEncoder.ForExtension("png")!,0,token);
        using(var saved=new MagickImage(eightK)){Assert.Equal(7680U,saved.Width);Assert.Equal(4320U,saved.Height);Assert.Equal(16U,saved.Depth);Assert.True(saved.HasAlpha);Assert.Equal(ColorProfiles.SRGB.ToByteArray(),saved.GetColorProfile()?.ToByteArray());}
        Record("8k-q16-alpha-icc-export",timer);Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));
    }
}
