using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Picvium.App.Platform;
using Picvium.Core.Commands;
using Picvium.Core.Editing;
using Picvium.Core.Viewing;
using Picvium.Imaging.Upscale;
using Picvium.App.Localization;

namespace Picvium.App;

public partial class MainWindow
{
    internal ActionRegistry Actions { get; } = new();
    private readonly Dictionary<Control, string> _actionControls = [];
    private readonly Dictionary<string, KeyGesture[]> _actionGestures = new(StringComparer.Ordinal);
    private bool _actionsReady, _actionRefreshPending;
    private int _actionRefreshHold;

    private void InitializeActions()
    {
        string Cmd(string keys) => CommandModifiers == KeyModifiers.Meta ? "Meta+" + keys : "Ctrl+" + keys;
        static Task Do(Action action) { action(); return Task.CompletedTask; }

        Add("file.open", OpenMenu, _ => PickAndOpenAsync(), () => !_pickerOpen, [Cmd("O")], controls: [OpenButton], icon: "file-open-20", scope: ActionShortcutScope.Global);
        Add("file.openFolder", OpenFolderMenu, _ => PickAndOpenFolderAsync(), () => !_pickerOpen, [Cmd("Shift+O")], icon: "file-open-folder-20", scope: ActionShortcutScope.Global);
        Add("file.saveAs", SaveAsMenu, async _ => { await SaveAsAsync(); }, () => CanSave, [Cmd("S")], controls: [SaveAsButton], icon: "file-save-as-20");
        Add("edit.mode", EditorModeButton, _ => OpenImageEditorAsync(), () => CanOpenEditor && !_editorOpening, [Cmd("E")], label: "editor.open");
        Add("file.reload", ReloadMenu, _ => Reload(), () => _shownPath is not null, ["F5"]);
        Add("file.rename", RenameMenu, _ => RenameFileAsync(), () => CanManageFile, ["F2"]);
        Add("file.copyTo", CopyToMenu, _ => CopyMoveFileAsync(false), () => CanManageFile);
        Add("file.moveTo", MoveToMenu, _ => CopyMoveFileAsync(true), () => CanManageFile);
        Add("file.copyPath", CopyPathMenu, _ => CopyPathAsync(), () => _shownPath is not null && !IsClipboardSource);
        Add("file.recentFiles", RecentFilesMenu, _ => ShowRecentAsync(false), () => !_pickerOpen);
        Add("file.recentFolders", RecentFoldersMenu, _ => ShowRecentAsync(true), () => !_pickerOpen);
        Add("file.clearRecent", ClearRecentMenu, _ => Do(ClearRecent), () => !_preferencesLoading);
        Add("file.pasteImage", PasteImageMenu, _ => PasteImageAsync(), () => !_pickerOpen && !_editorOpening, [Cmd("V")], scope: ActionShortcutScope.Global);
        Add("jpeg.rotateLeft", JpegLeftMenu, _ => OrientJpegAsync(Picvium.Imaging.JpegOrientationOperation.RotateLeft), () => CanOrientJpeg);
        Add("jpeg.rotateRight", JpegRightMenu, _ => OrientJpegAsync(Picvium.Imaging.JpegOrientationOperation.RotateRight), () => CanOrientJpeg);
        Add("jpeg.flipHorizontal", JpegHorizontalMenu, _ => OrientJpegAsync(Picvium.Imaging.JpegOrientationOperation.FlipHorizontal), () => CanOrientJpeg);
        Add("jpeg.flipVertical", JpegVerticalMenu, _ => OrientJpegAsync(Picvium.Imaging.JpegOrientationOperation.FlipVertical), () => CanOrientJpeg);
        Add("file.delete", DeleteMenu, _ => DeleteFileAsync(), () => CanManageFile,
            ["Delete"], available: () => DesktopShell.CanRecycle);
        Add("app.exit", ExitMenu, _ => Do(Close), () => true, ["Escape"]);
        Add("nav.prev", PreviousImageMenu, _ => Do(() => Navigate(NavigationStep.Previous)), () => _folder?.Target(NavigationStep.Previous) is not null,
            ["Left", "Back"], controls: [PreviousImageButton, ContextPreviousMenu], icon: "nav-previous-20");
        Add("nav.next", NextImageMenu, _ => Do(() => Navigate(NavigationStep.Next)), () => _folder?.Target(NavigationStep.Next) is not null,
            ["Right", "Space"], controls: [NextImageButton, ContextNextMenu], icon: "nav-next-20");
        Add("nav.first", FirstImageMenu, _ => Do(() => Navigate(NavigationStep.First)), () => _folder?.Target(NavigationStep.First) is not null, ["Home"]);
        Add("nav.last", LastImageMenu, _ => Do(() => Navigate(NavigationStep.Last)), () => _folder?.Target(NavigationStep.Last) is not null, ["End"]);
        Add("edit.copyImage", CopyImageMenu, _ => CopyImageAsync(), () => HasImage && !_quickBusy && _quickSelectionOrigin is null, [Cmd("C")]);
        Add("edit.rotateCcw", RotateLeftMenu, _ => QuickRotateAsync(ImageEdit.RotateLeft), () => CanEdit && !_editorOpening && _quickSelection is null,
            ["L", Cmd("Alt+Left")], controls: [RotateLeftButton, ToolsRotateLeftMenu, ContextRotateLeftMenu, _quickLeftButton], icon: "edit-rotate-left-20");
        Add("edit.rotateCw", RotateRightMenu, _ => QuickRotateAsync(ImageEdit.RotateRight), () => CanEdit && !_editorOpening && _quickSelection is null,
            ["R", Cmd("Alt+Right")], controls: [RotateRightButton, ToolsRotateRightMenu, ContextRotateRightMenu, _quickRightButton], icon: "edit-rotate-right-20");
        Add("edit.rotate180", Rotate180Menu, _ => QuickRotateAsync(ImageEdit.Rotate180), () => CanEdit && !_editorOpening && _quickSelection is null);
        Add("edit.flipHorizontal", FlipHorizontalMenu, _ => QuickRotateAsync(ImageEdit.FlipHorizontal), () => CanEdit && !_editorOpening);
        Add("edit.flipVertical", FlipVerticalMenu, _ => QuickRotateAsync(ImageEdit.FlipVertical), () => CanEdit && !_editorOpening);
        Add("edit.resize", ResizeMenu, _ => OpenImageEditorAsync(EditorTool.Resize), () => CanEdit && !_editorOpening, [Cmd("R")], controls: [ResizeButton], icon: "edit-resize-20");
        Add("ai.upscale", AiUpscaleMenu, _ => AiUpscaleAsync(), () => CanEdit && _shownPath is not null,
            icon: "ai-upscale-20", available: () => AiUpscaler.IsPlatformSupported);
        Add("batch.convert", BatchConvertMenu, _ => BatchConvertAsync(), () => !_pickerOpen && !_quickBusy && !_quickAsking && _saveRequest is null && _quickSelectionOrigin is null, icon: "batch-convert-20", scope: ActionShortcutScope.Global);
        Add("edit.crop", CropMenu, _ => OpenImageEditorAsync(EditorTool.Crop), () => CanEdit && !_editorOpening, ["X"], controls: [CropButton], icon: "edit-crop-20");
        Add("edit.mosaic", ToolsMosaicMenu, _ => BeginQuickMosaicAsync(), () => CanEdit && !_editorOpening,
            controls: [_quickMosaicButton, ContextMosaicMenu], label: "editor.mosaic", icon: "edit-mosaic-20", check: () => _quickMosaicMode);
        Add("quick.undo", _quickUndoButton, _ => QuickUndoAsync(), () => _quickSession is not null && !_quickBusy && !_quickAsking && _saveRequest is null && (_quickHistory.CanUndo || _quickSelection is not null), [Cmd("Z")]);
        Add("quick.redo", _quickRedoButton, _ => QuickRedoAsync(), () => _quickSession is not null && !_quickBusy && !_quickAsking && _saveRequest is null && _quickSelection is null && _quickHistory.CanRedo, [Cmd("Y"), Cmd("Shift+Z")]);
        Add("view.zoomIn", ZoomInMenu, p => Do(() => ZoomIn(p is DipVector a ? a : default)),
            () => HasImage && _zoom < ViewZoom.Maximum - 1e-9,
            ["OemPlus", "Add", "Shift+OemPlus", Cmd("OemPlus"), Cmd("Add"), Cmd("Shift+OemPlus")], controls: [ZoomInButton, ContextZoomInMenu], icon: "view-zoom-in-20");
        Add("view.zoomOut", ZoomOutMenu, p => Do(() => ZoomOut(p is DipVector a ? a : default)),
            () => HasImage && _zoom > FitZoom + 1e-9,
            ["OemMinus", "Subtract", Cmd("OemMinus"), Cmd("Subtract")], controls: [ZoomOutButton, ContextZoomOutMenu], icon: "view-zoom-out-20");
        Add("view.fit", FitMenu, _ => Do(FitToWindow), () => HasImage && (!_fitMode || _pdfWidthFit || _viewerWidthFit),
            ["D0", "NumPad0", Cmd("D0"), Cmd("NumPad0")], controls: [FitButton, ContextFitMenu], icon: "view-fit-20");
        Add("view.actualSize", ActualSizeMenu, p => Do(() => ActualSize(p is DipVector a ? a : default)), () => HasImage && Math.Abs(_zoom - 1) > 1e-9,
            ["D1", "NumPad1", Cmd("D1"), Cmd("NumPad1")], controls: [ActualSizeButton, ContextActualSizeMenu], icon: "view-actual-size-20");
        Add("view.smooth", SmoothMenu, _ => Do(ToggleSmooth), () => !_preferencesLoading, controls: [SmoothCheck], check: () => _smooth);
        Add("view.slideshow", SlideshowMenu, _ => Do(StartSlideshow), () => _folder is { Count: > 1 } && HasImage && _openRequest is null && _quickSession is null && !_quickBusy, ["F6"]);
        Add("view.slideshowPause", SlideshowPauseMenu, _ => Do(PauseSlideshow), () => _slideshow is not null,
            available: () => _slideshow is not null, check: () => _slidePaused);
        Add("view.slideshowStop", SlideshowStopMenu, _ => Do(StopSlideshow), () => _slideshow is not null, available: () => _slideshow is not null);
        Add("view.fullScreen", FullScreenMenu, _ => Do(ToggleFullScreen), () => true, ["F", "F11"], controls: [FullScreenButton, ContextFullScreenMenu], icon: "view-full-screen-20");
        Add("view.exitMode", FullScreenButton, _ => Do(ToggleFullScreen), () => IsFullScreen, ["Escape"], bindPrimary: false,
            scope: ActionShortcutScope.FullScreen, available: () => IsFullScreen, label: "action.exitFullScreen");
        Add("view.toolBar", ToolBarMenu, _ => Do(ToggleToolBar), () => !_preferencesLoading, [Cmd("Shift+T")], check: () => _showToolBar, scope: ActionShortcutScope.Global);
        Add("view.autoHideMenu", AutoHideMenu, _ => Do(ToggleMenuAutoHide), () => !_preferencesLoading,
            controls: [ContextAutoHideMenu], check: () => _autoHideMenu, scope: ActionShortcutScope.Global);
        Add("view.statusBar", StatusBarMenu, _ => Do(ToggleStatusBar), () => !_preferencesLoading, [Cmd("Shift+B")], check: () => _showStatusBar, scope: ActionShortcutScope.Global);
        Add("panel.metadata", MetadataMenu, _ => Do(ToggleMetadata), () => !_preferencesLoading, [Cmd("I")], controls: [MetadataButton, ContextMetadataMenu], check: () => _showMetadata, icon: "panel-metadata-20", scope: ActionShortcutScope.Global);
        Add("view.thumbnails", ThumbnailsMenu, _ => Do(ToggleThumbnails), () => !_preferencesLoading, [Cmd("Shift+F")], check: () => _showThumbnails, scope: ActionShortcutScope.Global);
        Add("view.compare", CompareMenu, _ => CompareAsync(), () => !_pickerOpen, [Cmd("Shift+C")], scope: ActionShortcutScope.Global);
        Add("view.histogram", HistogramMenu, _ => ShowHistogramAsync(), () => HasImage);
        Add("view.pixelInspector", PixelInspectorMenu, _ => Do(TogglePixelInspector), () => HasImage, check: () => _showPixelInspector);
        Add("view.exifOverlay", ExifOverlayMenu, _ => Do(ToggleExifOverlay), () => HasImage, ["I"], check: () => _showExifOverlay);
        Add("view.playPause", PlayPauseMenu, _ => Do(TogglePlayback), () => _playback is not null, ["P"], controls: [PlayPauseButton], available: () => _animation is not null, icon: "view-play-20");
        Add("animation.previousFrame", PreviousFrameMenu, _ => StepAnimationAsync(-1), () => AnimationStepIndex > 0, ["OemOpenBrackets"], available: () => _animation is not null);
        Add("animation.nextFrame", NextFrameMenu, _ => StepAnimationAsync(1), () => _animation is not null && AnimationStepIndex < _animation.FrameCount - 1, ["OemCloseBrackets"], available: () => _animation is not null);
        Add("animation.speed", AnimationSpeedMenu, _ => ChooseAnimationSpeedAsync(), () => _animation is not null, available: () => _animation is not null);
        Add("animation.saveFrame", SaveFrameMenu, _ => SaveCurrentAnimationFrameAsync(), () => CanSave && _animation is not null, available: () => _animation is not null);
        Add("view.previousPage", PreviousPageMenu, _ => Do(() => ChangePage(-1)), () => (_requestedPage ?? _pageIndex) > 0,
            ["PageUp"], controls: [PreviousPageButton], available: () => _pageCount > 1, icon: "view-previous-page-20");
        Add("view.nextPage", NextPageMenu, _ => Do(() => ChangePage(1)), () => (_requestedPage ?? _pageIndex) < _pageCount - 1,
            ["PageDown"], controls: [NextPageButton], available: () => _pageCount > 1, icon: "view-next-page-20");
        Add("tools.reveal", RevealMenu, _ => Do(RevealFile), () => _shownPath is not null && !IsClipboardSource);
        foreach (var (menu, context, style) in new[] { (WallpaperFillMenu, ContextWallpaperFillMenu, WallpaperStyle.Fill), (WallpaperFitMenu, ContextWallpaperFitMenu, WallpaperStyle.Fit),
                     (WallpaperStretchMenu, ContextWallpaperStretchMenu, WallpaperStyle.Stretch), (WallpaperTileMenu, ContextWallpaperTileMenu, WallpaperStyle.Tile), (WallpaperCenterMenu, ContextWallpaperCenterMenu, WallpaperStyle.Center) })
            Add("tools.wallpaper" + style, menu, _ => SetWallpaperAsync(style), () => CanSave, controls: [context], available: () => DesktopShell.CanSetWallpaper);
        Add("tools.fileAssociations", FileAssociationsMenu, _ => OperatingSystem.IsWindows() ? FileAssociationsWindow.ShowAsync(this) : Task.CompletedTask,
            () => true, available: () => FileAssociations.IsSupported, scope: ActionShortcutScope.Global);
        Add("app.commandPalette", CommandPaletteMenu, _ => ShowCommandPaletteAsync(), () => !_preferencesLoading, [Cmd("Shift+P")], scope: ActionShortcutScope.Global);
        Add("help.guide", GuideMenu, _ => Do(() => FeatureGuideWindow.Open(this)), () => true, scope: ActionShortcutScope.Global);
        Add("help.shortcuts", ShortcutsMenu, _ => Do(ShowShortcuts), () => !_preferencesLoading, ["F1"], scope: ActionShortcutScope.Global);
        Add("help.homepage", HomepageMenu, _ => DesktopShell.OpenUri(this, new Uri(AboutWindow.Homepage)), () => true, scope: ActionShortcutScope.Global);
        Add("help.about", AboutMenu, _ => new AboutWindow().ShowDialog(this), () => true, scope: ActionShortcutScope.Global);
        Add("help.updates", UpdateMenu, _ => ShowUpdatesAsync(), () => !_preferencesLoading && _saveRequest is null, scope: ActionShortcutScope.Global);
        Add("app.settings", SettingsMenu, _ => ShowPreferencesAsync(), () => !_preferencesLoading, [Cmd("OemComma")], icon: "toolbar-customize-20", scope: ActionShortcutScope.Global);
        Add("app.customizeToolbar", CustomizeToolbarMenu, _ => ShowToolbarCustomizationAsync(), () => !_preferencesLoading, controls: [ToolbarCustomizeButton], scope: ActionShortcutScope.Global);
        Actions.StateChanged += (_, _) => RefreshActionControls();
        _actionsReady = true;
        RefreshShortcutHints();
        RefreshActionControls();
    }

