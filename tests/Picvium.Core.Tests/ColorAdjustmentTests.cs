using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Core.Tests;

public sealed class ColorAdjustmentTests
{
    [Fact]
    public void NeutralIsExactAndAlphaAndHiddenTransparentRgbArePreserved()
    {
        byte[] source = [7, 100, 201, 0, 30, 80, 150, 127, 255, 1, 0, 255];
        Assert.Equal(source, new ColorAdjustmentTransform(new()).ApplyBgra(source, new(3, 1), CancellationToken.None));
        var adjusted = new ColorAdjustmentTransform(new() { Brightness = 40, Hue = 75 }).ApplyBgra(source, new(3, 1), CancellationToken.None);
        Assert.Equal(source[..4], adjusted[..4]);
        Assert.Equal(source[7], adjusted[7]); Assert.Equal(source[11], adjusted[11]);
        Assert.Equal(new byte[] { 7, 100, 201, 0, 30, 80, 150, 127, 255, 1, 0, 255 }, source);
    }

    [Fact]
    public void HslMatchesPhotoCraftReferenceAndKnownHueAndSaturationLimits()
    {
        var actual = new ColorAdjustmentTransform(new() { Hue = 40, Saturation = 25, Lightness = -10 })
            .Apply(240 / 255.0, 160 / 255.0, 30 / 255.0);
        // PhotoCraft's reference uses f32 and an integer display result; allow one 8-bit quantum.
        Assert.InRange(actual.R * 255, 173, 174);
        Assert.Equal(243, (int)Math.Round(actual.G * 255));
        Assert.Equal(0, (int)Math.Round(actual.B * 255));
        var green = new ColorAdjustmentTransform(new() { Hue = 120 }).Apply(1, 0, 0);
        Assert.InRange(green.R, 0, 1e-12); Assert.InRange(green.G, 1 - 1e-12, 1); Assert.InRange(green.B, 0, 1e-12);
        Assert.Equal((0.5, 0.5, 0.5), new ColorAdjustmentTransform(new() { Saturation = -100 }).Apply(1, 0, 0));
        Assert.Equal((0.0, 0.0, 0.0), new ColorAdjustmentTransform(new() { Lightness = -100 }).Apply(0.2, 0.4, 0.7));
        Assert.Equal((1.0, 1.0, 1.0), new ColorAdjustmentTransform(new() { Lightness = 100 }).Apply(0.2, 0.4, 0.7));
    }

    [Fact]
    public void ToneAndRelativeWhiteBalanceHaveIndependentNeutralPoints()
    {
        var brighter = new ColorAdjustmentTransform(new() { Brightness = 10 }).Apply(0.2, 0.3, 0.4);
        Assert.InRange(brighter.R, 0.299999, 0.300001);
        var exposure = new ColorAdjustmentTransform(new() { Exposure = 1 }).Apply(0.5, 0.5, 0.5);
        Assert.InRange(exposure.R, 0.68583, 0.68584);
        Assert.Equal((0.5, 0.5, 0.5), new ColorAdjustmentTransform(new() { Contrast = -100 }).Apply(0, 0.4, 1));
        Assert.InRange(new ColorAdjustmentTransform(new() { Gamma = 2 }).Apply(0.25, 0.25, 0.25).R, 0.499999, 0.500001);
        var warm = new ColorAdjustmentTransform(new() { Temperature = 50 }).Apply(0.5, 0.5, 0.5);
        Assert.True(warm.R > warm.G && warm.G > warm.B);
        var magenta = new ColorAdjustmentTransform(new() { Tint = 50 }).Apply(0.5, 0.5, 0.5);
        Assert.True(magenta.R > magenta.G && magenta.B > magenta.G);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-101)]
    [InlineData(101)]
    public void InvalidParametersAreRejectedBeforeProcessing(double value)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new ColorAdjustmentTransform(new() { Brightness = value }));

    [Fact]
    public void PreviewCancellationAndHistoryCheckpointPreserveTheSourceAndRedoBranch()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => new ColorAdjustmentTransform(new() { Hue = 90 })
            .ApplyBgra(new byte[8], new(2, 1), cancelled.Token));
        var history = new EditHistory();
        history.Apply(ImageEdit.RotateLeft); history.Apply(ImageEdit.FlipHorizontal); history.Undo();
        var checkpoint = history.Capture();
        history.Apply(ImageEdit.AdjustColor(new() { Hue = 60 }));
        history.Restore(checkpoint);
        Assert.Equal([ImageEdit.RotateLeft], history.Edits);
        Assert.True(history.Redo()); Assert.Equal(ImageEdit.FlipHorizontal, history.Edits[^1]);
        Assert.Equal(new ImagePixelSize(20, 10), ImageEdit.AdjustColor(new() { Hue = 60 }).SizeAfter(new(20, 10)));
    }
}
