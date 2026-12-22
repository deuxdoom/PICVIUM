namespace Picvium.Imaging.Tests;

public sealed class OwnedImageSourceTests
{
    [Fact]
    public async Task ClosingTheViewerDoesNotDeleteAClipboardSourceStillUsedByAnEditor()
    {
        using var source = OwnedImageSource.Create(stream => stream.Write([1,2,3]), TestContext.Current.CancellationToken);
        using var read = source.Acquire();
        var path = source.Path;
        source.Dispose(); Assert.True(File.Exists(path)); Assert.Equal(new byte[] {1,2,3}, File.ReadAllBytes(path));
        Assert.Throws<ObjectDisposedException>(() => source.Acquire());
        read.Dispose();
        var until = DateTime.UtcNow.AddSeconds(3);
        while (File.Exists(path) && DateTime.UtcNow < until) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.False(File.Exists(path));
    }
}
