using Picvium.Core.Batch;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Core.Tests;

public sealed class BatchRecipeTests
{
    [Fact]
    public void NamesUseExplicitDatesAndSafeCameraTokensWithoutInventingMissingCaptureDates()
    {
        var pattern = new BatchNaming("{date:yyyy-MM-dd}_{model}_{name}_{index:000}", true);
        var data = new BatchNameData(DateTime.Parse("2026-11-02", System.Globalization.CultureInfo.InvariantCulture), null, "camera", "A/B:C");
        Assert.Equal("unknown_A_B_C_photo_007", pattern.Expand("photo.jpg", 7, data));
        Assert.Equal("2026-11-02_A_B_C_photo_007", (pattern with { UseCaptureDate = false }).Expand("photo.jpg", 7, data));
        Assert.Throws<ArgumentException>(() => new BatchNaming("{path}").Expand("photo.jpg", 1, data));
    }
    [Fact]
    public void RecipeRoundTripRetainsOperationsAndRejectsExecutableOrFutureData()
    {
        var recipe = new EditRecipe { Steps = [ImageEdit.RotateRight, ImageEdit.Resize(new(120, 80)), ImageEdit.Sharpen(new())] };
        var parsed = EditRecipe.Parse(recipe.Serialize());
        Assert.Equal(recipe.Steps, parsed.Steps); Assert.Equal(new ImagePixelSize(120, 80), parsed.Steps.Aggregate(new ImagePixelSize(640, 480), (size, step) => step.SizeAfter(size)));
        Assert.Throws<ArgumentException>(() => EditRecipe.Parse("{\"command\":\"anything\"}"u8.ToArray()));
        Assert.Throws<ArgumentException>(() => (recipe with { Version = 99 }).Serialize());
        Assert.Throws<ArgumentException>(() => new EditRecipe { Steps = [new((EditKind)999)] }.Serialize());
        Assert.Throws<ArgumentException>(() => EditRecipe.Parse(new byte[EditRecipe.MaximumBytes + 1]));
    }
    [Fact]
    public void PreservedSubfoldersStayInsideOutputAndSourcesNeverBecomeTargets()
    {
        var root = Path.GetFullPath("batch-input"); var output = Path.GetFullPath("batch-output");
        var source = Path.Combine(root, "child", "photo.png");
        var plan = BatchPlan.Create([source], output, "png", sourceRoot: root);
        Assert.Equal(Path.Combine(output, "child", "photo.png"), plan.Items[0].Target);
        Assert.Equal(BatchReason.SourceCollision, BatchPlan.Create([source], root, "png", sourceRoot: root).Items[0].SkipReason);
        Assert.Throws<ArgumentException>(() => BatchPlan.Create([Path.Combine(output, "other.png")], output, "png", sourceRoot: root));
    }
}