    private void Add(string id, Control primary, Func<object?, Task> execute, Func<bool> canExecute,
        string[]? shortcuts = null, Control[]? controls = null, Func<bool>? available = null, Func<bool?>? check = null,
        string? icon = null, ActionShortcutScope scope = ActionShortcutScope.Viewer, bool bindPrimary = true, string? label = null)
    {
        string Name() => label is not null ? L.T(label) : (primary switch
        {
            MenuItem menu => CleanActionName(menu.Header?.ToString() ?? id),
            Button button => CleanActionName(button.Content?.ToString() ?? id),
            _ => id,
        });
        Actions.Register(new(id, Name, icon, shortcuts ?? [], scope, available ?? (() => true), canExecute, (p, _) => execute(p), check));
        _actionGestures.Add(id, (shortcuts ?? []).Select(KeyGesture.Parse).ToArray());
        foreach (var control in (controls ?? []).Concat(bindPrimary ? [primary] : []))
        {
            _actionControls.Add(control, id);
            control.Tag = id;
            if (control is MenuItem menu) menu.InputGesture = _actionGestures[id].FirstOrDefault();
        }
    }

    internal static string CleanActionName(string name)
        => System.Text.RegularExpressions.Regex.Replace(name, @"\(_[^)]+\)", "").Replace("_", "");

