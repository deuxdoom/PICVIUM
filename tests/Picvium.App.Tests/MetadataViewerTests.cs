using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Picvium.App.Platform;
using Picvium.Core.Settings;

namespace Picvium.App.Tests;

public sealed class MetadataViewerTests
{
    private static T Find<T>(Picvium.App.MainWindow window, string name) where T : Control
        => window.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);
    private static string? Value(Picvium.App.MainWindow window, string name) => Find<SelectableTextBlock>(window, "Metadata" + name + "Value").Text;

    [Fact]
    public Task SidebarToolbarMenuSearchGpsAndMinimumWidthUseActualSourceValues()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("metadata-independent.jpg"));
                await ViewerUi.Settle();
                Assert.False(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                ViewerUi.Click(ViewerUi.Control<Button>(window, "MetadataButton"));
                await ViewerUi.Settle();
                Assert.True(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                Assert.True(ViewerUi.Control<MenuItem>(window, "MetadataMenu").IsChecked);
                Assert.Equal("Independent model", Value(window, "Model"));
                Assert.Equal("1/125 s", Value(window, "Exposure"));
                Assert.Equal("f/2.8", Value(window, "Aperture"));
                Assert.Equal("800", Value(window, "Iso"));
                Assert.Equal("-0.33 eV", Value(window, "Bias"));
                Assert.Contains("+09:00", Value(window, "Captured"));
                Assert.Contains("-05:30", Value(window, "Digitized"));
                Assert.Equal("64 × 48", Value(window, "SourceSize"));
                Assert.Equal("48 × 64", Value(window, "DisplaySize"));
                Assert.Equal("6 · 화면에 보정됨", Value(window, "Orientation"));
                Assert.Contains("sRGB", Value(window, "Icc"));
                var gps = Find<Expander>(window, "MetadataGps");
                Assert.False(gps.IsExpanded);
                Assert.DoesNotContain("37.", gps.Header?.ToString());
                Assert.False(Find<SelectableTextBlock>(window, "MetadataLatitudeValue").IsEffectivelyVisible);
                Find<SelectableTextBlock>(window, "MetadataModelValue").Focus();
                var commands = 0;
                window.Actions.StateChanged += (_, _) => commands++;
                ViewerUi.Key(window, Key.Right);
                Assert.Equal(0, commands); // metadata text selection owns arrows/copy, never viewer navigation
                Assert.Equal("metadata-independent.jpg", ViewerUi.Control<TextBlock>(window, "FileNameText").Text);
                ViewerUi.SaveFrame(window, "metadata-independent-wide");
                Find<TextBox>(window, "MetadataSearch").Text = "셔터";
                await ViewerUi.Settle();
                Assert.Equal(1, Find<Expander>(window, "MetadataCamera").GetVisualDescendants().OfType<SelectableTextBlock>().Count(t => t.IsEffectivelyVisible));
                Assert.False(gps.IsExpanded);
                Find<TextBox>(window, "MetadataSearch").Text = "";
                window.Width = 640; window.Height = 650;
                await ViewerUi.Settle();
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var panel = ViewerUi.Control<Border>(window, "MetadataHost");
                Assert.True(host.Bounds.Width >= 320);
                Assert.True(panel.Bounds.Right <= window.ClientSize.Width + 1);
                Assert.True(panel.Bounds.Height <= window.ClientSize.Height);
                ViewerUi.SaveFrame(window, "metadata-minimum-width");
                var canvasWidth = host.Bounds.Width;
                // Close is a real command, then reopen by shortcut and by menu.
                ViewerUi.Click(Find<Button>(window, "MetadataClose"));
                await ViewerUi.Settle();
                Assert.True(host.Bounds.Width > canvasWidth);
                ViewerUi.Key(window, Key.I, KeyModifiers.Control);
                await ViewerUi.Settle();
                Assert.True(panel.IsVisible);
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ViewMenu"));
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "MetadataMenu"));
                await ViewerUi.Settle();
                Assert.False(panel.IsVisible);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task NavigationPagesCancelledLoadsAndFullScreenNeverMixMetadata()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            try
            {
                await window.Actions.ExecuteAsync("panel.metadata");
                await ViewerUi.Open(window, ViewerUi.Fixture("metadata-independent.jpg"));
                Find<Expander>(window, "MetadataGps").IsExpanded = true;
                await ViewerUi.Settle();
                Find<ScrollViewer>(window, "MetadataScroll").ScrollToEnd();
                await ViewerUi.Settle();
                Assert.Equal("37.497903°", Value(window, "Latitude"));
                ViewerUi.SaveFrame(window, "metadata-gps-file-properties");
                var older = ViewerUi.Open(window, ViewerUi.Fixture("metadata-independent.jpg"));
                var latest = ViewerUi.Open(window, ViewerUi.Fixture("metadata-none.jpg"));
                await Task.WhenAll(older, latest);
                await ViewerUi.Settle();
                Assert.Equal("-", Value(window, "Model"));
                Assert.Equal("-", Value(window, "Captured"));
                Assert.Equal("-", Value(window, "Latitude"));
                Assert.False(Find<Expander>(window, "MetadataGps").IsExpanded);
                Assert.EndsWith("metadata-none.jpg", Value(window, "Path"));
                ViewerUi.SaveFrame(window, "metadata-empty-exif");
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow-3page.tif"));
                Find<Expander>(window, "MetadataGps").IsExpanded = true;
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow-3page.tif"), page: 1);
                Assert.False(Find<Expander>(window, "MetadataGps").IsExpanded);
                Assert.Equal("-", Value(window, "Exposure"));
                Assert.Equal("TIFF", Value(window, "Format"));
                // Use actual navigation through the registry.
                await ViewerUi.Open(window, ViewerUi.Fixture("metadata-independent.jpg"));
                ViewerUi.Key(window, Key.Right);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "FileNameText").Text != "metadata-independent.jpg");
                await ViewerUi.Settle();
                Assert.Equal(ViewerUi.Control<TextBlock>(window, "FileNameText").Text, Path.GetFileName(Value(window, "Path")));
                Assert.False(Find<Expander>(window, "MetadataGps").IsExpanded);
                await window.Actions.ExecuteAsync("view.fullScreen");
                await ViewerUi.Settle();
                Assert.False(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                Assert.True(ViewerUi.Control<MenuItem>(window, "MetadataMenu").IsChecked);
                await window.Actions.ExecuteAsync("view.fullScreen");
                await ViewerUi.Settle();
                Assert.True(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task EveryLaunchClosesEvenPreviouslyOpenSidebarAndPreservesOtherPreferences()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-metadata-settings-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            paths.EnsureSettingsDirectory();
            const string original = "{\"schemaVersion\":1,\"viewer\":{\"smooth\":true}}";
            File.WriteAllText(Path.Combine(paths.SettingsDirectory, "settings.ini"), original);
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths);
                Assert.Equal(new[] { Path.Combine(paths.SettingsDirectory, "settings.ini") }, Directory.GetFiles(paths.SettingsDirectory));
                ViewerUi.Key(window, Key.I, KeyModifiers.Control);
                await ViewerUi.Open(window, ViewerUi.Fixture("metadata-independent.jpg"));
                Find<Expander>(window, "MetadataGps").IsExpanded = true;
                window.Close(); await ViewerUi.Until(() => !window.IsVisible);
                window = ViewerUi.Show(); await window.InitializePreferencesAsync(paths);
                await ViewerUi.Open(window, ViewerUi.Fixture("metadata-independent.jpg"));
                Assert.False(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                Assert.False(ViewerUi.Control<MenuItem>(window, "MetadataMenu").IsChecked);
                Assert.True(ViewerUi.Control<CheckBox>(window, "SmoothCheck").IsChecked);
                ViewerUi.SaveFrame(window, "metadata-startup-closed");
                Assert.False(Find<Expander>(window, "MetadataGps").IsExpanded);
                ViewerUi.Key(window, Key.OemComma, KeyModifiers.Control);
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await ViewerUi.Settle();
                var dialog = window.OwnedWindows[0];
                Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<CheckBox>(), c => c.Name == "SettingsMetadata");
                ViewerUi.Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SettingsApply"));
                await ViewerUi.Until(() => window.Actions.CanExecute("app.settings"));
                Assert.False(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                ViewerUi.Key(window, Key.I, KeyModifiers.Control);
                await ViewerUi.Until(() => ViewerUi.Control<Border>(window, "MetadataHost").IsVisible && window.Actions.CanExecute("app.settings"));
                ViewerUi.Key(window, Key.I, KeyModifiers.Control);
                await ViewerUi.Settle();
                Assert.False(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                window.Close(); await ViewerUi.Until(() => !window.IsVisible);
                using var store = new SettingsStore(paths);
                Assert.False((await store.LoadAsync(TestContext.Current.CancellationToken)).Settings.Metadata.ShowSidebar);
            }
            finally { window.Close(); await ViewerUi.Until(() => !window.IsVisible); Directory.Delete(folder, true); }
            return 0;
        });

    [Fact]
    public Task SamplePhotoShowsRealCameraAndFileInformationWithoutChangingSources()
        => ViewerUi.Run(async () =>
        {
            var files = Directory.GetFiles(Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE"));
            var before = files.ToDictionary(f => f, f => (Hash: SHA256.HashData(File.ReadAllBytes(f)), Modified: File.GetLastWriteTimeUtc(f)));
            var window = ViewerUi.Show();
            try
            {
                await window.Actions.ExecuteAsync("panel.metadata");
                foreach (var name in new[] { "SAMPLE_01.jpg", "SAMPLE_07.avif", "SAMPLE_09.png" })
                {
                    var path = Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE", name);
                    await ViewerUi.Open(window, path); await ViewerUi.Settle();
                    using var independent = new ImageMagick.MagickImage(path);
                    var model = independent.GetExifProfile()?.GetValue(ImageMagick.ExifTag.Model)?.Value?.Trim();
                    Assert.Equal(string.IsNullOrEmpty(model) ? "-" : model, Value(window, "Model"));
                    Assert.Equal(path, Value(window, "Path"));
                    Assert.False(Find<Expander>(window, "MetadataGps").IsExpanded);
                    ViewerUi.SaveFrame(window, "metadata-sample-" + Path.GetFileNameWithoutExtension(name));
                }
                foreach (var (file, original) in before)
                {
                    Assert.Equal(original.Hash, SHA256.HashData(File.ReadAllBytes(file)));
                    Assert.Equal(original.Modified, File.GetLastWriteTimeUtc(file));
                }
            }
            finally { window.Close(); }
            return 0;
        });
}
