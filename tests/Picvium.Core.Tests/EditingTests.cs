using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Core.Tests;

public sealed class BgraTransformsTests
{
    // 3x2 image, pixel value = its index (stored in the blue byte):
    // 0 1 2
    // 3 4 5
    private static readonly ImagePixelSize Size = new(3, 2);
    private static byte[] Source() => Enumerable.Range(0, 6).SelectMany(i => new byte[] { (byte)i, 0, 0, 255 }).ToArray();
    private static byte[] Values(byte[] bgra) => bgra.Where((_, i) => i % 4 == 0).ToArray();

    [Theory]
    [InlineData(EditKind.RotateRight, 2, 3, new byte[] { 3, 0, 4, 1, 5, 2 })]
    [InlineData(EditKind.RotateLeft, 2, 3, new byte[] { 2, 5, 1, 4, 0, 3 })]
    [InlineData(EditKind.Rotate180, 3, 2, new byte[] { 5, 4, 3, 2, 1, 0 })]
    [InlineData(EditKind.FlipHorizontal, 3, 2, new byte[] { 2, 1, 0, 5, 4, 3 })]
    [InlineData(EditKind.FlipVertical, 3, 2, new byte[] { 3, 4, 5, 0, 1, 2 })]
    public void GeometricStepsMovePixels(EditKind kind, int width, int height, byte[] expected)
    {
        var edit = new ImageEdit(kind);
        Assert.Equal(new ImagePixelSize(width, height), edit.SizeAfter(Size));
        Assert.Equal(expected, Values(BgraTransforms.Apply(Source(), Size, edit)));
    }

    [Fact]
    public void FourQuarterTurnsAreTheIdentity()
    {
        var pixels = Source();
        var size = Size;
        for (var i = 0; i < 4; i++)
        {
            pixels = BgraTransforms.Apply(pixels, size, ImageEdit.RotateRight);
            size = ImageEdit.RotateRight.SizeAfter(size);
        }
        Assert.Equal(Source(), pixels);
    }

    [Fact]
    public void CropKeepsTheAreaAndRejectsOutsideAreas()
    {
        var crop = ImageEdit.Crop(new PixelRect(1, 0, 2, 2));
        Assert.Equal(new byte[] { 1, 2, 4, 5 }, Values(BgraTransforms.Apply(Source(), Size, crop)));
        Assert.Throws<ArgumentOutOfRangeException>(() => BgraTransforms.Apply(Source(), Size, ImageEdit.Crop(new PixelRect(2, 0, 2, 2))));
        Assert.Throws<ArgumentException>(() => BgraTransforms.Apply(Source(), Size, ImageEdit.Resize(new(6, 4))));
    }

    [Theory]
    [InlineData(int.MaxValue, 0, 2, 1)]
    [InlineData(0, int.MaxValue, 1, 2)]
    [InlineData(0, 0, int.MaxValue, 1)]
    [InlineData(0, 0, 1, int.MaxValue)]
    public void ExtremeCropIsRejectedBeforeAllocatingOrReadingPixels(int x, int y, int width, int height)
    {
        var source = Source();
        var before = source.ToArray();
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            BgraTransforms.Apply(source, Size, ImageEdit.Crop(new PixelRect(x, y, width, height))));
        Assert.Equal("edit", exception.ParamName);
        Assert.Equal(before, source);
    }
}

public sealed class EditHistoryTests
{
    [Fact]
    public void UndoRedoAndANewStepDropsTheRedoBranch()
    {
        var history = new EditHistory();
        Assert.False(history.IsModified);
        history.Apply(ImageEdit.RotateRight);
        history.Apply(ImageEdit.Crop(new PixelRect(0, 0, 10, 20)));
        Assert.Equal(new ImagePixelSize(10, 20), history.SizeAfter(new(100, 50)));
        Assert.True(history.Undo());
        Assert.Equal(new ImagePixelSize(50, 100), history.SizeAfter(new(100, 50)));
        Assert.True(history.CanRedo);
        Assert.True(history.Redo());
        Assert.Equal(2, history.Edits.Count);
        history.Undo();
        history.Apply(ImageEdit.FlipVertical);
        Assert.False(history.CanRedo);
        Assert.Equal([ImageEdit.RotateRight, ImageEdit.FlipVertical], history.Edits);
        history.Undo();
        history.Undo();
        Assert.False(history.Undo());
        Assert.False(history.IsModified);
    }
}

public sealed class CropSelectionTests
{
    private static readonly ImagePixelSize Image = new(100, 50);

    [Fact]
    public void FreeDragInAnyDirectionIsClippedToTheImage()
    {
        Assert.Equal(new PixelRect(10, 5, 30, 20), CropSelection.FromDrag(40, 25, 10, 5, 0, Image));
        Assert.Equal(new PixelRect(80, 40, 20, 10), CropSelection.FromDrag(80, 40, 150, 90, 0, Image));
    }

    [Fact]
    public void RatioKeepsTheLargerExtentAndShrinksToFit()
    {
        Assert.Equal(new PixelRect(10, 10, 30, 30), CropSelection.FromDrag(10, 10, 40, 20, 1, Image));
        // 16:9 from (60, 10) towards the far corner: the image's right edge limits the width to 40.
        var wide = CropSelection.FromDrag(60, 10, 200, 200, 16 / 9.0, Image);
        Assert.Equal(new PixelRect(60, 10, 40, 23), wide);
        Assert.Equal(2.0, CropSelection.Resolve(double.NaN, Image));
    }

    [Fact]
    public void MoveAndCornerResizeStayInside()
    {
        var area = new PixelRect(10, 10, 20, 20);
        Assert.Equal(new PixelRect(80, 30, 20, 20), CropSelection.Move(area, 500, 500, Image));
        Assert.Equal(new PixelRect(0, 0, 20, 20), CropSelection.Move(area, -50, -50, Image));
        // Dragging the bottom-right corner keeps the top-left corner.
        Assert.Equal(new PixelRect(10, 10, 40, 30), CropSelection.ResizeCorner(area, 2, 50, 40, 0, Image));
        // Dragging the top-left corner past the opposite one flips the rectangle around the fixed corner.
        Assert.Equal(new PixelRect(30, 30, 10, 5), CropSelection.ResizeCorner(area, 0, 40, 35, 0, Image));
    }
}
