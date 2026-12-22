using Picvium.Imaging.Vector;

namespace Picvium.Imaging.Tests;

public sealed class PdfDocumentCacheTests
{
    [Fact]
    public async Task PagesAndRegionsReuseDocumentAndExplicitInvalidationReopensSnapshot()
    {
        if (!ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable) return;
        var token = TestContext.Current.CancellationToken; var path = TestImages.FixturePath("pdf-pages.pdf");
        using var cache = new PdfDocumentCache();
        using (var first = cache.Decode(path, 0, 600, null, token)) TestImages.AssertQuadrants(first, 0);
        using (var second = cache.Decode(path, 1, 600, null, token)) Assert.Equal(1, second.Page);
        using (var detail = cache.Decode(path, 0, null, new(600, 450, 100, 100, 200, 200), token)) Assert.Equal(200, detail.Size.Width);
        Assert.Equal(1L, cache.OpenCount);
        cache.Invalidate(); using (var reloaded = cache.Decode(path, 0, 600, null, token)) Assert.Equal(3, reloaded.PageCount);
        Assert.Equal(2L, cache.OpenCount);
        await cache.ClearAsync(); using var reopened = cache.Decode(path, 2, 600, null, token); Assert.Equal(3L, cache.OpenCount);
        Assert.ThrowsAny<OperationCanceledException>(() => cache.Decode(path, 0, 600, null, new(true)));
    }
}
