using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ImageMagick;
using Picvium.App.Localization;
using Picvium.Core.Commands;
using Picvium.Core.Imaging;
using Picvium.Core.Settings;
using Picvium.App.Platform;
using Picvium.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Upscale;

namespace Picvium.App.Tests;

// T5A-03: the AI upscale command and dialog through the real MainWindow, with an in-process fake engine (no GPU).
public sealed class AiUpscaleViewerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-upscale-").FullName;
    private static readonly Task<VulkanStatus> Gpu = Task.FromResult(new VulkanStatus(VulkanSupport.Available, VulkanIssue.None, ["Test GPU"]));

    public AiUpscaleViewerTests() => File.Copy(ViewerUi.Fixture("pillow.bmp"), Path.Combine(_folder, "a.bmp")); // 64x48 quadrants

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public Task TheCommandRemainsInTheMenuAndCustomToolbarAndOpensTheDialog()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1200, 800);
            try
            {
                var menu = ViewerUi.Control<MenuItem>(window, "AiUpscaleMenu");
                Assert.Equal(AiUpscaler.IsPlatformSupported, menu.IsVisible);
                Assert.DoesNotContain("ai.upscale", ToolbarLayout.DefaultIds);
                if (!AiUpscaler.IsPlatformSupported) return 0;
                var paths = ViewerUi.UserPaths(Path.Combine(_folder, "preferences"));
                using (var store = new SettingsStore(paths))
                {
                    await store.LoadAsync(TestContext.Current.CancellationToken);
                    await store.SaveAsync(new() { Toolbar = new() { CommandIds = [.. ToolbarLayout.DefaultIds, "ai.upscale"] } }, TestContext.Current.CancellationToken);
                }
                await window.InitializePreferencesAsync(paths);
                Assert.False(window.Actions.CanExecute("ai.upscale")); // nothing shown yet
                await ViewerUi.Open(window, Path.Combine(_folder, "a.bmp"));
                await ViewerUi.Settle();
                Assert.True(menu.IsEnabled);
                var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AiUpscaleButton");
                Assert.True(button.IsVisible && button.IsEnabled);
                Assert.Equal("AI 업스케일", Avalonia.Automation.AutomationProperties.GetName(button)?.TrimEnd('…'));
                var running = window.Actions.ExecuteAsync("ai.upscale");
                var dialog = await Dialog(window);
                Assert.Equal("AiUpscaleWindow", dialog.Name);
                var size = Find<TextBlock>(dialog, "UpscaleSize").Text!;
                Assert.Contains("64 × 48", size);
                Assert.Contains("256 × 192", size); // 4× by default
                Assert.False(string.IsNullOrEmpty(Find<TextBlock>(dialog, "UpscaleDevice").Text));
                ViewerUi.Click(Find<Button>(dialog, "UpscaleClose"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
                await running;
            }
            finally { window.Close(); await ViewerUi.Until(() => !window.IsVisible); }
            return 0;
        });

    [Fact]
    public Task AFakeEngineRunShowsProgressAComparisonAndSavesANewFile()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1200, 800);
            var source = Path.Combine(_folder, "a.bmp");
            var hash = SHA256.HashData(File.ReadAllBytes(source));
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            AiUpscaleRunner run = async (model, scale, progress, token) =>
            {
                progress.Report(new UpscaleProgress(UpscaleStage.Inferring, 1, 1, 0.5));
                await gate.Task.WaitAsync(token);
                ImagingEngine.EnsureInitialized();
                using var image = new MagickImage(source);
                return await AiUpscaler.UpscaleAsync(image, model, scale, new NearestEngine(), null, token);
            };
            try
            {
                var shown = AiUpscaleWindow.ShowAsync(window, source, new ImagePixelSize(64, 48), AiUpscaleSupport.Available, Gpu, run, _ => 90,
                    protectedOriginal: source);
                var dialog = await Dialog(window);
                Assert.Equal("GPU: Test GPU", Find<TextBlock>(dialog, "UpscaleDevice").Text);
                var start = Find<Button>(dialog, "UpscaleStart");
                var save = Find<Button>(dialog, "UpscaleSave");
                var status = Find<TextBlock>(dialog, "UpscaleStatus");
                Assert.True(start.IsEnabled);
                Assert.False(save.IsEnabled);
                ViewerUi.Click(Find<RadioButton>(dialog, "UpscaleScale2"));
                Assert.Contains("128 × 96", Find<TextBlock>(dialog, "UpscaleSize").Text);
                ViewerUi.Click(start);
                await ViewerUi.Until(() => status.Text == "AI 처리 중 · 단계 1/1 · 50%");
                Assert.False(start.IsEnabled);
                Assert.False(Find<RadioButton>(dialog, "UpscaleScale4").IsEnabled);
                Assert.Equal(L.T("common.cancel"), Find<Button>(dialog, "UpscaleClose").Content);
                gate.SetResult();
                await ViewerUi.Until(() => save.IsEnabled && Find<Grid>(dialog, "UpscaleCompare").IsVisible);
                Assert.StartsWith("완료: 128 × 96", status.Text);
                Assert.EndsWith("Fake GPU", status.Text);
                // 100% crops: 256 / 2 = 128 source pixels wanted, the whole 64×48 source fits.
                var before = Assert.IsAssignableFrom<Bitmap>(Find<Image>(dialog, "UpscaleBefore").Source);
                var after = Assert.IsAssignableFrom<Bitmap>(Find<Image>(dialog, "UpscaleAfter").Source);
                Assert.Equal(new PixelSize(128, 96), before.PixelSize);
                Assert.Equal(new PixelSize(128, 96), after.PixelSize);
                Assert.Equal([255, 0, 0, 255], ViewerUi.Pixel(after, 16, 16)); // red quadrant
                ViewerUi.SaveFrame(dialog, "ai-upscale-dialog-result");
                // Another scale discards the result; the original is untouched throughout.
                ViewerUi.Click(Find<RadioButton>(dialog, "UpscaleScale4"));
                Assert.False(save.IsEnabled);
                Assert.False(Find<Grid>(dialog, "UpscaleCompare").IsVisible);
                ViewerUi.Click(Find<RadioButton>(dialog, "UpscaleScale2"));
                ViewerUi.Click(start);
                await ViewerUi.Until(() => save.IsEnabled);
                var target = Path.Combine(_folder, "a_upscaled_2x.png");
                Assert.False(await ((AiUpscaleWindow)dialog).SaveToAsync(source));
                Assert.Equal(L.T("save.keepSource"), status.Text);
                Assert.True(await ((AiUpscaleWindow)dialog).SaveToAsync(target));
                Assert.Equal(target, await shown);
                using (var saved = new MagickImage(target))
                {
                    Assert.Equal((128u, 96u), (saved.Width, saved.Height));
                    Assert.Null(saved.GetExifProfile());
                }
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
            }
            return 0;
        });

    [Fact]
    public Task LimitsMissingGpuFailuresAndCancellationKeepTheDialogUsable()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1200, 800);
            var source = Path.Combine(_folder, "a.bmp");
            UpscaleException? failure = new UpscaleException(UpscaleFailure.EngineFailed, "engine exit 1", "invalid gpu device");
            AiUpscaleRunner run = async (_, _, _, token) =>
            {
                if (failure is { } error) throw error;
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException("unreachable");
            };
            try
            {
                // No Vulkan GPU: the reason is shown and the run cannot start.
                var shown = AiUpscaleWindow.ShowAsync(window, source, new ImagePixelSize(64, 48), AiUpscaleSupport.Available,
                    Task.FromResult(new VulkanStatus(VulkanSupport.Unavailable, VulkanIssue.NoDevice, [])), run, _ => 90);
                var dialog = await Dialog(window);
                Assert.Equal(L.T("upscale.gpu.noDevice"), Find<TextBlock>(dialog, "UpscaleDevice").Text);
                Assert.False(Find<Button>(dialog, "UpscaleStart").IsEnabled);
                dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Assert.Null(await shown);

                // Missing engine files, and a source over the 48 MP working limit.
                shown = AiUpscaleWindow.ShowAsync(window, source, new ImagePixelSize(2000, 2000), AiUpscaleSupport.EngineMissing, Gpu, run, _ => 90);
                dialog = await Dialog(window);
                Assert.Equal(L.T("upscale.engineMissing"), Find<TextBlock>(dialog, "UpscaleDevice").Text);
                Assert.Equal(L.T("upscale.tooLarge"), Find<TextBlock>(dialog, "UpscaleSize").Text);
                Assert.False(Find<Button>(dialog, "UpscaleStart").IsEnabled);
                dialog.Close();
                Assert.Null(await shown);

                // An engine failure is reported; then a cancelled run; the dialog stays open for another try.
                shown = AiUpscaleWindow.ShowAsync(window, source, new ImagePixelSize(64, 48), AiUpscaleSupport.Available, Gpu, run, _ => 90);
                dialog = await Dialog(window);
                var start = Find<Button>(dialog, "UpscaleStart");
                var status = Find<TextBlock>(dialog, "UpscaleStatus");
                ViewerUi.Click(start);
                await ViewerUi.Until(() => status.Text == L.T("upscale.failed.engine"));
                Assert.True(start.IsEnabled);
                failure = null;
                ViewerUi.Click(start);
                await ViewerUi.Until(() => !start.IsEnabled);
                ViewerUi.Click(Find<Button>(dialog, "UpscaleClose")); // cancels the run, keeps the dialog
                await ViewerUi.Until(() => status.Text == L.T("upscale.cancelled"));
                Assert.Single(window.OwnedWindows);
                Assert.True(start.IsEnabled);
                ViewerUi.Click(Find<Button>(dialog, "UpscaleClose"));
                Assert.Null(await shown);
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
            }
            return 0;
        });

    // Opt-in (PICVIUM_GPU_TESTS=1): the whole path through the main window with the real engine in lib/realesrgan.
    [Fact]
    public Task TheRealEngineUpscalesTheShownImageAndTheSavedFileIsShown()
        => ViewerUi.Run(async () =>
        {
            if (Environment.GetEnvironmentVariable("PICVIUM_GPU_TESTS") != "1" || AiUpscaler.Support != AiUpscaleSupport.Available) return 0;
            var window = ViewerUi.Show(1200, 800);
            var source = Path.Combine(_folder, "a.bmp");
            var hash = SHA256.HashData(File.ReadAllBytes(source));
            try
            {
                await ViewerUi.Open(window, source);
                await ViewerUi.Settle();
                var running = window.Actions.ExecuteAsync("ai.upscale");
                var dialog = await Dialog(window);
                var save = Find<Button>(dialog, "UpscaleSave");
                ViewerUi.Click(Find<Button>(dialog, "UpscaleStart"));
                var deadline = DateTime.UtcNow.AddSeconds(25);
                while (!save.IsEnabled && DateTime.UtcNow < deadline) await Task.Delay(50);
                Assert.True(save.IsEnabled, Find<TextBlock>(dialog, "UpscaleStatus").Text);
                Assert.StartsWith("완료: 256 × 192", Find<TextBlock>(dialog, "UpscaleStatus").Text);
                var target = Path.Combine(_folder, "a_upscaled_4x.png");
                Assert.True(await ((AiUpscaleWindow)dialog).SaveToAsync(target));
                await running;
                await ViewerUi.Until(() => window.Title == "a_upscaled_4x.png - Picvium");
                Assert.StartsWith("256 × 192", ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
            }
            return 0;
        });

    private static T Find<T>(Window dialog, string name) where T : Control
        => dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ClosingAtAnInferenceOrComparisonBoundaryReleasesTheResult(bool closeAtComparison)
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(1200, 800);
            var gate = new TaskCompletionSource<UpscaledImage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var shown = AiUpscaleWindow.ShowAsync(owner, Path.Combine(_folder, "a.bmp"), new ImagePixelSize(64, 48),
                AiUpscaleSupport.Available, Gpu, (_, _, _, _) => gate.Task, _ => 90);
            var dialog = await Dialog(owner);
            UpscaledImage? result = null;
            try
            {
                if (closeAtComparison)
                    Find<TextBlock>(dialog, "UpscaleStatus").PropertyChanged += (_, e) =>
                    {
                        if (e.Property == TextBlock.TextProperty && Find<TextBlock>(dialog, "UpscaleStatus").Text?.StartsWith("완료:") == true)
                            dialog.Close();
                    };
                var running = (Task)typeof(AiUpscaleWindow).GetMethod("StartAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(dialog, null)!;
                if (!closeAtComparison) dialog.Close();
                ImagingEngine.EnsureInitialized();
                var image = new MagickImage();
                image.ReadPixels(new byte[256 * 192 * 3], new PixelReadSettings(256, 192, StorageType.Char, PixelMapping.RGB));
                result = new UpscaledImage(image,
                    UpscalePlan.Create(new ImagePixelSize(64, 48), 4)!, UpscaleModel.Photo, ["Fake GPU"], TimeSpan.Zero, new byte[64 * 48 * 4]);
                gate.SetResult(result); // also covers an engine that returns despite cancellation
                await running;
                Assert.Null(await shown);
                Assert.Throws<ObjectDisposedException>(() => result.CopyBgraTo(1, 256 * 4, CancellationToken.None));
                Assert.Null(Find<Image>(dialog, "UpscaleBefore").Source);
                Assert.Null(Find<Image>(dialog, "UpscaleAfter").Source);
            }
            finally { result?.Dispose(); dialog.Close(); owner.Close(); }
            return 0;
        });

    private static async Task<Window> Dialog(MainWindow window)
    {
        await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
        await ViewerUi.Settle();
        return window.OwnedWindows[0];
    }

    /// <summary>Writes a nearest-neighbour 4× enlargement, like a well-behaved engine.</summary>
    private sealed class NearestEngine : IUpscaleEngine
    {
        public Task<IReadOnlyList<string>> InferAsync(string input, string output, UpscaleModel model, ImagePixelSize size,
            string workspace, Action<double> progress, CancellationToken token)
        {
            using var image = new MagickImage(input);
            image.FilterType = FilterType.Point;
            image.Resize(new MagickGeometry(image.Width * 4, image.Height * 4) { IgnoreAspectRatio = true });
            image.Write(output, MagickFormat.Png);
            return Task.FromResult<IReadOnlyList<string>>(["Fake GPU"]);
        }
    }
}
