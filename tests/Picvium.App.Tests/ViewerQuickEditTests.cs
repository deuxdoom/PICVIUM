using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;
using PixelRect = Picvium.Core.Imaging.PixelRect;

namespace Picvium.App.Tests;

public sealed class ViewerQuickEditTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-viewer-quick-").FullName;
    public void Dispose() => Directory.Delete(_root, true);
    private string Source(string name = "a.bmp")
    { var path = Path.Combine(_root, name); File.Copy(ViewerUi.Fixture("pillow.bmp"), path); return path; }

    internal static async Task Discard(MainWindow window)
    {
        if (!ViewerUi.Control<Border>(window, "QuickEditHost").IsVisible) return;
        await ViewerUi.Until(() => !ViewerUi.Field<bool>(window, "_quickBusy") && !ViewerUi.Field<bool>(window, "_quickAsking"));
        await ViewerUi.Settle(); // the scrollable command bar creates its presenter on the first layout
        await Click(Find<Button>(window, "QuickClose"));
        await ViewerUi.Until(() => !ViewerUi.Control<Border>(window, "QuickEditHost").IsVisible || window.OwnedWindows.Any());
        if (window.OwnedWindows.Any()) await Click(Find<Button>(window.OwnedWindows.Single(), "ChoiceButton1"));
        await ViewerUi.Until(() => !ViewerUi.Control<Border>(window, "QuickEditHost").IsVisible);
    }

    /// <summary>Drags the image area (16, 12, 32, 24); releasing it applies the mosaic, so this waits for that render.</summary>
    internal static async Task SelectMosaic(MainWindow window, double width = 31.5, double height = 23.5)
    {
        var image = ViewerUi.Control<Image>(window, "Viewer"); var host = ViewerUi.Control<Border>(window, "ViewerHost");
        await ViewerUi.Settle();
        var origin = image.TranslatePoint(default, host)!.Value;
        var size = ViewerUi.Field<ImagePixelSize>(window, "_imageSize");
        var sx = image.Bounds.Width / size.Width; var sy = image.Bounds.Height / size.Height;
        ViewerUi.Drag(host, new Vector(width * sx, height * sy), origin + new Vector(16.25 * sx, 12.25 * sy));
        await ViewerUi.Until(() => !ViewerUi.Field<bool>(window, "_quickBusy") && ViewerUi.Field<PixelRect?>(window, "_quickSelection") is null);
        await ViewerUi.Settle();
    }

    private static byte[] Pixels(string path)
    {
        using var decoded = ImageDecoder.Decode(path, TestContext.Current.CancellationToken);
        var bytes = new byte[checked((int)decoded.Size.PixelCount * 4)]; var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { decoded.CopyBgraTo(pin.AddrOfPinnedObject(), decoded.Size.Width * 4, TestContext.Current.CancellationToken); }
        finally { pin.Free(); }
        return bytes;
    }

    [Fact]
    public Task RotationUsesTheViewerUndoRedoAndRealEncodingWithoutOpeningTheFullEditor()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var hash = SHA256.HashData(File.ReadAllBytes(source)); var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, source);
                ViewerUi.Key(window, Key.Right, KeyModifiers.Control | KeyModifiers.Alt);
                await ViewerUi.Until(() => !ViewerUi.Field<bool>(window, "_quickBusy") && window.Title!.StartsWith('*'));
                Assert.Empty(window.OwnedWindows); Assert.Equal(new ImagePixelSize(48, 64), ViewerUi.Field<ImagePixelSize>(window, "_imageSize"));
                ViewerUi.Key(window, Key.Z, KeyModifiers.Control);
                await ViewerUi.Until(() => !ViewerUi.Field<bool>(window, "_quickBusy") && !window.Title!.StartsWith('*'));
                Assert.Equal(new ImagePixelSize(64, 48), ViewerUi.Field<ImagePixelSize>(window, "_imageSize"));
                Assert.True(await window.Actions.ExecuteAsync("quick.redo"));
                var target = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "out")).FullName, "edited.png");
                Assert.True(await window.SaveToAsync(target));
                using var decoded = ImageDecoder.Decode(target, TestContext.Current.CancellationToken);
                Assert.Equal(ImageFileFormat.Png, decoded.Format); Assert.Equal(new ImagePixelSize(48, 64), decoded.Size);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
                Assert.False(ViewerUi.Control<Border>(window, "QuickEditHost").IsVisible);
            }
            finally { await Discard(window); window.Close(); }
            return 0;
        });

    [Fact]
    public Task MosaicDragAppliesOnReleaseKeepsSourceCoordinatesAndChangesOnlyTheSelectedPixels()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var before = Pixels(source); var hash = SHA256.HashData(File.ReadAllBytes(source)); var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, source); Assert.True(await window.Actions.ExecuteAsync("edit.mosaic"));
                Assert.Empty(window.OwnedWindows);
                var history = ViewerUi.Field<EditHistory>(window, "_quickHistory");
                await SelectMosaic(window, 0.01, 0.01); // inside the click dead zone: not an area
                Assert.False(history.IsModified); Assert.DoesNotContain('*', window.Title!);
                Find<NumericUpDown>(window, "QuickMosaicStrength").Value = 20;
                await SelectMosaic(window);
                var mosaic = Assert.Single(history.Edits);
                Assert.Equal(EditKind.Mosaic, mosaic.Kind);
                Assert.Equal(new RegionEffectSettings(new PixelRect(16, 12, 32, 24), 20), mosaic.Region);
                Assert.StartsWith("*", window.Title);
                var target = Path.Combine(_root, "mosaic.png"); Assert.True(await window.SaveToAsync(target));
                var after = Pixels(target); var changed = 0;
                for (var y = 0; y < 48; y++) for (var x = 0; x < 64; x++)
                {
                    var same = before.AsSpan((y * 64 + x) * 4, 4).SequenceEqual(after.AsSpan((y * 64 + x) * 4, 4));
                    if (x < 16 || x >= 48 || y < 12 || y >= 36) Assert.True(same, $"Unselected pixel {x},{y} changed");
                    else if (!same) changed++;
                }
                Assert.True(changed > 0); Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally { await Discard(window); window.Close(); }
            return 0;
        });

    [Fact]
    public Task SaveOverwritesTheOriginalAfterOneConfirmationAndTheLeaveQuestionSavesDirectly()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var next = Source("b.bmp"); var hash = SHA256.HashData(File.ReadAllBytes(source)); var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, source); await ViewerUi.Until(() => window.Actions.CanExecute("nav.next"));
                Assert.True(await window.Actions.ExecuteAsync("edit.mosaic"));
                await ViewerUi.Settle();
                var save = Find<Button>(window, "QuickSave"); Assert.False(save.IsEnabled); // nothing to save yet
                Assert.True(await window.Actions.ExecuteAsync("edit.rotateCw"));
                await ViewerUi.Until(() => !ViewerUi.Field<bool>(window, "_quickBusy") && save.IsEnabled);

                await Click(save); await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                var question = window.OwnedWindows.Single();
                Assert.Contains("원본 파일 a.bmp", Find<TextBlock>(question, "ChoiceMessage").Text);
                await Click(Find<Button>(question, "ChoiceButton1"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0 && save.IsEnabled);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source))); Assert.StartsWith("*", window.Title);

                await Click(save); await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await Click(Find<Button>(window.OwnedWindows.Single(), "ChoiceButton0"));
                await ViewerUi.Until(() => !ViewerUi.Control<Border>(window, "QuickEditHost").IsVisible && !window.Title!.StartsWith('*')
                    && ViewerUi.Field<ImagePixelSize>(window, "_imageSize") == new ImagePixelSize(48, 64));
                Assert.Equal(source, ViewerUi.Field<string>(window, "_shownPath"));
                using (var saved = ImageDecoder.Decode(source, TestContext.Current.CancellationToken))
                { Assert.Equal(ImageFileFormat.Bmp, saved.Format); Assert.Equal(new ImagePixelSize(48, 64), saved.Size); }

                // The unsaved-edit question names the overwrite, so its Save writes the source without a second question.
                Assert.True(await window.Actions.ExecuteAsync("edit.rotateCcw"));
                await ViewerUi.Until(() => !ViewerUi.Field<bool>(window, "_quickBusy") && window.Title!.StartsWith('*'));
                var navigating = window.Actions.ExecuteAsync("nav.next"); await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                question = window.OwnedWindows.Single();
                Assert.Contains("원본 파일을 덮어쓰며", Find<TextBlock>(question, "ChoiceMessage").Text);
                await Click(Find<Button>(question, "ChoiceButton0")); await navigating;
                await ViewerUi.Until(() => ViewerUi.Field<string>(window, "_shownPath") == next && !ViewerUi.Field<bool>(window, "_quickBusy"));
                Assert.Empty(window.OwnedWindows);
                using var restored = ImageDecoder.Decode(source, TestContext.Current.CancellationToken);
                Assert.Equal(new ImagePixelSize(64, 48), restored.Size);
            }
            finally { await Discard(window); window.Close(); }
            return 0;
        });

    [Fact]
    public Task NavigationCanCancelOrDiscardAndDiscardDoesNotAnnounceASave()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var next = Source("b.bmp"); var hash = SHA256.HashData(File.ReadAllBytes(source)); var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, source); await ViewerUi.Until(() => window.Actions.CanExecute("nav.next"));
                Assert.True(await window.Actions.ExecuteAsync("edit.rotateCw"));
                await window.Actions.ExecuteAsync("nav.next"); await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await Click(Find<Button>(window.OwnedWindows.Single(), "ChoiceButton2"));
                await ViewerUi.Until(() => !ViewerUi.Field<bool>(window, "_quickAsking"));
                Assert.Equal(source, ViewerUi.Field<string>(window, "_shownPath")); Assert.StartsWith("*", window.Title);
                await window.Actions.ExecuteAsync("nav.next"); await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await Click(Find<Button>(window.OwnedWindows.Single(), "ChoiceButton1"));
                await ViewerUi.Until(() => ViewerUi.Field<string>(window, "_shownPath") == next && !ViewerUi.Field<bool>(window, "_quickBusy"));
                Assert.False(ViewerUi.Control<Border>(window, "StatusBanner").IsVisible);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally { await Discard(window); window.Close(); }
            return 0;
        });

    [Fact]
    public Task ClosingCanCancelAndDiscardReleasesTheSnapshotWithoutSaving()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var hash = SHA256.HashData(File.ReadAllBytes(source)); var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, source); await window.Actions.ExecuteAsync("edit.rotateCw");
                var snapshot = ViewerUi.Field<ImageEditorSession>(window, "_quickSession").SourcePath;
                window.Close(); await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await Click(Find<Button>(window.OwnedWindows.Single(), "ChoiceButton2")); Assert.True(window.IsVisible);
                window.Close(); await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await Click(Find<Button>(window.OwnedWindows.Single(), "ChoiceButton1")); await ViewerUi.Until(() => !window.IsVisible);
                Assert.False(File.Exists(snapshot)); Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally { if (window.IsVisible) { await Discard(window); window.Close(); } }
            return 0;
        });

    [Fact]
    public Task ChangedOriginalIsNeverOverwrittenButItsSnapshotCanStillBeSavedElsewhere()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, source); await window.Actions.ExecuteAsync("edit.rotateCw");
                await File.WriteAllBytesAsync(source, [.. File.ReadAllBytes(source), 0], TestContext.Current.CancellationToken);
                var changed = SHA256.HashData(File.ReadAllBytes(source));
                Assert.False(await window.SaveToAsync(source, sourceOverwriteConfirmed: true));
                Assert.Equal(changed, SHA256.HashData(File.ReadAllBytes(source)));
                var target = Path.Combine(_root, "new.png"); Assert.True(await window.SaveToAsync(target));
                using var decoded = ImageDecoder.Decode(target, TestContext.Current.CancellationToken);
                Assert.Equal(new ImagePixelSize(48, 64), decoded.Size); Assert.Equal(changed, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally { await Discard(window); window.Close(); }
            return 0;
        });
}
