using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Picvium.App.Localization;

namespace Picvium.App.Tests;

public sealed class RawViewerTests
{
    [Fact]
    public Task X3fUsesFullPixelsUnknownPrecisionAndImmediateLanguageChanges()
        => ViewerUi.Run(async () =>
        {
            if (!Picvium.Imaging.ImageFormats.Get(Picvium.Imaging.ImageFileFormat.SigmaX3f).IsAvailable) return 0;
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("hand-x3f-90.x3f"));
                Assert.Equal("RAW · X3F", ViewerUi.Control<TextBlock>(window, "FormatInfo").Text);
                Assert.Equal("48 × 64 (0.00 MP)", ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text);
                Assert.Equal(L.T("info.rawUnknownBits"), ViewerUi.Control<TextBlock>(window, "DepthInfo").Text);
                var bitmap = Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(window, "Viewer").Source);
                Assert.Equal((48, 64), (bitmap.PixelSize.Width, bitmap.PixelSize.Height));
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PositionInfo").Text == ViewerUi.FilePosition(ViewerUi.Fixture("hand-x3f-90.x3f")));
                await ViewerUi.Settle();
                ViewerUi.SaveFrame(window, "raw-x3f-wide");
                window.Width = 640;
                foreach (var language in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
                {
                    await LanguageService.ApplyAsync(language);
                    await ViewerUi.Settle();
                    Assert.Equal(L.T("info.rawUnknownBits"), ViewerUi.Control<TextBlock>(window, "DepthInfo").Text);
                    Assert.Equal("RAW · X3F", ViewerUi.Control<TextBlock>(window, "FormatInfo").Text);
                    InformationDateLayoutTests.VerifyOrderAndBounds(window);
                    ViewerUi.SaveFrame(window, "raw-x3f-" + language);
                }
            }
            finally { window.Close(); await LanguageService.ApplyAsync("ko"); }
            return 0;
        });

    [Fact]
    public Task RawShowsFullUprightPixelsStoredBitsAndMatchingThumbnailWithoutChangingSource()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-raw-ui-").FullName;
            var path = Path.Combine(folder, "raw-cfa12-preview.dng");
            File.Copy(ViewerUi.Fixture("raw-cfa12-preview.dng"), path);
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var modified = File.GetLastWriteTimeUtc(path);
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, path);
                Assert.Equal("48 × 64 (0.00 MP)", ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text);
                Assert.Equal("RAW · DNG", ViewerUi.Control<TextBlock>(window, "FormatInfo").Text);
                Assert.Equal(L.F("info.rawBits", 12), ViewerUi.Control<TextBlock>(window, "DepthInfo").Text);
                var bitmap = Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(window, "Viewer").Source);
                Assert.Equal((48, 64), (bitmap.PixelSize.Width, bitmap.PixelSize.Height));
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PositionInfo").Text == "[1/1]");
                ViewerUi.Key(window, Key.F, KeyModifiers.Control | KeyModifiers.Shift);
                var list = ViewerUi.Control<ListBox>(window, "ThumbnailList");
                await ViewerUi.Until(() => list.ItemsSource is not null);
                var item = Assert.Single(list.ItemsSource!.Cast<ThumbnailItem>());
                await ViewerUi.Until(() => item.Thumbnail is not null || item.Failed);
                Assert.False(item.Failed);
                Assert.Equal((12, 16), (item.Thumbnail!.PixelSize.Width, item.Thumbnail.PixelSize.Height)); // Embedded preview, no artificial enlargement.
                ViewerUi.SaveFrame(window, "raw-dng-wide");
                window.Width = 640;
                await ViewerUi.Settle();
                InformationDateLayoutTests.VerifyOrderAndBounds(window);
                ViewerUi.SaveFrame(window, "raw-dng-narrow");
                ViewerUi.Key(window, Key.F5);
                // The old information stays visible while F5 decodes on a worker. Wait for new pixels, then for the
                // refreshed filmstrip, so cleanup cannot race either reader of the source file.
                await ViewerUi.Until(() => !ReferenceEquals(bitmap, ViewerUi.Control<Image>(window, "Viewer").Source));
                await ViewerUi.Until(() => list.ItemsSource!.Cast<ThumbnailItem>().All(i => i.Thumbnail is not null || i.Failed));
                Assert.Equal("RAW · DNG", ViewerUi.Control<TextBlock>(window, "FormatInfo").Text);
                bitmap = Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(window, "Viewer").Source);
                Assert.Equal((48, 64), (bitmap.PixelSize.Width, bitmap.PixelSize.Height));
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
                Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
            }
            finally { window.Close(); Directory.Delete(folder, true); }
            return 0;
        });
}
