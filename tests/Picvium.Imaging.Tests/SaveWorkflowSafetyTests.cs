using Picvium.Core.Batch;
using Picvium.Imaging.Batch;

namespace Picvium.Imaging.Tests;

public sealed class SaveWorkflowSafetyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-save-engine-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData("pillow-3page.tif", "pages.tif", null, null)]
    [InlineData("pillow-3page.tif", "pages.tif", 2, null)]
    [InlineData("anim-blend.png", "frame.png", null, 1)]
    [InlineData("pillow.bmp", "other.jpg", null, null)]
    public async Task SnapshotRefusesDestructiveSaveBeforeAndAfterPreview(string fixture, string name, int? page, int? frame)
    {
        var original = Path.Combine(_folder, name);
        File.Copy(TestImages.FixturePath(fixture), original);
        var before = File.ReadAllBytes(original);
        var format = ImageEncoder.ForExtension(Path.GetExtension(original))!;
        await using var session = await ImageEditorSession.CreateAsync(original, page, Token, frame);
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync([], original, format, 90, Token));
        await session.RenderAsync([], Token);
        Assert.False(session.CanWriteOriginal);
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync([], original, format, 90, Token));
        var copy = Path.Combine(_folder, "copy.png");
        await session.SaveAsync([], copy, ImageEncoder.ForExtension("png")!, 0, Token);
        Assert.True(File.Exists(copy));
        Assert.Equal(before, File.ReadAllBytes(original));
        Assert.Empty(Directory.GetFiles(_folder, ".picvium-*.tmp"));
    }

    [Fact]
    public void BatchScanHandlesEmptyOutputPreservesOrderAndTreatsBracesInFilenamesAsText()
    {
        var nested = Directory.CreateDirectory(Path.Combine(_folder, "sub")).FullName;
        var first = Path.Combine(_folder, "a{1}.bmp");
        var second = Path.Combine(_folder, "b.bmp");
        var third = Path.Combine(nested, "c.bmp");
        foreach (var path in new[] { third, second, first }) File.Copy(TestImages.FixturePath("pillow.bmp"), path);
        var sources = BatchSources.Enumerate([_folder, first], true, "", Token);
        Assert.Equal([first, second, third], sources);
        var output = Path.Combine(_folder, "out");
        var plan = BatchSources.Plan(sources, output, "png", new("{name}-{index:00}"), _folder, Token);
        Assert.Equal(Path.Combine(output, "a{1}-01.png"), plan.Items[0].Target);
        Assert.Equal(Path.Combine(output, "sub", "c-03.png"), plan.Items[2].Target);
        Assert.Throws<ArgumentException>(() => BatchSources.Plan(sources, output, "png", new("{{name}}"), null, Token));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => BatchSources.Enumerate([_folder], true, "", cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => BatchSources.Plan(sources, output, "png", new(), null, cancelled.Token));
        Assert.False(Directory.Exists(output));
    }
}
