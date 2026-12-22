using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Batch;
using Picvium.Core.Localization;
using Picvium.Imaging;

namespace Picvium.App.Tests;

public sealed class BatchConvertViewerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-batch-ui-").FullName;
    private string P(string name) => Path.Combine(_folder, name);
    public BatchConvertViewerTests() => File.Copy(ViewerUi.Fixture("pillow.bmp"), P("원본.bmp"));
    public void Dispose() => Directory.Delete(_folder, true);
    private static T Find<T>(Window window, string name) where T : Control
        => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Fact]
    public Task CommandOpensWithoutAnImageAndOffersARealCustomToolbarAction()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(1200, 800);
            try
            {
                Assert.True(owner.Actions.CanExecute("batch.convert"));
                Assert.Equal("batch-convert-20", owner.Actions.Actions["batch.convert"].IconKey);
                Assert.True(ViewerUi.Control<MenuItem>(owner, "BatchConvertMenu").IsEnabled);
                var action = owner.Actions.ExecuteAsync("batch.convert");
                await ViewerUi.Until(() => owner.OwnedWindows.Count == 1);
                await ViewerUi.Settle();
                var dialog = Assert.IsType<BatchConvertWindow>(owner.OwnedWindows[0]);
                Assert.False(Find<Button>(dialog, "BatchStart").IsEnabled);
                Assert.Equal(L.T("batch.empty"), Find<TextBlock>(dialog, "BatchPreview").Text);
                Assert.Equal("일괄 변환", dialog.Title);
                await LanguageService.ApplyAsync("en");
                Assert.Equal("Batch Convert", dialog.Title);
                Assert.Equal("Add Files…", Find<Button>(dialog, "BatchAdd").Content);
                ViewerUi.Click(Find<Button>(dialog, "BatchClose"));
                await action;
            }
            finally { foreach (var w in owner.OwnedWindows.ToArray()) w.Close(); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task RealRunValidatesNamesShowsFailuresSkipsExistingFilesAndPreservesTheOriginal()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(1200, 800);
            BatchConvertWindow? dialog = null;
            var source = P("원본.bmp");
            var hash = SHA256.HashData(File.ReadAllBytes(source));
            File.WriteAllText(P("broken.png"), "broken");
            try
            {
                dialog = new BatchConvertWindow([source, P("broken.png"), source], _ => 76);
                var shown = dialog.ShowDialog(owner);
                await ViewerUi.Settle();
                var start = Find<Button>(dialog, "BatchStart");
                var output = Find<TextBox>(dialog, "BatchOutput");
                var files = Find<ListBox>(dialog, "BatchFiles");
                Assert.Equal(2, files.ItemCount);
                Assert.False(Find<NumericUpDown>(dialog, "BatchQuality").IsEnabled);
                Assert.Equal(P("converted"), Find<TextBox>(dialog, "BatchOutput").Text);
                await ViewerUi.Until(()=>start.IsEnabled);
                Assert.Contains("2개", Find<TextBlock>(dialog, "BatchPreview").Text);
                output.Text = "";
                await ViewerUi.Settle();
                Assert.False(start.IsEnabled);
                output.Text = P("converted");
                await ViewerUi.Until(()=>start.IsEnabled);
                Assert.DoesNotContain(dialog.GetVisualDescendants(), c => c.Name is "BatchPrefix" or "BatchSuffix" or "BatchNumber");
                ViewerUi.Click(start);
                await ViewerUi.Until(() => dialog.Result is not null);
                var result = dialog.Result!;
                Assert.Equal((1, 1, 0), (result.Succeeded, result.Failed, result.Skipped));
                Assert.Contains("성공 1 · 실패 1", Find<TextBlock>(dialog, "BatchStatus").Text);
                files.SelectedIndex = 1;
                await ViewerUi.Settle();
                Assert.Contains(L.T("batch.reason.UnsupportedFormat"), Find<TextBlock>(dialog, "BatchDetail").Text);
                ViewerUi.SaveFrame(dialog, "batch-results-ko");
                using (var saved = ImageDecoder.Decode(P("converted/원본.png"), CancellationToken.None))
                    Assert.Equal((64, 48), (saved.Size.Width, saved.Size.Height));
                ViewerUi.Click(start);
                await ViewerUi.Until(() => dialog.Result is not null && dialog.Result != result);
                Assert.Equal((0, 1, 1), (dialog.Result!.Succeeded, dialog.Result.Failed, dialog.Result.Skipped));
                files.SelectedIndex = 0;
                await ViewerUi.Settle();
                Assert.Contains(L.T("batch.reason.TargetExists"), Find<TextBlock>(dialog, "BatchDetail").Text);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
                Find<ComboBox>(dialog, "BatchFormat").SelectedIndex = 0;
                await ViewerUi.Settle();
                Assert.Equal(76, Find<NumericUpDown>(dialog, "BatchQuality").Value);
                Assert.True(Find<NumericUpDown>(dialog, "BatchQuality").IsEnabled);
                Assert.Equal(L.T("batch.jpegWarning"), Find<TextBlock>(dialog, "BatchWarning").Text);
                files.SelectedIndex = 1;
                ViewerUi.Click(Find<Button>(dialog, "BatchRemove"));
                Assert.Equal(1, files.ItemCount);
                ViewerUi.Click(Find<Button>(dialog, "BatchClose"));
                await shown;
            }
            finally { dialog?.Close(); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task WindowCloseCancelsTheWorkerAndWaitsForCleanupThenAllowsRetry()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(1200, 800);
            BatchConvertWindow? dialog = null;
            try
            {
                var sources = Enumerable.Range(0, 200).Select(i => P($"item-{i}.bmp")).ToArray();
                foreach (var path in sources) File.Copy(P("원본.bmp"), path);
                dialog = new BatchConvertWindow(sources, _ => 90);
                var shown = dialog.ShowDialog(owner);
                await ViewerUi.Settle();
                await ViewerUi.Until(()=>Find<Button>(dialog,"BatchStart").IsEnabled);
                ViewerUi.Click(Find<Button>(dialog, "BatchStart"));
                Assert.False(Find<Button>(dialog, "BatchAdd").IsEnabled);
                dialog.Close(); // native close requests cancellation, waits for the worker, keeps this window open
                await ViewerUi.Until(() => dialog.Result is not null);
                Assert.True(dialog.Result!.Cancelled);
                Assert.True(dialog.Result.Unprocessed > 0);
                Assert.Single(owner.OwnedWindows);
                Assert.True(Find<Button>(dialog, "BatchStart").IsEnabled);
                Assert.Equal(L.T("common.close"), Find<Button>(dialog, "BatchClose").Content);
                Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp", SearchOption.AllDirectories));
                ViewerUi.SaveFrame(dialog, "batch-cancelled-ko");
                ViewerUi.Click(Find<Button>(dialog, "BatchClose"));
                await shown;
            }
            finally { dialog?.Close(); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task AllNineLanguagesSwitchWhileOpenAndFitAtTheMinimumWidth()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(640, 400);
            var longName = new string('가', 40) + ".bmp";
            File.Copy(P("원본.bmp"), P(longName));
            File.WriteAllText(P("broken.png"), "broken");
            var dialog = new BatchConvertWindow([P(longName), P("broken.png")], _ => 90) { Width = 560, Height = 440 };
            var shown = dialog.ShowDialog(owner);
            try
            {
                foreach (var language in Languages.Supported)
                {
                    Find<ComboBox>(dialog, "BatchFormat").SelectedIndex = 1;
                    await LanguageService.ApplyAsync(language.Code);
                    Find<ComboBox>(dialog, "BatchFormat").SelectedIndex = 0; // longest warning shown
                    await ViewerUi.Settle();
                    Assert.Equal(L.T("batch.title"), dialog.Title);
                    VerifyButtonText(dialog, language.Code);
                    var form = Find<Grid>(dialog, "BatchOptions");
                    foreach (var child in form.Children)
                        Assert.True(child.Bounds.Right <= form.Bounds.Width + 1, $"{language.Code}: {child.Name} overflows the form");
                    VerifyCompactLayout(dialog, language.Code);
                    ViewerUi.SaveFrame(dialog, "batch-min-" + language.Code);
                    await ViewerUi.Until(()=>Find<Button>(dialog,"BatchStart").IsEnabled);
                ViewerUi.Click(Find<Button>(dialog, "BatchStart"));
                    await ViewerUi.Until(() => dialog.Result is not null);
                    Find<ListBox>(dialog, "BatchFiles").SelectedIndex = 1;
                    await ViewerUi.Settle();
                    VerifyCompactLayout(dialog, language.Code);
                    Assert.True(Find<Button>(dialog, "BatchOpenOutput").IsVisible, language.Code); // only laid out once a file succeeded
                    VerifyButtonText(dialog, language.Code);
                    Assert.Contains(L.T("batch.reason.UnsupportedFormat"), Find<TextBlock>(dialog, "BatchDetail").Text);
                    ViewerUi.SaveFrame(dialog, "batch-min-result-" + language.Code);
                    Directory.Delete(P("converted"), recursive: true); // otherwise the next language only skips the existing file
                }
            }
            finally { dialog.Close(); owner.Close(); }
            await shown;
            return 0;
        });

    private static void VerifyButtonText(Window dialog, string code)
    {
        // A hidden button keeps the bounds of its last layout, so only shown buttons say anything about fitting.
        foreach (var button in dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Name?.StartsWith("Batch") == true))
        {
            var text = button.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
            if (text is null) continue;
            var needed = new FormattedText(text.Text ?? "", System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, text.Typeface(), text.FontSize, Brushes.Black).Width;
            Assert.True(needed <= text.Bounds.Width + 1, $"{code}: {button.Name} {needed} > {text.Bounds.Width}");
        }
    }

    private static void VerifyCompactLayout(Window dialog, string code)
    {
        var layout = Find<Grid>(dialog, "BatchLayout");
        foreach (var child in layout.Children.Where(c => c.IsVisible))
        {
            Assert.True(child.Bounds.Top >= -1 && child.Bounds.Bottom <= layout.Bounds.Height + 1,
                $"{code}: {child.Name ?? child.GetType().Name} is cut off vertically");
            Assert.True(child.Bounds.Left >= -1 && child.Bounds.Right <= layout.Bounds.Width + 1,
                $"{code}: {child.Name ?? child.GetType().Name} is cut off horizontally");
        }
        var files = Find<ListBox>(dialog, "BatchFiles");
        Assert.True(files.Bounds.Height >= 64);
        foreach (var text in dialog.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.TextWrapping == TextWrapping.Wrap && !string.IsNullOrEmpty(t.Text)))
            Assert.True(text.TextLayout.Height <= text.Bounds.Height + 1,
                $"{code}: '{text.Text}' needs {text.TextLayout.Height}, has {text.Bounds.Height}");
    }
}

internal static class BatchTextMetrics
{
    internal static Typeface Typeface(this TextBlock text) => new(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
}
