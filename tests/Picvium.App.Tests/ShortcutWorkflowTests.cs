using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Commands;
using Picvium.Core.Settings;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class ShortcutWorkflowTests
{
    private static async Task<ShortcutsWindow> Search(MainWindow owner, string id)
    {
        ViewerUi.Key(owner, Key.F1);
        await ViewerUi.Until(() => owner.OwnedWindows.OfType<ShortcutsWindow>().Any());
        var dialog = owner.OwnedWindows.OfType<ShortcutsWindow>().Single();
        dialog.Width = 520; dialog.Height = 500;
        await ViewerUi.Settle();
        Find<TextBox>(dialog, "ShortcutSearch").Text = id;
        await ViewerUi.Until(() => dialog.GetVisualDescendants().OfType<Button>().Count(b => b.Tag is string) == 1);
        Assert.Equal(id, dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is string).Tag);
        await ViewerUi.Settle();
        return dialog;
    }

    private static async Task CloseOwner(MainWindow owner)
    {
        foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
        owner.Close();
        await ViewerUi.Until(() => !owner.IsVisible);
    }

    [Fact]
    public Task RecordingRejectsReservedKeysAndConflictsThenUpdatesMenusPaletteTooltipDispatchAndRestart() => ViewerUi.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("picvium-shortcuts-").FullName;
        var paths = ViewerUi.UserPaths(folder);
        var owner = ViewerUi.Show(1200, 800);
        try
        {
            await owner.InitializePreferencesAsync(paths);
            await ViewerUi.Open(owner, ViewerUi.Fixture("pillow.bmp"));
            await owner.Actions.ExecuteAsync("help.guide");
            var guide = Assert.Single(owner.OwnedWindows.OfType<FeatureGuideWindow>());
            owner.Activate();
            await ViewerUi.Settle();
            var dialog = await Search(owner, "view.zoomIn");
            await Click(Find<Button>(dialog, "ShortcutChange"));
            var message = Find<TextBlock>(dialog, "ShortcutMessage");
            ViewerUi.Key(dialog, Key.F10);
            Assert.Equal(L.T("shortcuts.reserved"), message.Text);
            ViewerUi.Key(dialog, Key.O, KeyModifiers.Control);
            Assert.Contains("Ctrl+O", message.Text); Assert.Contains(owner.Actions.Actions["file.open"].DisplayName(), message.Text);
            Assert.False(Find<Button>(dialog, "ShortcutApply").IsEnabled);
            ViewerUi.SaveFrame(dialog, "shortcuts-conflict");
            ViewerUi.Key(dialog, Key.K, KeyModifiers.Control);
            Assert.Equal("+", owner.ShortcutFor("view.zoomIn"));
            Assert.Contains("Ctrl+K", Find<TextBlock>(dialog, "ShortcutSelected").Text);
            await Click(Find<Button>(dialog, "ShortcutApply"));
            Assert.Equal("Ctrl+K", owner.ShortcutFor("view.zoomIn"));
            Assert.Equal("Ctrl+K", guide.Topics["view.zoomIn"].Key);
            guide.Close();
            foreach (var menu in new[] { "ZoomInMenu", "ContextZoomInMenu" })
                Assert.Equal("Ctrl+K", ShortcutText.Of(ViewerUi.Control<MenuItem>(owner, menu).InputGesture!));
            var tip = (Control)ToolTip.GetTip(ViewerUi.Control<Button>(owner, "ZoomInButton"))!;
            Assert.Contains("Ctrl+K", AutomationProperties.GetName(tip));
            ViewerUi.Key(owner, Key.OemPlus);
            Assert.Equal(1, ViewerUi.Field<double>(owner, "_zoom"));
            ViewerUi.Key(owner, Key.K, KeyModifiers.Control);
            Assert.Equal(1.25, ViewerUi.Field<double>(owner, "_zoom"));
            var running = owner.Actions.ExecuteAsync("app.commandPalette");
            await ViewerUi.Until(() => owner.OwnedWindows.OfType<CommandPaletteWindow>().Any());
            var palette = owner.OwnedWindows.OfType<CommandPaletteWindow>().Single();
            await ViewerUi.Settle();
            Assert.Equal("Ctrl+K", Find<ListBox>(palette, "PaletteResults").ItemsSource!.Cast<CommandEntry>().Single(c => c.Id == "view.zoomIn").Shortcut);
            palette.Close(); await running;
            await CloseOwner(owner);
            owner = ViewerUi.Show();
            await owner.InitializePreferencesAsync(paths);
            Assert.Equal("Ctrl+K", owner.ShortcutFor("view.zoomIn"));
            dialog = await Search(owner, "view.zoomIn");
            await Click(Find<Button>(dialog, "ShortcutRestore"));
            await Click(Find<Button>(dialog, "ShortcutApply"));
            Assert.Equal("+", owner.ShortcutFor("view.zoomIn"));
            await CloseOwner(owner);
            using var store = new SettingsStore(paths);
            Assert.Empty((await store.LoadAsync(TestContext.Current.CancellationToken)).Settings.Shortcuts);
        }
        finally
        {
            if (owner.IsVisible) await CloseOwner(owner);
            Directory.Delete(folder, true);
        }
        return 0;
    });

    [Fact]
    public Task CancelDoesNotSaveAndAnUnboundCommandCanBeAssignedAndCleared() => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show();
        try
        {
            var dialog = await Search(owner, "edit.mosaic");
            await Click(Find<Button>(dialog, "ShortcutChange"));
            ViewerUi.Key(dialog, Key.Escape);
            Assert.True(dialog.IsVisible); Assert.True(Find<TextBox>(dialog, "ShortcutSearch").IsEnabled);
            await Click(Find<Button>(dialog, "ShortcutChange"));
            ViewerUi.Key(dialog, Key.M, KeyModifiers.Control);
            await Click(Find<Button>(dialog, "ShortcutCancel"));
            Assert.Empty(owner.ShortcutFor("edit.mosaic"));
            dialog = await Search(owner, "edit.mosaic");
            await Click(Find<Button>(dialog, "ShortcutChange"));
            ViewerUi.Key(dialog, Key.M, KeyModifiers.Control);
            await Click(Find<Button>(dialog, "ShortcutApply"));
            Assert.Equal("Ctrl+M", owner.ShortcutFor("edit.mosaic"));
            dialog = await Search(owner, "edit.mosaic");
            await Click(Find<Button>(dialog, "ShortcutClear"));
            await Click(Find<Button>(dialog, "ShortcutApply"));
            Assert.Empty(owner.ShortcutFor("edit.mosaic"));
            Assert.Null(ViewerUi.Control<MenuItem>(owner, "ContextMosaicMenu").InputGesture);
        }
        finally { await CloseOwner(owner); }
        return 0;
    });

    [Fact]
    public Task RestoredCustomBindingsAlsoUpdatePassiveHints() => ViewerUi.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("picvium-key-hints-").FullName;
        var paths = ViewerUi.UserPaths(folder);
        var owner = ViewerUi.Show();
        try
        {
            using var store = new SettingsStore(paths);
            var token = TestContext.Current.CancellationToken;
            var settings = (await store.LoadAsync(token)).Settings;
            await store.SaveAsync(settings with { Shortcuts = new Dictionary<string, string>
            {
                ["file.open"] = "Ctrl+K", ["view.nextPage"] = "F8", ["panel.metadata"] = "",
            } }, token);
            await owner.InitializePreferencesAsync(paths);
            Assert.Contains("Ctrl+K", ViewerUi.Control<TextBlock>(owner, "EmptyOpenHint").Text);
            var pages = ViewerUi.Control<TextBlock>(owner, "PageNavigationHintText").Text;
            Assert.Contains("F8", pages); Assert.DoesNotContain("PgDn", pages);
            Assert.Equal(L.T("common.close"), ToolTip.GetTip(ViewerUi.Field<Button>(owner, "_metadataClose")));
        }
        finally { await CloseOwner(owner); Directory.Delete(folder, true); }
        return 0;
    });

    [Fact]
    public Task OverridesRespectSwapsDefaultsUnknownIdsAndInvalidSettings() => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show();
        try
        {
            var bindings = new ShortcutBindings(owner.Actions, new Dictionary<string, string>
            {
                ["edit.rotateCw"] = "L", ["edit.rotateCcw"] = "R", ["edit.mosaic"] = "Ctrl+O",
                ["app.settings"] = "Ctrl++", ["file.reload"] = "", ["future.feature"] = "Ctrl+K",
                ["view.exitMode"] = "Ctrl+G", ["view.histogram"] = "Alt+F4",
            });
            Assert.True(bindings.Recovered);
            Assert.Equal("L", bindings.Display("edit.rotateCw")); Assert.Equal("R", bindings.Display("edit.rotateCcw"));
            Assert.Empty(bindings.Display("edit.mosaic")); Assert.Empty(bindings.Display("file.reload"));
            Assert.False(bindings.Customized("app.settings")); Assert.False(bindings.Customized("view.histogram"));
            Assert.Equal("Esc", bindings.Display("view.exitMode"));
            Assert.NotNull(bindings.RestoreOne("edit.rotateCw"));
            Assert.Null(bindings.Assign("edit.mosaic", new KeyGesture(Key.F5)));
            Assert.NotNull(bindings.RestoreOne("file.reload"));
            bindings.RestoreAll();
            Assert.Equal("F5", bindings.Display("file.reload"));
            Assert.Equal("future.feature", Assert.Single(bindings.Overrides).Key);
        }
        finally { await CloseOwner(owner); }
        return 0;
    });
}
