using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.App.Tests.Platform;
using Picvium.Core.Localization;
using Picvium.Core.Settings;

namespace Picvium.App.Tests;

/// <summary>T-I18N-01/02/03: lang/ catalogs, switching without restart, fallbacks and layout in all nine languages.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")] // registry parts are guarded at run time
public sealed class LanguageViewerTests : IDisposable
{
    private readonly string _languageDirectory = LanguageService.LanguageDirectory;
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-language-ui-").FullName;

    public void Dispose()
    {
        LanguageService.LanguageDirectory = _languageDirectory;
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    // Keys appear as arguments of the localization calls, as XAML attachments, or (EXIF rows) as meta.* literals.
    // Action IDs such as edit.undo or tools.reveal share some prefixes and are deliberately not matched.
    private static readonly Regex Calls = new(@"(?:\bL\.[TF]|Loc\.(?:SetKey|SetTip|SetName|Bind))\(([^;]*)", RegexOptions.CultureInvariant);
    private static readonly Regex Xaml = new(@"l:Loc\.(?:Key|Tip|Name)=""([^""]+)""", RegexOptions.CultureInvariant);
    private static readonly Regex Quoted = new(@"""([a-z][A-Za-z0-9]*(?:\.[A-Za-z0-9]+)+)""", RegexOptions.CultureInvariant);
    private static readonly Regex Metadata = new(@"""(meta\.[A-Za-z0-9.]+)""", RegexOptions.CultureInvariant);

    [Fact]
    public async Task ShippedCatalogsAreCompleteAndEveryKeyInTheUiExists()
    {
        var reference = Strings.Localizer.Source.Strings;
        foreach (var language in Languages.Supported)
        {
            var issues = new List<CatalogIssue>();
            var catalog = await LanguageCatalog.LoadAsync(LanguageService.LanguageDirectory, language.Code, reference, issues, TestContext.Current.CancellationToken);
            Assert.True(issues.Count == 0, $"{language.Code}: {string.Join("; ", issues.Take(5))}");
            Assert.Equal(reference.Count, catalog.Strings.Count);
            Assert.Equal(language.NativeName, catalog.NativeName);
        }
        var source = Path.Combine(ViewerUi.RepositoryRoot(), "src", "Picvium.App");
        var used = new HashSet<string>(StringComparer.Ordinal);
        // Action IDs (Add("edit.undo", …), Tag = "app.customizeToolbar") and platform type IDs are not strings.
        var actions = Directory.EnumerateFiles(source, "MainWindow*.cs")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?:\bAdd\(|Tag = )""([a-z][A-Za-z0-9.]+)""").Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".cs") || f.EndsWith(".axaml")))
        {
            var text = File.ReadAllText(file);
            // Picker filenames beside a localized title are data, not localization keys.
            text=Regex.Replace(text,@"\bSuggestedFileName\s*=\s*""[^""]*""","");
            foreach (Match call in Calls.Matches(text))
                foreach (Match key in Quoted.Matches(call.Groups[1].Value)) used.Add(key.Groups[1].Value);
            foreach (Match key in Xaml.Matches(text)) used.Add(key.Groups[1].Value);
            foreach (Match key in Metadata.Matches(text)) used.Add(key.Groups[1].Value);
        }
        Assert.True(used.Count > 200, $"Only {used.Count} keys found in the UI sources.");
        var unknown = used.Where(k => !reference.ContainsKey(k) && !actions.Contains(k) && !k.StartsWith("public.", StringComparison.Ordinal)).ToArray();
        Assert.True(unknown.Length == 0, "Keys missing from Korean.lang: " + string.Join(", ", unknown));
    }

    [Fact]
    public Task SwitchingLanguageUpdatesMenusToolbarStatusMetadataAndOpenHelpWithoutRestart()
        => ViewerUi.Run(async () =>
        {
            var paths = ViewerUi.UserPaths(Path.Combine(_folder, "settings"));
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths);
                await ViewerUi.Open(window, ViewerUi.Fixture("metadata-independent.jpg"));
                await window.Actions.ExecuteAsync("panel.metadata");
                await window.Actions.ExecuteAsync("help.shortcuts");
                await ViewerUi.Settle();
                var shortcuts = window.OwnedWindows.OfType<Window>().Single(w => w.Name == "ShortcutsWindow");
                Assert.Equal("단축키 도움말", shortcuts.Title);
                var fileMenu = ViewerUi.Control<MenuItem>(window, "FileMenu");
                var date = ViewerUi.Control<TextBlock>(window, "ModifiedDateInfo");
                var dimensions = ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text;
                Assert.True(Checked(window, "ko"));

                Assert.True(await window.Actions.ExecuteAsync("app.language.en"));
                Assert.Equal("_File", fileMenu.Header);
                // The tooltip is the function name (no ellipsis) and a key cap; its accessible name carries both.
                Assert.Equal("Open (Ctrl+O)", Avalonia.Automation.AutomationProperties.GetName((Control)ToolTip.GetTip(ViewerUi.Control<Button>(window, "OpenButton"))!));
                Assert.Equal("Open…", Avalonia.Automation.AutomationProperties.GetName(ViewerUi.Control<Button>(window, "OpenButton")));
                Assert.Equal(dimensions, ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text); // values are not re-read
                Assert.StartsWith("Modified (file system): ", Assert.IsType<string>(ToolTip.GetTip(date)));
                Assert.Equal("Camera · Exposure (EXIF)", ((TextBlock)window.GetVisualDescendants().OfType<Expander>().Single(e => e.Name == "MetadataCamera").Header!).Text);
                Assert.Equal("Keyboard Shortcuts", shortcuts.Title);
                Assert.Equal("Search info", window.GetVisualDescendants().OfType<TextBox>().Single(e => e.Name == "MetadataSearch").PlaceholderText);
                Assert.True(Checked(window, "en"));
                Assert.False(Checked(window, "ko"));

                Assert.True(await window.Actions.ExecuteAsync("app.language.ja"));
                Assert.Equal("ファイル(_F)", fileMenu.Header);
                Assert.Equal(SystemFontFamilies.For("ja")[0], ((FontFamily)Application.Current!.Resources[UiFonts.ResourceKey]!).FamilyNames.PrimaryFamilyName);
                Assert.Equal("キーボード ショートカット", shortcuts.Title);
                Assert.True(await window.Actions.ExecuteAsync("app.language.zhHant"));
                Assert.Equal("檔案(_F)", fileMenu.Header);
                Assert.Equal(SystemFontFamilies.For("zh-Hant")[0], ((FontFamily)Application.Current!.Resources[UiFonts.ResourceKey]!).FamilyNames.PrimaryFamilyName);
                ViewerUi.SaveFrame(window, "language-zh-Hant");
                await ViewerUi.Until(() => File.Exists(Path.Combine(paths.SettingsDirectory, "settings.ini")));
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                using (var store = new SettingsStore(paths))
                    Assert.Equal("zh-Hant", (await store.LoadAsync(TestContext.Current.CancellationToken)).Settings.Appearance.Language);

                // The saved language (and its fonts) applies at the next start, before the window is used.
                await LanguageService.ApplyAsync("ko");
                window = ViewerUi.Show();
                await window.InitializePreferencesAsync(paths);
                Assert.Equal("檔案(_F)", ViewerUi.Control<MenuItem>(window, "FileMenu").Header);
                Assert.Equal("沒有影像", ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text);
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                await LanguageService.ApplyAsync("ko");
            }
            return 0;
        });

    [Fact]
    public Task PreferencesLanguageChoiceAppliesImmediatelyAndIsSaved()
        => ViewerUi.Run(async () =>
        {
            var paths = ViewerUi.UserPaths(Path.Combine(_folder, "preferences"));
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths);
                var showing = window.Actions.ExecuteAsync("app.settings");
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await ViewerUi.Settle();
                var dialog = window.OwnedWindows[0];
                var combo = dialog.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "SettingsLanguage");
                var names = combo.ItemsSource!.Cast<string>().ToArray();
                Assert.Equal(Languages.Supported.Select(l => l.NativeName), names);
                Assert.Equal("한국어", combo.SelectedItem);
                combo.SelectedIndex = Array.IndexOf(names, "Italiano");
                ViewerUi.Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SettingsApply"));
                await showing;
                await ViewerUi.Until(() => LanguageService.Current == "it");
                Assert.Equal("_Modifica", ViewerUi.Control<MenuItem>(window, "EditMenu").Header);
                using var store = new SettingsStore(paths);
                Assert.Equal("it", (await store.LoadAsync(TestContext.Current.CancellationToken)).Settings.Appearance.Language);
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                await LanguageService.ApplyAsync("ko");
            }
            return 0;
        });

    [Fact]
    public Task DamagedCatalogKeepsTheLanguageAndAPartialCatalogFallsBackPerString()
        => ViewerUi.Run(async () =>
        {
            var lang = Path.Combine(_folder, "lang");
            Directory.CreateDirectory(lang);
            foreach (var file in Directory.GetFiles(_languageDirectory, "*.lang")) File.Copy(file, Path.Combine(lang, Path.GetFileName(file)));
            File.WriteAllText(Path.Combine(lang, "French.lang"), "{\"language\":\"fr\",\"strings\":{\"menu.file\":");
            // Spanish with one wrong placeholder and one missing string: both fall back to English, the rest is Spanish.
            var spanish = File.ReadAllText(Path.Combine(lang, "Spanish.lang"))
                .Replace("\"status.loading\": \"Cargando… {0}\"", "\"status.loading\": \"Cargando… {1}\"")
                .Replace("\"menu.go.first\": \"_Primera imagen\",", "");
            File.WriteAllText(Path.Combine(lang, "Spanish.lang"), spanish);
            LanguageService.LanguageDirectory = lang;
            await LanguageService.ScanAsync();
            var window = ViewerUi.Show();
            try
            {
                Assert.True(await window.Actions.ExecuteAsync("app.language.fr"));
                Assert.Equal("ko", LanguageService.Current);
                Assert.Equal("파일(_F)", ViewerUi.Control<MenuItem>(window, "FileMenu").Header);
                Assert.Contains("Français", ViewerUi.Control<TextBlock>(window, "StatusText").Text);
                Assert.True(await window.Actions.ExecuteAsync("app.language.es"));
                Assert.Equal("_Archivo", ViewerUi.Control<MenuItem>(window, "FileMenu").Header);
                Assert.Equal("_First Image", ViewerUi.Control<MenuItem>(window, "FirstImageMenu").Header);
                Assert.Equal("Loading… x", L.F("status.loading", "x"));
                File.Delete(Path.Combine(lang, "Italian.lang"));
                await LanguageService.ScanAsync();
                typeof(MainWindow).GetMethod("RefreshActionControls", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.False(ViewerUi.Control<MenuItem>(window, "LanguageMenu").Items.OfType<MenuItem>().Single(i => i.Name == "LanguageitMenu").IsVisible);
            }
            finally
            {
                window.Close();
                LanguageService.LanguageDirectory = _languageDirectory;
                await LanguageService.ScanAsync();
                await LanguageService.ApplyAsync("ko");
            }
            return 0;
        });

    [Fact]
    public Task TextHasNoHintingInWindowsAndMenus()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Settle();
                Assert.Equal(TextHintingMode.None, TextOptions.GetTextHintingMode(window));
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "FileMenu"));
                await ViewerUi.Settle();
                // Desktop menus are their own OS windows; the headless platform draws them in the window's overlay.
                var popup = TopLevel.GetTopLevel(ViewerUi.Control<MenuItem>(window, "OpenMenu"))!;
                Assert.Equal(ViewerUi.NativeDesktop, !ReferenceEquals(window, popup));
                Assert.Equal(TextHintingMode.None, TextOptions.GetTextHintingMode(popup));
                Assert.Contains("#SUIT", popup.FontFamily.ToString());
                Assert.Contains("#SUIT", ViewerUi.Control<MenuItem>(window, "OpenMenu").FontFamily.ToString());
            }
            finally { window.Close(); }
            return 0;
        });

    public static TheoryData<string> AllLanguages => new(Languages.Supported.Select(l => l.Code));

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public Task MenusStatusBarToolbarAndDialogsFitWithoutClippingAtTheMinimumWindow(string code)
        => ViewerUi.Run(async () =>
        {
            await LanguageService.ApplyAsync(code);
            var window = ViewerUi.Show(640, 400);
            var assoc = (FileAssociations.Root, FileAssociations.ExecutablePath, FileAssociations.QueryDefaultExecutable);
            PrivateRegistryHive? hive = OperatingSystem.IsWindows() ? new(Path.Combine(_folder, "user.dat")) : null;
            try
            {
                var path = Path.Combine(_folder, "긴 파일 이름 long file name 日本語 Русский.bmp");
                File.Copy(ViewerUi.Fixture("pillow.bmp"), path, true);
                await ViewerUi.Settle();
                var problems = new List<string>();
                CheckNoClipping(window, $"empty {code}", problems);
                ViewerUi.SaveFrame(window, $"i18n-{code}-empty-640");
                await ViewerUi.Open(window, path);
                await ViewerUi.Settle();

                // Menu bar: every top-level menu stays inside the bar; every submenu row fits its popup.
                var menu = ViewerUi.Control<Menu>(window, "MainMenu");
                foreach (var top in menu.Items.OfType<MenuItem>().Where(item => item.IsVisible))
                {
                    var right = top.TranslatePoint(new Point(top.Bounds.Width, 0), menu)!.Value.X;
                    if (right > menu.Bounds.Width + 0.5) problems.Add($"menu {top.Name} ends at {right:0.#} > {menu.Bounds.Width:0.#}");
                    ViewerUi.Click(top);
                    await ViewerUi.Settle();
                    foreach (var item in top.Items.OfType<MenuItem>().Where(i => i.IsVisible))
                    {
                        CheckRow(item, problems);
                        if (item.Items.Count > 0)
                        {
                            item.IsSubMenuOpen = true;
                            await ViewerUi.Settle();
                            foreach (var child in item.Items.OfType<MenuItem>().Where(i => i.IsVisible)) CheckRow(child, problems);
                            item.IsSubMenuOpen = false;
                        }
                    }
                    ViewerUi.SavePopup(top, $"i18n-{code}-menu-{top.Name}");
                    top.Close();
                    await ViewerUi.Settle();
                }
                // Right-click menu.
                ViewerUi.RightClick(ViewerUi.Control<Border>(window, "ViewerHost"));
                await ViewerUi.Settle();
                var context = ViewerUi.Control<ContextMenu>(window, "ViewerContextMenu");
                foreach (var item in context.Items.OfType<MenuItem>().Where(i => i.IsVisible)) CheckRow(item, problems);
                ViewerUi.SavePopupOf(context, $"i18n-{code}-context");
                context.Close();

                // Status bar and toolbar at the minimum window.
                InformationDateLayoutTests.VerifyOrderAndBounds(window);
                var toolbar = ViewerUi.Control<StackPanel>(window, "ToolbarItems");
                foreach (var host in toolbar.Children.Where(c => c.IsVisible))
                {
                    var right = host.TranslatePoint(new Point(host.Bounds.Width, 0), toolbar)!.Value.X;
                    if (right > toolbar.Bounds.Width + 0.5) problems.Add($"toolbar item ends at {right:0.#} > {toolbar.Bounds.Width:0.#}");
                }
                CheckNoClipping(window, $"window {code}", problems);
                ViewerUi.SaveFrame(window, $"i18n-{code}-window-640");

                // Dialogs.
                if (hive is not null && OperatingSystem.IsWindows())
                {
                    FileAssociations.Root = () => hive.Root;
                    FileAssociations.ExecutablePath = () => Path.Combine(_folder, "Picvium.exe");
                    FileAssociations.QueryDefaultExecutable = _ => null;
                }
                foreach (var id in new[] { "app.settings", "app.customizeToolbar", "edit.resize", "ai.upscale", "help.about", "help.shortcuts", "help.guide", "tools.fileAssociations" })
                {
                    if (!window.Actions.CanExecute(id)) continue;
                    var running = window.Actions.ExecuteAsync(id);
                    await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                    await ViewerUi.Settle();
                    var dialog = window.OwnedWindows[0];
                    if (dialog is FeatureGuideWindow or ShortcutsWindow)
                    {
                        dialog.Width = dialog.MinWidth; dialog.Height = dialog.MinHeight;
                        if (dialog is FeatureGuideWindow guide)
                        {
                            EditorWindowTests.Find<TextBox>(guide, "GuideSearch").Text = "editor.mosaic";
                            await ViewerUi.Until(() => guide.CurrentId == "editor.mosaic");
                        }
                        await ViewerUi.Settle();
                    }
                    CheckNoClipping(dialog, $"{id} {code}", problems);
                    ViewerUi.SaveFrame(dialog, $"i18n-{code}-{id}");
                    dialog.Close();
                    await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
                    await running;
                }
                Assert.True(problems.Count == 0, $"{code}:\n" + string.Join("\n", problems.Take(25)));
            }
            finally
            {
                (FileAssociations.Root, FileAssociations.ExecutablePath, FileAssociations.QueryDefaultExecutable) = assoc;
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                hive?.Dispose();
                await LanguageService.ApplyAsync("ko");
            }
            return 0;
        });

    private static bool Checked(MainWindow window, string code) => window.Actions.Actions[MainWindow.ActionId(code)].IsChecked!() == true;

    private static void CheckRow(MenuItem item, List<string> problems)
    {
        if (TopLevel.GetTopLevel(item) is not { } popup) { problems.Add($"{item.Name}: detached"); return; }
        var header = item.GetVisualDescendants().OfType<ContentPresenter>().FirstOrDefault(p => p.Name == "PART_HeaderPresenter");
        if (header is not null && header.DesiredSize.Width > header.Bounds.Width + 0.5)
            problems.Add($"{item.Name} '{item.Header}': header needs {header.DesiredSize.Width:0.#} but has {header.Bounds.Width:0.#}");
        var right = item.TranslatePoint(new Point(item.Bounds.Width, 0), popup)!.Value.X;
        if (right > popup.ClientSize.Width + 0.5) problems.Add($"{item.Name}: row ends at {right:0.#} beyond its menu {popup.ClientSize.Width:0.#}");
        if (item.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t => t.Name == "PART_InputGestureText") is { IsVisible: true } gesture
            && !string.IsNullOrEmpty(gesture.Text) && gesture.TranslatePoint(new Point(gesture.Bounds.Width, 0), item)!.Value.X > item.Bounds.Width + 0.5)
            problems.Add($"{item.Name}: shortcut {gesture.Text} beyond its row");
    }

    /// <summary>No single-line text is cut short and nothing extends past the window's client area.</summary>
    private static void CheckNoClipping(TopLevel root, string context, List<string> problems)
    {
        foreach (var text in root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
        {
            if (text.FindAncestorOfType<ScrollViewer>() is { } scroll && scroll.Name is "ShortcutsList") continue; // scrolls by design
            if (text.FindAncestorOfType<TextBox>() is not null || text.FindAncestorOfType<ListBox>() is not null) continue;
            var single = text.TextWrapping == TextWrapping.NoWrap && text.TextTrimming == TextTrimming.None;
            var natural = text.DesiredSize.Width - text.Margin.Left - text.Margin.Right;
            if (single && natural > text.Bounds.Width + 0.5)
                problems.Add($"{context}: '{text.Text}' needs {natural:0.#} but has {text.Bounds.Width:0.#}");
            var right = text.TranslatePoint(new Point(text.Bounds.Width, 0), root)?.X ?? 0;
            if (right > root.ClientSize.Width + 0.5 && text.FindAncestorOfType<ScrollViewer>() is null)
                problems.Add($"{context}: '{text.Text}' ends at {right:0.#} beyond {root.ClientSize.Width:0.#}");
        }
        foreach (var button in root.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0))
        {
            var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), root)?.X ?? 0;
            if (right > root.ClientSize.Width + 0.5 && button.FindAncestorOfType<ScrollViewer>() is null)
                problems.Add($"{context}: button {button.Name} ends at {right:0.#} beyond {root.ClientSize.Width:0.#}");
        }
    }
}
