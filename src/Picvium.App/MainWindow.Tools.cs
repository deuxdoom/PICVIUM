using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Picvium.App.Platform;
using Picvium.Core.Viewing;
using Picvium.Imaging;
using Picvium.App.Localization;

namespace Picvium.App;

// Tools and Help menus, image copy and delete (T-UI-02, D-043), from the ACDSee Quick View and FastStone menus the
// user supplied: rotate (Tools), set as wallpaper, open the file's location, F1 shortcut list, homepage, about,
// Ctrl+C copy, Del to the recycle bin. Commands the platform cannot do are hidden, not shown disabled forever.
public partial class MainWindow
{
    private void InitializeTools()
    {
        DeleteMenu.IsVisible = DesktopShell.CanRecycle;
        WallpaperMenu.IsVisible = ContextWallpaperMenu.IsVisible = DesktopShell.CanSetWallpaper;
        UpdateToolControls();
    }

    private void UpdateToolControls()
    {
        WallpaperMenu.IsEnabled = ContextWallpaperMenu.IsEnabled = CanSave;
        RefreshActionControls();
    }

    /// <summary>The picture as shown (with edits) goes to the clipboard as a bitmap that outlives this window.</summary>
    private async Task CopyImageAsync()
    {
        if (!HasImage || Clipboard is not { } clipboard || Viewer.Source is not Bitmap shown)
            return;
        // A pixel copy, not the shown bitmap: that one is disposed when the next image is shown.
        var copy = new WriteableBitmap(shown.PixelSize, shown.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var target = copy.Lock())
            shown.CopyPixels(target);
        await clipboard.SetBitmapAsync(copy);
        await clipboard.FlushAsync();
        if (!_windowClosed) ShowStatus(L.T("tools.copied"), autoDismiss: true);
    }

