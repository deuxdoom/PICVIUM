using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Settings;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class AboutPreferencesUiTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-viewer-ui-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private static void FocusedKey(MainWindow owner, Key key)
        => (owner.FocusManager?.GetFocusedElement() as InputElement ?? owner)
            .RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });

    private static void TextFits(Control root)
    {
        foreach (var text in root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible
            && !string.IsNullOrEmpty(t.Text) && t.Bounds.Width > 0 && t.FindAncestorOfType<TextBox>() is null))
        {
            Assert.DoesNotContain("about.", text.Text!);
            // The space a line wraps at hangs past the edge without being drawn, so only the visible width counts.
            foreach (var line in text.TextLayout.TextLines)
                Assert.True(line.Width <= text.Bounds.Width + 0.5, $"{LanguageService.Current}: {text.Text} clipped ({line.Width}/{text.Bounds.Width})");
            Assert.True(text.TextLayout.Height <= text.Bounds.Height + 0.5, $"{LanguageService.Current}: {text.Text} cut off below ({text.TextLayout.Height}/{text.Bounds.Height})");
        }
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("ja")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("ru")]
    public Task BrandCardAndCompactSettingsFitTheWholeLanguageAtNarrowWidths(string language)
        => ViewerUi.Run(async () =>
        {
            await LanguageService.ApplyAsync(language);
            var owner = ViewerUi.Show(640, 600);
            try
            {
                var about = new AboutWindow(); var aboutClosed = about.ShowDialog(owner);
                await ViewerUi.Settle();
                Assert.NotNull(about.Icon);
                Assert.NotNull(Find<Image>(about, "AboutLogo").Source);
                Assert.NotNull(Find<Image>(about, "AboutWordmark").Source);
                Assert.Contains(typeof(MainWindow).Assembly.GetName().Version!.ToString(3), Find<TextBlock>(about, "AboutVersion").Text);
                Assert.DoesNotContain(about.GetVisualDescendants(), c => c.Name is "AboutComponents" or "AboutLicenses");
                TextFits(about); ViewerUi.SaveFrame(about, "about-brand-" + language);
                about.Width = 400; await ViewerUi.Settle(); TextFits(about);
                var support = Find<Button>(about, "AboutSupport");
                Assert.Equal(L.T("about.support"), support.GetVisualDescendants().OfType<TextBlock>().Single().Text);
                Assert.Equal(L.T("about.support"), Avalonia.Automation.AutomationProperties.GetName(support));
                Assert.Equal(L.T("about.supportTip"), ToolTip.GetTip(support));
                Assert.True(Find<Button>(about, "AboutHomepage").Bounds.Right <= support.Bounds.Left);
                Assert.True(support.Bounds.Right <= Find<Button>(about, "AboutClose").Bounds.Left);
                foreach (var name in new[] { "AboutLogo", "AboutWordmark", "AboutVersion", "AboutHomepage", "AboutSupport", "AboutClose" })
                {
                    var control = about.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);
                    var origin = control.TranslatePoint(new Point(0, 0), about)!.Value;
                    Assert.True(origin.X >= 0 && origin.Y >= 0);
                    var corner = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), about)!.Value;
                    Assert.True(corner.X <= about.ClientSize.Width + 1 && corner.Y <= about.ClientSize.Height + 1);
                }
                ViewerUi.SaveFrame(about, "about-brand-narrow-" + language);
                await Click(Find<Button>(about, "AboutClose")); await aboutClosed;

                var settings = SettingsWindow.ShowAsync(owner, new PicviumSettings(), true, null);
                await ViewerUi.Until(() => owner.OwnedWindows.Count == 1);
                var dialog = owner.OwnedWindows.Single(); dialog.Width = 440; dialog.Height = 440;
                await ViewerUi.Settle();
                foreach (var name in new[] { "SettingsLanguage", "Settingssort", "Settingsbackground", "SettingsopeningZoom",
                    "Settingswheel", "SettingsrawMode", "SettingsJpegSampling" })
                {
                    var box = Find<ComboBox>(dialog, name); box.BringIntoView(); await ViewerUi.Settle();
                    var width = box.Bounds.Width;
                    Assert.True(width + 32 < ((Control)box.Parent!).Bounds.Width, name + " still stretches across the form");
                    box.IsDropDownOpen = true; await ViewerUi.Settle();
                    var popup = box.GetVisualDescendants().OfType<Popup>().First(p => p.IsOpen);
                    if (popup.Child is Control child) TextFits(child);
                    if (name is "Settingssort" or "SettingsrawMode") ViewerUi.SaveComboPopup(box, name + "-" + language);
                    box.IsDropDownOpen = false;
                    var selected = box.SelectedIndex;
                    box.SelectedIndex = box.Items.Count - 1; await ViewerUi.Settle();
                    Assert.InRange(Math.Abs(width - box.Bounds.Width), 0, 0.5);
                    TextFits(box); box.SelectedIndex = selected;
                    if (name == "Settingsbackground") ViewerUi.SaveFrame(dialog, "settings-compact-" + language);
                }
                foreach (var name in new[] { "SettingsBackgroundColor", "SettingsSlideSeconds", "SettingsPngCompression" })
                {
                    var field = Find<Control>(dialog, name); field.BringIntoView(); await ViewerUi.Settle();
                    Assert.True(field.Bounds.Width + 160 < ((Control)field.Parent!).Bounds.Width, name + " has excessive unused width");
                }
                TextFits(dialog); ViewerUi.SaveFrame(dialog, "settings-compact-bottom-" + language);
                await Click(Find<Button>(dialog, "SettingsCancel")); Assert.Null(await settings);

                Assert.True(await owner.Actions.ExecuteAsync("view.autoHideMenu"));
                var menuHost = ViewerUi.Control<Border>(owner, "MenuBarHost");
                Assert.False(menuHost.IsVisible); Assert.True(ViewerUi.Control<Border>(owner, "TitleBar").IsVisible);
                await ViewerUi.Settle();
                ViewerUi.PointerInput(ViewerUi.Control<Border>(owner, "MenuRevealStrip"), RawPointerEventType.Move);
                await ViewerUi.Until(() => menuHost.IsVisible);
                ViewerUi.PointerInput(ViewerUi.Control<Border>(owner, "ViewerHost"), RawPointerEventType.Move);
                await ViewerUi.Until(() => !menuHost.IsVisible);
                ViewerUi.Key(owner, Key.F10); Assert.True(menuHost.IsVisible);
                FocusedKey(owner, Key.Escape); await ViewerUi.Until(() => !menuHost.IsVisible); Assert.True(owner.IsVisible);
                ViewerUi.Key(owner, Key.LeftAlt, KeyModifiers.Alt); Assert.True(menuHost.IsVisible);
                owner.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.LeftAlt });
                FocusedKey(owner, Key.Escape); await ViewerUi.Until(() => !menuHost.IsVisible);
                await ViewerUi.Settle();
                ViewerUi.PointerInput(ViewerUi.Control<Border>(owner, "MenuRevealStrip"), RawPointerEventType.Move);
                await ViewerUi.Until(() => menuHost.IsVisible); await ViewerUi.Settle();
                var viewMenu = ViewerUi.Control<MenuItem>(owner, "ViewMenu");
                await Click(viewMenu); await Task.Delay(350, TestContext.Current.CancellationToken);
                Assert.True(menuHost.IsVisible); Assert.True(viewMenu.IsSubMenuOpen); ViewerUi.SavePopup(viewMenu, "menu-auto-hide-" + language);
                viewMenu.IsSubMenuOpen = false;
                ViewerUi.PointerInput(ViewerUi.Control<Border>(owner, "ViewerHost"), RawPointerEventType.Move);
                await ViewerUi.Until(() => !menuHost.IsVisible);

                var source = Path.Combine(_root, "viewer.bmp"); File.Copy(ViewerUi.Fixture("pillow.bmp"), source);
                await ViewerUi.Open(owner, source);
                Assert.True(await owner.Actions.ExecuteAsync("edit.rotateCw"));
                Assert.Empty(owner.OwnedWindows.OfType<EditorWindow>()); await ViewerUi.Settle();
                TextFits(ViewerUi.Control<Border>(owner, "QuickEditHost")); ViewerUi.SaveFrame(owner, "quick-rotate-" + language);
                Assert.True(await owner.Actions.ExecuteAsync("edit.mosaic"));
                await ViewerQuickEditTests.SelectMosaic(owner);
                TextFits(ViewerUi.Control<Border>(owner, "QuickEditHost")); ViewerUi.SaveFrame(owner, "quick-mosaic-" + language);
                await ViewerQuickEditTests.Discard(owner);
                Assert.False(ViewerUi.Control<Border>(owner, "StatusBanner").IsVisible);
            }
            finally
            {
                foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
                await ViewerQuickEditTests.Discard(owner);
                owner.Close(); await LanguageService.ApplyAsync("ko");
            }
            return 0;
        });
}
