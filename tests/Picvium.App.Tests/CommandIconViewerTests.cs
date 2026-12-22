using Avalonia.Controls;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.Core.Settings;

namespace Picvium.App.Tests;

public sealed class CommandIconViewerTests
{
    [Fact]
    public Task DialogIconsAreAssignedDistinctAndSurviveAllNineLanguages()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-command-icons-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            using (var seed = new SettingsStore(paths))
            {
                await seed.LoadAsync(TestContext.Current.CancellationToken);
                await seed.SaveAsync(new() { Toolbar = new() { CommandIds = ["file.open", "file.openFolder", "app.settings"] } }, TestContext.Current.CancellationToken);
            }
            var window = ViewerUi.Show(640, 480);
            try
            {
                await window.InitializePreferencesAsync(paths);
                await window.IconThemeLoading!;
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                await ViewerUi.Settle();
                ViewerUi.SaveFrame(window, "command-icons-toolbar-default");
                Assert.NotNull(window.Icon);
                var appIcon = Bytes(window.Icon);
                foreach (var language in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
                {
                    await LanguageService.ApplyAsync(language);
                    var icons = new List<byte[]>();
                    foreach (var action in new[] { "app.settings", "app.customizeToolbar", "app.commandPalette", "help.about" })
                    {
                        var pending = window.Actions.ExecuteAsync(action);
                        await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                        var dialog = window.OwnedWindows[0];
                        await ViewerUi.Settle();
                        Assert.NotNull(dialog.Icon);
                        var bytes = Bytes(dialog.Icon);
                        if (ViewerUi.NativeDesktop) Assert.True(bytes.Length > 100, $"{action}: empty native icon");
                        if (action == "help.about")
                        {
                            Assert.Equal(appIcon, bytes);
                            Assert.Contains(typeof(MainWindow).Assembly.GetName().Version!.ToString(3), dialog.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "AboutVersion").Text);
                        }
                        else if (ViewerUi.NativeDesktop)
                        {
                            Assert.NotEqual(appIcon, bytes);
                            Assert.DoesNotContain(icons, previous => previous.SequenceEqual(bytes));
                            icons.Add(bytes);
                        }
                        if (ViewerUi.NativeDesktop) Platform.NativeWindowIcons.AssertAssigned(dialog);
                        if (ViewerUi.NativeDesktop && language == "ko" && Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY") is { } report)
                            File.WriteAllBytes(Path.Combine(report, "native-icon-" + action + ".png"), bytes);
                        ViewerUi.SaveFrame(dialog, "command-icons-" + action + "-" + language);
                        dialog.Close();
                        await pending;
                    }
                }
                foreach (var action in new[] { "edit.resize", "help.shortcuts" })
                {
                    var pending = window.Actions.ExecuteAsync(action);
                    await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                    var dialog = window.OwnedWindows[0];
                    Assert.NotNull(dialog.Icon);
                    if (ViewerUi.NativeDesktop) Platform.NativeWindowIcons.AssertAssigned(dialog);
                    dialog.Close(); await pending;
                }
                var choice = ChoiceDialog.ShowAsync(window, "Confirm", "Message", ["OK"], 0, 0);
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                Assert.NotNull(window.OwnedWindows[0].Icon);
                Assert.Equal(appIcon, Bytes(window.OwnedWindows[0].Icon!));
                if (ViewerUi.NativeDesktop) Platform.NativeWindowIcons.AssertAssigned(window.OwnedWindows[0]);
                window.OwnedWindows[0].Close(); await choice;
                if (OperatingSystem.IsWindows())
                {
                    var association = FileAssociationsWindow.ShowAsync(window);
                    await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                    Assert.NotNull(window.OwnedWindows[0].Icon);
                    if (ViewerUi.NativeDesktop) Platform.NativeWindowIcons.AssertAssigned(window.OwnedWindows[0]);
                    window.OwnedWindows[0].Close(); await association;
                }
            }
            finally
            {
                foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                window.Close(); await LanguageService.ApplyAsync("ko");
                await ViewerUi.Until(() => !window.IsVisible);
                Directory.Delete(folder, true);
            }
            return 0;
        });

    private static byte[] Bytes(WindowIcon icon)
    {
        using var stream = new MemoryStream();
        icon.Save(stream);
        return stream.ToArray();
    }
}