    /// <summary>Moves the shown file to the recycle bin after asking, then shows the next (or previous) image.</summary>
    private async Task DeleteFileAsync()
    {
        if (_windowClosed || _saveRequest is not null || _openRequest is not null
            || _shownPath is not { } path || !DesktopShell.CanRecycle)
            return;
        var name = Path.GetFileName(path);
        var message = L.F("tools.deleteConfirm", name);
        if (await ChoiceDialog.ShowAsync(this, L.T("tools.deleteTitle"), message, [L.T("tools.deleteButton"), L.T("common.cancel")], 0, 1) != 0)
            return;
        if (_windowClosed || !CanManageFile || !PathComparer.Equals(_shownPath, path)) return;
        var next = _folder?.Target(NavigationStep.Next) ?? _folder?.Target(NavigationStep.Previous);
        _fileOperation = true; RefreshActionControls(); UpdateMetadata();
        try
        {
            await Task.Run(() => DesktopShell.Recycle(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException
            or PlatformNotSupportedException)
        {
            if (!_windowClosed) ShowStatus(L.F("tools.recycleFailed", name, ex.Message));
            return;
        }
        finally { _fileOperation = false; if (!_windowClosed) { RefreshActionControls(); UpdateMetadata(); } }
        if (_windowClosed) return;
        InvalidateThumbnail(path);
        ForgetRemovedFile(path);
        if (_openRequest is not null || !PathComparer.Equals(_shownPath, path)) { UpdateNavigation(); return; }
        if (next is not null)
        {
            await LoadAsync(next, null, navigating: true);
            ShowStatus(L.F("tools.recycled", name), autoDismiss: true);
        }
        else
        {
            ShowEmpty();
            ShowStatus(L.F("tools.recycledLast", name), autoDismiss: true);
        }
    }

    /// <summary>The start screen again: no file, no folder.</summary>
    private void ShowEmpty()
    {
        StopSlideshow();
        _openRequest?.Cancel();
        StopViewerPrefetch(clearCache: true);
        _folderRequest?.Cancel();
        StopAnimation();
        ReplaceBitmap(null);
        Viewer.IsVisible = false;
        EmptyState.IsVisible = true;
        _shownPath = null;
        _selectionPaths = null;
        ReleaseUnusedClipboardSources();
        _folder = null;
        _fileInformation = null;
        _imageSize = default;
        _pageIndex = 0;
        _pageCount = 1;
        _requestedPage = null;
        FileNameText.Text = "";
        Title = "Picvium";
        DimensionsInfo.Text = L.T("info.noImage");
        DepthInfo.Text = FormatInfo.Text = SizeInfo.Text = ModifiedDateInfo.Text = InformationFileName.Text = ZoomInfo.Text
            = PositionInfo.Text = "";
        ToolTip.SetTip(ImageInformationBar, null);
        ToolTip.SetTip(InformationFileName, null);
        UpdatePageControls();
        UpdateNavigation();
        UpdateView();
    }

    /// <summary>Saves the shown image as a PNG in the app's data folder and makes it the wallpaper.</summary>
    private async Task SetWallpaperAsync(WallpaperStyle style)
    {
        if (!CanSave || _shownPath is not { } source || !DesktopShell.CanSetWallpaper)
            return;
        var label = style switch
        {
            WallpaperStyle.Fill => L.T("tools.wallpaperFill"),
            WallpaperStyle.Fit => L.T("tools.wallpaperFit"),
            WallpaperStyle.Stretch => L.T("tools.wallpaperStretch"),
            WallpaperStyle.Tile => L.T("tools.wallpaperTile"),
            _ => L.T("tools.wallpaperCenter"),
        };
        using var sourceLease = LeaseSource(source);
        // Encoding a large picture takes seconds; a second request must not write the same wallpaper file.
        _fileOperation = true; RefreshActionControls(); UpdateMetadata();
        ShowStatus(L.T("tools.wallpaperSetting"));
        try
        {
            var token = _preferencesLifetime.Token;
            var page = _pageCount > 1 ? _pageIndex : (int?)null;
            await Task.Run(() => Directory.CreateDirectory(DesktopShell.WallpaperFolder), token);
            var target = Path.Combine(DesktopShell.WallpaperFolder, "wallpaper.png");
            var png = ImageEncoder.ForExtension("png")!;
            if (_quickSession is { } session) await session.SaveAsync(_quickHistory.Edits, target, png, png.DefaultQuality, token);
            else await ImageEncoder.SaveAsync(source, page, [], target, png, png.DefaultQuality, token);
            await Task.Run(() => DesktopShell.SetWallpaper(target, style), token);
            if (!_windowClosed) ShowStatus(L.F("tools.wallpaperSet", label), autoDismiss: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is ImageDecodeException or IOException or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            if (!_windowClosed) ShowStatus(L.F("tools.wallpaperFailed", ex.Message));
        }
        finally { _fileOperation = false; if (!_windowClosed) { RefreshActionControls(); UpdateMetadata(); } }
    }

    private void RevealFile()
    {
        if (_shownPath is not { } path)
            return;
        try
        {
            DesktopShell.Reveal(path);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or PlatformNotSupportedException)
        {
            ShowStatus(L.F("tools.revealFailed", ex.Message));
        }
    }

    private void ShowShortcuts()
    {
        if (OwnedWindows.OfType<ShortcutsWindow>().FirstOrDefault() is { } open) { open.Activate(); return; }
        var draft = new ShortcutBindings(Actions, _preferences.Shortcuts);
        new ShortcutsWindow(Actions, MainMenu, draft, _preferences.Viewer.Wheel, _preferencesCanSave, bindings =>
        {
            ApplyShortcutBindings(bindings);
            _preferencesDirty = true;
            if (_preferencesCanSave) _ = PersistShortcutChangesAsync();
        }).Show(this);
    }

    private async Task PersistShortcutChangesAsync()
    {
        // An earlier save may still own the writer and contain the previous key map.
        if (_preferencesSave is { IsCompleted: false } pending) await pending;
        if (_preferencesDirty && !_windowClosed) await PersistPreferencesAsync();
    }

}
