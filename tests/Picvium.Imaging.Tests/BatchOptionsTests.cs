using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Batch;
using Picvium.Core.Editing;
using Picvium.Imaging.Batch;

namespace Picvium.Imaging.Tests;

public sealed class BatchOptionsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-batch-options-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    [Fact]
    public async Task ParallelRecipeResizeKeepsSourceAndMetadataPolicyAndPreservesResultOrder()
    {
        var inputs = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var path = Path.Combine(_folder, $"image{i}.png");
            using var image = TestImages.Quadrants(60, 40); image.Depth = 16;
            var exif = new ExifProfile(); exif.SetValue(ExifTag.Artist, "Preserve artist"); image.SetProfile(exif);
            ImageEncoder.Write(image,path,ImageEncoder.ForExtension("png")!,0,TestContext.Current.CancellationToken); inputs.Add(path);
        }
        var hashes = inputs.Select(p => SHA256.HashData(File.ReadAllBytes(p))).ToArray();
        var plan = BatchPlan.Create(inputs, Path.Combine(_folder, "out"), "tif");
        var options = new BatchRunOptions { Workers = 2, QuarterTurns = 1, MaximumSide = 30, PreserveMetadata = true, Recipe = [ImageEdit.FlipHorizontal] };
        var result = await BatchConverter.RunAsync(plan, ImageEncoder.ForExtension("tif")!, 0, null, TestContext.Current.CancellationToken, options);
        Assert.Equal(4, result.Succeeded); Assert.Equal(inputs, result.Files.Select(f => f.Item.Source));
        for (var i = 0; i < inputs.Count; i++)
        {
            using var output = new MagickImage(plan.Items[i].Target);
            using var original=new MagickImage(inputs[i]);
            Assert.True(original.GetExifProfile()?.GetValue(ExifTag.Artist)?.Value=="Preserve artist","Source EXIF missing; attributes: "+string.Join(",",original.AttributeNames.Select(n=>n+"="+original.GetAttribute(n))));
            Assert.Equal((20U,30U), (output.Width, output.Height));
            Assert.True((output.GetExifProfile()?.GetValue(ExifTag.Artist)?.Value ?? output.GetAttribute("tiff:artist"))=="Preserve artist",
                "Output metadata: "+string.Join(",",output.ProfileNames)+"; "+string.Join(",",output.AttributeNames.Select(n=>n+"="+output.GetAttribute(n))));
            Assert.Equal(hashes[i], SHA256.HashData(File.ReadAllBytes(inputs[i])));
        }
        var again = await BatchConverter.RunAsync(plan, ImageEncoder.ForExtension("tif")!, 0, null, TestContext.Current.CancellationToken, options);
        Assert.Equal(4, again.Skipped); Assert.Equal(0, again.Succeeded);
    }
    [Fact]
    public void RecursiveScanSkipsOutputAndRecipeStorageIsBounded()
    {
        var child = Directory.CreateDirectory(Path.Combine(_folder, "child")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(_folder, "out")).FullName;
        foreach (var directory in new[] { _folder, child, output }) File.Copy(TestImages.FixturePath("pillow.bmp"), Path.Combine(directory, "image.bmp"));
        var found = BatchSources.Enumerate([_folder], true, output, TestContext.Current.CancellationToken);
        Assert.Equal(2, found.Count); Assert.DoesNotContain(found, p => p.StartsWith(output, StringComparison.Ordinal));
    }
}
