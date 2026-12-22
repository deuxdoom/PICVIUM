using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Picvium.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Upscale;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorGpuWorkflowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-editor-gpu-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    // Explicit because this starts the installed Real-ESRGAN engine on the real Vulkan device.
    [Fact(Explicit = true)]
    public Task RealGpuUsesResizedAndPendingColorEditsPreservesAlphaAndReturnsTheSavedImage()
        => ViewerUi.Run(async () =>
        {
            Assert.Equal("1", Environment.GetEnvironmentVariable("PICVIUM_GPU_TESTS"));
            Assert.Equal(AiUpscaleSupport.Available, AiUpscaler.Support);
            var gpu = await VulkanProbe.DetectAsync(Path.Combine(AppContext.BaseDirectory, "Picvium.exe"),
                [VulkanProbe.Argument], TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.Equal(VulkanSupport.Available, gpu.Support); Assert.NotEmpty(gpu.Devices);
            TestContext.Current.TestOutputHelper?.WriteLine("Vulkan device: " + string.Join(", ", gpu.Devices));
            var source = Path.Combine(_folder, "input.png");
            using (var bitmap = new WriteableBitmap(new PixelSize(32, 24), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul))
            {
                using (var buffer = bitmap.Lock())
                {
                    var row = new byte[32 * 4];
                    for (var x = 0; x < 32; x++)
                    { row[x * 4] = 120; row[x * 4 + 1] = 100; row[x * 4 + 2] = 80; row[x * 4 + 3] = x < 4 ? (byte)0 : (byte)255; }
                    for (var y = 0; y < 24; y++) Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, row.Length);
                }
                bitmap.Save(source, PngBitmapEncoderOptions.Default);
            }
            var hash = SHA256.HashData(File.ReadAllBytes(source));
            var owner = ViewerUi.Show(); EditorWindow? editor = null; AiUpscaleWindow? ai = null;
            typeof(MainWindow).GetField("_vulkanCheck", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(owner, Task.FromResult(gpu));
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner); await Select(editor, "Resize");
                Find<NumericUpDown>(editor, "EditorResizeWidth").Value = 16;
                await Click(Find<Button>(editor, "EditorApplyResize"));
                await ViewerUi.Until(() => Find<TextBlock>(editor, "EditorDimensions").Text!.StartsWith("16 × 12"));
                await Select(editor, "Brightness"); Find<NumericUpDown>(editor, "EditorValueBrightness").Value = 20;
                await Click(Find<Button>(editor, "EditorBackButton"));
                await ViewerUi.Until(() => editor.OwnedWindows.Count == 1);
                await Click(Find<Button>(editor.OwnedWindows.Single(), "ChoiceButton0"));
                await ViewerUi.Until(() => Find<StackPanel>(editor, "EditorCatalog").IsVisible && Find<Button>(editor, "EditorSaveButton").IsEnabled);
                await Click(Find<Button>(editor, "EditorToolAiUpscale"));
                await ViewerUi.Until(() => editor.OwnedWindows.OfType<AiUpscaleWindow>().Any());
                ai = editor.OwnedWindows.OfType<AiUpscaleWindow>().Single();
                var start = Find<Button>(ai, "UpscaleStart"); var save = Find<Button>(ai, "UpscaleSave");
                await ViewerUi.Until(() => start.IsEnabled);
                var timer = Stopwatch.StartNew(); await Click(start);
                var deadline = DateTime.UtcNow.AddSeconds(45);
                while (!save.IsEnabled && DateTime.UtcNow < deadline) await Task.Delay(50);
                Assert.True(save.IsEnabled, Find<TextBlock>(ai, "UpscaleStatus").Text);
                Assert.StartsWith("완료: 64 × 48", Find<TextBlock>(ai, "UpscaleStatus").Text);
                TestContext.Current.TestOutputHelper?.WriteLine($"Editor to GPU completed in {timer.Elapsed.TotalSeconds:F2}s");
                ViewerUi.SaveFrame(ai, "editor-real-gpu-result");
                var target = Path.Combine(_folder, "edited-upscaled.png");
                Assert.True(await ai.SaveToAsync(target));
                await ViewerUi.Until(() => !editor.IsVisible && owner.Title!.StartsWith("edited-upscaled.png"));
                using var result = new Bitmap(target);
                Assert.Equal(new PixelSize(64, 48), result.PixelSize);
                Assert.Equal(0, ViewerUi.Pixel(result, 0, 0)[3]);
                var center = ViewerUi.Pixel(result, 32, 24);
                TestContext.Current.TestOutputHelper?.WriteLine("Saved center RGBA: " + string.Join(", ", center));
                Assert.InRange((int)center[0], 111, 151); Assert.InRange((int)center[1], 131, 171);
                Assert.InRange((int)center[2], 151, 191); Assert.Equal(255, center[3]);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
                ViewerUi.SaveFrame(owner, "editor-real-gpu-saved-viewer");
            }
            finally { ai?.Close(); if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });
}