    internal event EventHandler? ShortcutsChanged;

    internal string ShortcutFor(string id) => _actionGestures.TryGetValue(id, out var keys) && keys.Length != 0
        ? ShortcutText.Of(keys[0]) : "";

    private void RefreshShortcutHints()
    {
        static string WithKey(string caption, string key) => key.Length == 0 ? caption : $"{caption} ({key})";
        var open = ShortcutFor("file.open");
        EmptyOpenHint.Text = open.Length == 0
            ? CleanActionName(L.T("menu.file") + " › " + L.T("menu.file.open"))
            : L.T("empty.hint").Replace("Ctrl+O", open, StringComparison.Ordinal);
        ToolTip.SetTip(_metadataClose, WithKey(L.T("common.close"), ShortcutFor("panel.metadata")));
        var previous = ShortcutFor("view.previousPage");
        var next = ShortcutFor("view.nextPage");
        PageNavigationHintText.Text = previous == "PgUp" && next == "PgDn" ? L.T("viewer.pageNavigationHint")
            : WithKey(CleanActionName(L.T("menu.view.previousPage")), previous) + "  ·  "
                + WithKey(CleanActionName(L.T("menu.view.nextPage")), next);
    }

    private void ApplyShortcutBindings(ShortcutBindings bindings)
    {
        foreach (var id in Actions.Actions.Keys) _actionGestures[id] = bindings[id];
        foreach (var (control, id) in _actionControls)
            if (control is MenuItem menu) menu.InputGesture = _actionGestures[id].FirstOrDefault();
        _preferences = _preferences with { Shortcuts = new Dictionary<string, string>(bindings.Overrides, StringComparer.Ordinal) };
        RefreshShortcutHints();
        UpdateToolbarLayout();
        ShortcutsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>One display update touches zoom, edit, page and file information, and each of them recalculates every
    /// command and the toolbar layout. Inside <paramref name="update"/> that happens once, at the end.</summary>
    private void RefreshActionsOnce(Action update)
    {
        _actionRefreshHold++;
        try { update(); }
        finally
        {
            if (--_actionRefreshHold == 0 && _actionRefreshPending)
            {
                _actionRefreshPending = false;
                RefreshActionControls();
            }
        }
    }

    private void RefreshActionControls()
    {
        if (!_actionsReady) return;
        if (_actionRefreshHold > 0) { _actionRefreshPending = true; return; }
        RotateMenu.IsEnabled = CanEdit;
        WallpaperMenu.IsEnabled = ContextWallpaperMenu.IsEnabled = CanSave;
        foreach (var (control, id) in _actionControls)
        {
            var action = Actions.Actions[id];
            control.IsEnabled = !_preferencesClosing && Actions.CanExecute(id);
            control.IsVisible = action.IsAvailable();
            if (action.IsChecked is { } check)
            {
                if (control is MenuItem menu) menu.IsChecked = check() == true;
                else if (control is CheckBox box) box.IsChecked = check();
                else if (control is Button button) button.Classes.Set("activeTool", check() == true);
            }
        }
        UpdateToolbarLayout();
    }

    private async Task ExecuteActionAsync(string id, object? parameter = null)
    {
        try
        {
            if (!Actions.Actions.ContainsKey(id)) Trace.TraceWarning($"Unknown action ignored: {id}");
            await Actions.ExecuteAsync(id, parameter);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Trace.TraceError($"Action {id} failed: {ex}");
            ShowStatus(id.StartsWith("file.", StringComparison.Ordinal) ? ex.Message : L.T("status.actionFailed"));
        }
    }

    private async void OnActionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string id })
        {
            e.Handled = true;
            await ExecuteActionAsync(id);
        }
    }

    private bool HandleActionKey(KeyEventArgs e)
    {
        if (_preferencesClosing || AnyCommandMenuOpen) return false;
        if (_slideshow is not null && ViewerOwnsKey(e) && e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key == Key.Escape) { StopSlideshow(); return true; }
            if (e.Key == Key.Space) { PauseSlideshow(); return true; }
        }
        // Full-screen exit must take Esc before app.exit.
        var ids = Actions.Actions.Values.OrderByDescending(a => a.ShortcutScope is ActionShortcutScope.FullScreen);
        var editingText = FocusManager?.GetFocusedElement() is TextBox or SelectableTextBlock;
        foreach (var action in ids)
        {
            var inScope = action.ShortcutScope switch
            {
                // Keep ordinary typing, text selection, clipboard and undo gestures inside fields.
                ActionShortcutScope.Global => !editingText || (!_preferences.Shortcuts.ContainsKey(action.Id) && action.Id != "file.pasteImage")
                    || (int)e.Key is >= (int)Key.F1 and <= (int)Key.F24,
                ActionShortcutScope.FullScreen => IsFullScreen && ViewerOwnsKey(e),
                _ => ViewerOwnsKey(e),
            };
            if (!inScope || !action.IsAvailable() || !_actionGestures[action.Id].Any(g => g.Matches(e))) continue;
            // Full-screen users have no status bar. At the zoom limit still show the current percentage.
            if (IsFullScreen && action.Id is "view.zoomIn" or "view.zoomOut" && !Actions.CanExecute(action.Id))
            { ShowZoomHint(); return true; }
            NavigationStep? step = action.Id switch
            {
                "nav.prev" => NavigationStep.Previous, "nav.next" => NavigationStep.Next,
                "nav.first" => NavigationStep.First, "nav.last" => NavigationStep.Last, _ => null,
            };
            if (step is { } end && !Actions.CanExecute(action.Id)) { Step(end); return true; }
            _ = ExecuteActionAsync(action.Id);
            return true;
        }
        return false;
    }
}
