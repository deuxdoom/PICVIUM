using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Picvium.App;

namespace Picvium.App.Tests;

public sealed class P2ViewerToolsTests
{
    [Fact]
    public Task PixelExifOverlayAndAnimationStepSpeedAndFrameExportUseTheShownContent()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show(); var directory=Directory.CreateTempSubdirectory("picvium-view-tools-").FullName;
        try
        {
            await ViewerUi.Open(owner,ViewerUi.Fixture("pillow.bmp")); await ViewerUi.Settle(); await owner.Actions.ExecuteAsync("view.pixelInspector");
            var image=ViewerUi.Control<Image>(owner,"Viewer"); var host=ViewerUi.Control<Border>(owner,"ViewerHost");
            owner.UpdatePixelInspector(image.TranslatePoint(new Point(image.Width/4,image.Height/4),host)!.Value);
            Assert.True(ViewerUi.Control<Border>(owner,"PixelInspector").IsVisible);
            Assert.Contains("255, 0, 0, 255",ViewerUi.Control<TextBlock>(owner,"PixelInspectorText").Text);
            await owner.Actions.ExecuteAsync("view.exifOverlay"); await owner.Actions.ExecuteAsync("view.fullScreen");
            Assert.True(ViewerUi.Control<Border>(owner,"ExifOverlay").IsVisible); Assert.Contains("64 × 48",ViewerUi.Control<TextBlock>(owner,"ExifOverlayText").Text);
            await owner.Actions.ExecuteAsync("view.fullScreen");
            var source=ViewerUi.Fixture("pillow-anim.gif"); await ViewerUi.Open(owner,source); await owner.Actions.ExecuteAsync("view.playPause");
            await owner.Actions.ExecuteAsync("animation.previousFrame");
            await owner.Actions.ExecuteAsync("animation.nextFrame"); var frame=ViewerUi.Field<int>(owner,"_displayedAnimationFrame"); Assert.True(frame>=1);
            var choosing=owner.Actions.ExecuteAsync("animation.speed"); await ViewerUi.Until(()=>owner.OwnedWindows.OfType<ChoiceDialog>().Any());
            var dialog=owner.OwnedWindows.OfType<ChoiceDialog>().Single(); await ViewerUi.Settle();
            await EditorWindowTests.Click(EditorWindowTests.Find<Button>(dialog,"ChoiceButton4")); await choosing;
            Assert.Equal(2d,ViewerUi.Field<double>(owner,"_animationSpeed"));
            var target=Path.Combine(directory,"frame.png");
            await Picvium.Imaging.ImageEncoder.SaveAnimationFrameAsync(source,frame,target,Picvium.Imaging.ImageEncoder.ForExtension("png")!,0,new(),TestContext.Current.CancellationToken);
            using var result=Picvium.Imaging.ImageDecoder.Decode(target,TestContext.Current.CancellationToken);
            using var animation=Picvium.Imaging.AnimationDecoder.Open(source,TestContext.Current.CancellationToken)!;
            var expected=animation.ReadFrame(frame,TestContext.Current.CancellationToken); var actual=new byte[result.Size.Width*result.Size.Height*4]; var pin=System.Runtime.InteropServices.GCHandle.Alloc(actual,System.Runtime.InteropServices.GCHandleType.Pinned);
            try { result.CopyBgraTo(pin.AddrOfPinnedObject(),result.Size.Width*4,TestContext.Current.CancellationToken); } finally { pin.Free(); }
            Assert.Equal(expected,actual); ViewerUi.SaveFrame(owner,"p2-pixel-exif-animation-controls");
        }
        finally { foreach(var dialog in owner.OwnedWindows.ToArray()) dialog.Close(); owner.Close(); Directory.Delete(directory,true); }
        return 0;
    });
    [Fact]
    public Task CompareOwnsFourPreviewsAndSynchronizedViewSurvivesClosingDuringLoad() => ViewerUi.Run(async () =>
    {
        var owner=ViewerUi.Show();
        var window=new CompareWindow([ViewerUi.Fixture("pillow.bmp"),ViewerUi.Fixture("orient-6.jpg"),ViewerUi.Fixture("pillow.bmp"),ViewerUi.Fixture("orient-1.jpg")]);
        try
        {
            window.Show(owner); await ViewerUi.Until(()=>window.LoadedCount==4);
            window.SetView(3,new(.25,.75)); Assert.Equal(3,window.ZoomFactor); Assert.Equal(new Point(.25,.75),window.Center);
            ViewerUi.SaveFrame(window,"p2-compare-four"); window.Close(); Assert.Equal(0,window.LoadedCount);
            var early=new CompareWindow([ViewerUi.Fixture("pillow.bmp"),ViewerUi.Fixture("orient-6.jpg")]); early.Show(owner); early.Close();
            await Task.Delay(80); Assert.Equal(0,early.LoadedCount);
        }
        finally { window.Close(); owner.Close(); }
        return 0;
    });
    [Fact]
    public Task HistogramCountsVisiblePixelsAndMetadataTagsAreReadable() => ViewerUi.Run(async () =>
    {
        var owner=ViewerUi.Show(); var histogram=new HistogramWindow(ViewerUi.Fixture("pillow.bmp"),0);
        try
        {
            histogram.Show(owner); await ViewerUi.Until(()=>histogram.Histogram is not null);
            Assert.Equal(64*48,histogram.Histogram!.SampleCount); Assert.Equal(64*48,histogram.Histogram.Red.Sum());
            ViewerUi.SaveFrame(histogram,"p2-viewer-histogram");
            var tags=new MetadataTagsWindow([new("IPTC","ObjectName","제목"),new("XMP","Rating","4")]); tags.Show(owner);
            try { Assert.Contains("제목",tags.GetVisualDescendants().OfType<TextBox>().Single(t=>t.Name=="TagsText").Text); }
            finally { tags.Close(); }
        }
        finally { histogram.Close(); owner.Close(); }
        return 0;
    });
}
