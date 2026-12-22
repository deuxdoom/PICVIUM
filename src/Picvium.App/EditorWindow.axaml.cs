using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;
using Picvium.Core.Localization;
using Picvium.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Upscale;

namespace Picvium.App;

internal partial class EditorWindow : Window
{
    private readonly string _source;
    private readonly int? _page;
    private readonly int? _frameIndex;
    private readonly Func<SaveFormatInfo, int> _quality;
    private readonly Func<Task<VulkanStatus>> _gpu;
    private readonly ImageSaveOptions _saveOptions;
    private readonly bool _originalSave;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly EditHistory _edits = new();
    private ImageEdit[] _savedSteps = [];
    private ImageEditorSession? _session;
    private EditorPreview? _basis, _before, _draftPreview;
    private WriteableBitmap? _bitmap, _beforeBitmap;
    private ColorAdjustments _draft = new();
    private ImageEdit? _effectDraft;
    private CancellationTokenSource? _renderRequest, _previewRequest, _saveRequest;
    private Task _rendering = Task.CompletedTask;
    private bool _started, _busy, _saving, _closed, _askingClose, _closeConfirmed, _comparing;
    private bool _selectingLanguage;
    private bool _discardedOnClose;
    internal string? SavedPath { get; private set; }
    internal sealed record CloseResult(string SavedPath, bool DiscardedChanges, EditingPosition? Position);
    private ImageEdit? DraftEdit => _effectDraft ?? (_draft.IsNeutral ? null : ImageEdit.AdjustColor(_draft));
    private bool HasDraft => DraftEdit is not null;
    private bool IsDirty => HasDraft || HasPendingCrop || !_edits.Edits.SequenceEqual(_savedSteps);
    private bool Ready => !_closed && !_busy && _session is not null && _basis is not null;

    internal EditorWindow(string source, int? page, IReadOnlyList<ImageEdit> edits,
        Func<SaveFormatInfo, int> quality, Func<Task<VulkanStatus>> gpu, EditorTool initialTool = EditorTool.None, int? frameIndex = null, ImageSaveOptions? encoding = null,
        bool originalSave = true)
    {
        _source = source; _page = page; _frameIndex = frameIndex; _quality = quality; _gpu = gpu; _tool = initialTool;
        _saveOptions = encoding ?? new(); _originalSave = originalSave;
        InitializeComponent();
        EditorAppearance.Apply(this);
        foreach (var edit in edits) _edits.Apply(edit);
        BuildCatalog();
        InitializeEditorView();
        InitializeEditorCrop();
        InitializeEditorLocal();
        InitializeEditorDecorations();
        EditorViewport.SizeChanged += (_, _) => LayoutEditorImage();
        EditorPanelToggle.IsCheckedChanged += (_, _) => UpdateEditorPanel();
        SizeChanged += (_, _) => UpdateEditorPanel();
        UpdateEditorPanel();
        Opened += (_, _) => { if (!_started) { _started = true; _rendering = LoadEditorAsync(); } };
        EditorBeforeButton.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!Ready || CropActive || !e.GetCurrentPoint(EditorBeforeButton).Properties.IsLeftButtonPressed) return;
            _comparing = true; EditorImage.Source = _beforeBitmap; LayoutEditorImage();
            e.Pointer.Capture(EditorBeforeButton);
        }, RoutingStrategies.Tunnel);
        EditorBeforeButton.AddHandler(PointerReleasedEvent, (_, e) => { StopComparing(); e.Pointer.Capture(null); }, RoutingStrategies.Tunnel);
        EditorBeforeButton.PointerCaptureLost += (_, _) => StopComparing();
        // Handle Space before Button's own key handler consumes it on the focused control.
        EditorBeforeButton.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None || !Ready || CropActive) return;
            _comparing = true; EditorImage.Source = _beforeBitmap; LayoutEditorImage(); e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key != Key.Space || !_comparing) return;
            StopComparing(); e.Handled = true;
        }, RoutingStrategies.Tunnel);
        EditorBeforeButton.LostFocus += (_, _) => StopComparing();
        Deactivated += (_, _) => { StopComparing(); CloseEditorHelp(); };
        AddHandler(KeyDownEvent, OnEditorKey, RoutingStrategies.Tunnel);
        Closing += OnEditorClosing;
        Closed += async (_, _) =>
        {
            _closed = true; _lifetime.Cancel(); _renderRequest?.Cancel(); _previewRequest?.Cancel();
            Strings.Localizer.Changed -= OnEditorLanguageChanged;
            EditorImage.Source = null;
            if (_bitmap != _beforeBitmap) _bitmap?.Dispose();
            _beforeBitmap?.Dispose();
            try { if (_session is { } session) await session.DisposeAsync(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning($"Editor cleanup: {ex}"); }
            finally { _lifetime.Dispose(); }
        };
        Strings.Localizer.Changed += OnEditorLanguageChanged;
        EditorLanguageBox.SelectionChanged += async (_, _) =>
        {
            if (_selectingLanguage || !Ready || EditorLanguageBox.SelectedItem is not LanguageInfo language || language.Code == LanguageService.Current) return;
            try
            {
                if (Owner is MainWindow main) await main.Actions.ExecuteAsync(MainWindow.ActionId(language.Code));
                else await LanguageService.ApplyAsync(language.Code, _lifetime.Token);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (LanguageCatalogException) { EditorStatus.Text = L.F("language.loadFailed", language.NativeName); }
        };
        UpdateEditorState();
    }

    internal static async Task<CloseResult?> ShowAsync(Window owner, string source, int? page, IReadOnlyList<ImageEdit> edits,
        Func<SaveFormatInfo, int> quality, Func<Task<VulkanStatus>> gpu, EditorTool initialTool = EditorTool.None, int? frameIndex = null, ImageSaveOptions? encoding = null,
        bool originalSave = true, EditingPosition? position = null)
    {
        var window = new EditorWindow(source, page, edits, quality, gpu, initialTool, frameIndex, encoding, originalSave)
            { Icon = owner.Icon, _initialPosition = position };
        await window.ShowDialog<object?>(owner);
        return window.SavedPath is { } saved ? new(saved, window._discardedOnClose, window._savedPosition) : null;
    }

    private async Task LoadEditorAsync()
    {
        _busy = true; UpdateEditorState(); EditorStatus.Text = L.T("editor.loading");
        try
        {
            var session = await ImageEditorSession.CreateAsync(_source, _page, _lifetime.Token, _frameIndex);
            if (_closed) { await session.DisposeAsync(); return; }
            _session = session;
            await LanguageService.ScanAsync();
            _selectingLanguage = true;
            EditorLanguageBox.ItemsSource = Languages.Supported.Where(language => LanguageService.IsAvailable(language.Code)).ToArray();
            EditorLanguageBox.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<LanguageInfo>((language, _) => new TextBlock { Text = language?.NativeName ?? "" });
            EditorLanguageBox.SelectedItem = Languages.Get(LanguageService.Current);
            _selectingLanguage = false;
            _before = await session.RenderAsync([], _lifetime.Token);
            EditorRasterNote.IsVisible = session.NeedsRasterNotice;
            var beforeBitmap = await Task.Run(() => EditorBitmap(_before), _lifetime.Token);
            if (_closed) { beforeBitmap.Dispose(); return; }
            _beforeBitmap = beforeBitmap;
            var basis = _edits.Edits.Count == 0 ? _before : await session.RenderAsync(_edits.Edits, _lifetime.Token);
            var bitmap = basis == _before ? beforeBitmap : await Task.Run(() => EditorBitmap(basis), _lifetime.Token);
            if (_closed) { if (bitmap != beforeBitmap) bitmap.Dispose(); return; }
            _basis = basis; _bitmap = bitmap; EditorImage.Source = bitmap;
            EditorStatus.Text = L.T("editor.previewNote"); LayoutEditorImage(); RefreshEditorTool();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Trace.TraceError($"Editor load: {ex}"); if (!_closed) EditorStatus.Text = L.T("status.editFailed"); }
        finally { _busy = false; if (!_closed) UpdateEditorState(); }
    }

    private static WriteableBitmap EditorBitmap(EditorPreview frame)
    {
        var bitmap = new WriteableBitmap(new PixelSize(frame.PixelSize.Width, frame.PixelSize.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        try
        {
            using var buffer = bitmap.Lock();
            for (var y = 0; y < frame.PixelSize.Height; y++)
                Marshal.Copy(frame.Bgra, y * frame.PixelSize.Width * 4, buffer.Address + (nint)y * buffer.RowBytes, frame.PixelSize.Width * 4);
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private void StopComparing()
    {
        if (!_comparing) return;
        _comparing = false; EditorImage.Source = _bitmap; LayoutEditorImage();
    }

    private void SetEditorBitmap(WriteableBitmap bitmap)
    {
        var previous = _bitmap; _bitmap = bitmap;
        if (!_comparing) EditorImage.Source = bitmap;
        if (previous != _beforeBitmap) previous?.Dispose();
        LayoutEditorImage();
    }

    private async Task<bool> RenderEditorHistoryAsync()
    {
        _previewRequest?.Cancel(); _renderRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _renderRequest = request; _busy = true; UpdateEditorState();
        try
        {
            var frame = await _session!.RenderAsync(_edits.Edits, request.Token);
            var bitmap = await Task.Run(() => EditorBitmap(frame), request.Token);
            if (_closed || request.IsCancellationRequested) { bitmap.Dispose(); return false; }
            _basis = frame; _draftPreview = null; SetEditorBitmap(bitmap); EditorStatus.Text = L.T("editor.previewNote");
            return true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return false; }
        catch (Exception ex) { Trace.TraceError($"Editor render: {ex}"); if (!_closed) EditorStatus.Text = L.T("status.editFailed"); return false; }
        finally { if (_renderRequest == request) { _renderRequest = null; _busy = false; } if (!_closed) UpdateEditorState(); }
    }

    private async Task<bool> ApplyEditorStepAsync(ImageEdit edit)
    {
        if (!Ready) return false;
        var checkpoint = _edits.Capture(); _edits.Apply(edit);
        var render = RenderEditorHistoryAsync(); _rendering = render;
        var success = await render;
        if (!success) _edits.Restore(checkpoint);
        UpdateEditorState();
        return success;
    }

    private async Task PreviewEditorDraftAsync()
    {
        if (_closed || _basis is not { } basis) return;
        _previewRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _previewRequest = request;
        var adjustment = _draft; var effect = _effectDraft;
        // Statistics and spatial radii must use the same Q16 input as Apply/Save, before the final proxy resize.
        var fullPreview = effect?.Kind is EditKind.ShadowsHighlights or EditKind.Clarity or EditKind.AutoEnhance
            or EditKind.NoiseReduction or EditKind.FilmGrain or EditKind.RedEye or EditKind.SpotRepair or EditKind.Mosaic or EditKind.RegionBlur or EditKind.Annotation or EditKind.Watermark or EditKind.Canvas or EditKind.Border;
        var steps = fullPreview ? _edits.Edits.Append(effect!).ToArray() : null;
        try
        {
            await Task.Delay(100, request.Token);
            var preview = fullPreview
                ? await _session!.RenderAsync(steps!, request.Token)
                : effect is null
                ? await ImageEditorSession.PreviewAdjustmentAsync(basis, adjustment, request.Token)
                : await ImageEditorSession.PreviewEditAsync(basis, effect, request.Token);
            var bitmap = await Task.Run(() => EditorBitmap(preview), request.Token);
            if (_closed || request.IsCancellationRequested) { bitmap.Dispose(); return; }
            _draftPreview = preview; SetEditorBitmap(bitmap);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { Trace.TraceError($"Editor preview: {ex}"); if (!_closed) EditorStatus.Text = L.T("status.editFailed"); }
        finally { if (_previewRequest == request) _previewRequest = null; }
    }

    private async Task CommitEditorDraftAsync()
    {
        if (!HasDraft && _tool == EditorTool.BlackWhite) _effectDraft = ImageEdit.BlackWhite(new());
        if (!HasDraft) return;
        var step = DraftEdit!; var adjustment = _draft; var effect = _effectDraft; var previousPreview = _draftPreview;
        _draft = new(); _effectDraft = null; _draftPreview = null; _previewRequest?.Cancel();
        if (!await ApplyEditorStepAsync(step)) { _draft = adjustment; _effectDraft = effect; _draftPreview = previousPreview; }
        else if (RegionActive) CancelEditorCrop();
        RefreshEditorTool();
    }

    private async Task CancelEditorDraftAsync()
    {
        if (RegionActive) { CancelEditorCrop(); _regionStrength = RegionEffectSettings.DefaultStrength; }
        _draft = new(); _effectDraft = null; _draftPreview = null; _previewRequest?.Cancel();
        if (_basis is { } basis)
        {
            try
            {
                var bitmap = await Task.Run(() => EditorBitmap(basis), _lifetime.Token);
                if (_closed) bitmap.Dispose(); else SetEditorBitmap(bitmap);
            }
            catch (OperationCanceledException) when (_closed) { return; }
        }
        RefreshEditorTool(); UpdateEditorState();
    }

    private void UpdateEditorState()
    {
        Title = (IsDirty ? "* " : "") + L.T("editor.title") + " · " + Path.GetFileName(_source);
        EditorCatalog.IsEnabled = Ready; EditorToolPanel.IsEnabled = Ready;
        if (EditorToolPanel.Children.OfType<Button>().FirstOrDefault(button => button.Name == "EditorApplyButton") is { } apply)
        {
            if (RegionActive) apply.IsVisible = HasDraft;
            apply.IsEnabled = Ready && HasDraft;
        }
        EditorUndoButton.IsEnabled = Ready && (HasDraft || HasPendingCrop || _edits.CanUndo);
        EditorRedoButton.IsEnabled = Ready && !HasDraft && !HasPendingCrop && _edits.CanRedo;
        EditorBeforeButton.IsEnabled = Ready && !CropActive;
        EditorSaveButton.IsEnabled = Ready;
        EditorSaveOriginalButton.IsEnabled = Ready && CanSaveOriginal && (IsDirty || SavedPath is { } saved && !_session!.IsOriginalPath(saved));
        EditorSaveRecipe.IsEnabled = Ready;
        EditorLoadRecipe.IsEnabled = Ready && !HasDraft && !HasPendingCrop;
        EditorLanguageBox.IsEnabled = Ready;
        EditorStopButton.IsVisible = _saving;
        UpdateEditorViewButtons();
    }

    private async void OnEditorUndo(object? sender, RoutedEventArgs e)
    {
        if (!Ready) return;
        if (HasDraft) { await CancelEditorDraftAsync(); return; }
        if (HasPendingCrop) { CancelEditorCrop(); UpdateEditorCropOverlay(); return; }
        CancelEditorCrop();
        var checkpoint = _edits.Capture();
        if (_edits.Undo())
        {
            var render = RenderEditorHistoryAsync(); _rendering = render;
            if (!await render) _edits.Restore(checkpoint);
            RefreshEditorTool();
        }
    }
    private async void OnEditorRedo(object? sender, RoutedEventArgs e)
    {
        if (!Ready || HasDraft || HasPendingCrop) return;
        CancelEditorCrop();
        var checkpoint = _edits.Capture();
        if (_edits.Redo())
        {
            var render = RenderEditorHistoryAsync(); _rendering = render;
            if (!await render) _edits.Restore(checkpoint);
            RefreshEditorTool();
        }
    }
    private async void OnEditorSave(object? sender, RoutedEventArgs e) => await SaveEditorAsAsync();
    private async void OnEditorSaveOriginal(object? sender, RoutedEventArgs e) => await SaveEditorOriginalAsync();
    private void OnEditorDone(object? sender, RoutedEventArgs e) => Close();
    private void OnEditorStop(object? sender, RoutedEventArgs e) => _saveRequest?.Cancel();

    private void OnEditorKey(object? sender, KeyEventArgs e)
    {
        var command = EditorCommandModifiers;
        var escape = e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None;
        var undo = e.Key == Key.Z && e.KeyModifiers == command;
        var redo = e.Key == Key.Y && e.KeyModifiers == command || e.Key == Key.Z && e.KeyModifiers == (command | KeyModifiers.Shift);
        if (_editorPointer is not null)
        {
            if (escape || undo) CancelEditorGesture();
            // A drag has no stable result yet. Keep shortcuts from saving or transforming it mid-gesture.
            e.Handled = true;
            return;
        }
        var source = e.Source as Visual;
        if ((undo || redo) && source?.FindAncestorOfType<TextBox>(true) is not null) return;
        if (source?.FindAncestorOfType<ComboBox>(true)?.IsDropDownOpen == true) return;
        if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.None)
        {
            ShowEditorGuide(sender, e);
            e.Handled = true;
            return;
        }
        if (escape && CloseEditorHelp()) { e.Handled = true; return; }
        if (HandleEditorViewKey(e)) { e.Handled = true; return; }
        if (e.KeyModifiers == command && e.Key == Key.S) { _ = SaveEditorAsAsync(); e.Handled = true; }
        else if (undo || escape && HasPendingCrop) { OnEditorUndo(null, e); e.Handled = true; }
        else if (redo) { OnEditorRedo(null, e); e.Handled = true; }
        else if (escape) { Close(); e.Handled = true; }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && HasPendingCrop
            && source?.FindAncestorOfType<TextBox>(true) is null && source?.FindAncestorOfType<Button>(true) is null)
        { _ = CommitEditorCropAsync(); e.Handled = true; }
    }

    private void OnEditorLanguageChanged(object? sender, EventArgs e)
    {
        if (_closed || !CheckAccess()) return;
        // Numeric resize inputs are tentative UI values. Rebuilding their controls would discard them.
        // Loc updates the existing labels in place; only crop's string-based ratio list needs rebuilding.
        BuildCatalog();
        if (CropActive) RefreshEditorTool();
        UpdateEditorLocalOverlay();
        UpdateEditorState();
        _selectingLanguage = true; EditorLanguageBox.SelectedItem = Languages.Get(LanguageService.Current); _selectingLanguage = false;
        EditorStatus.Text = L.T("editor.previewNote");
    }

    private async void OnEditorClosing(object? sender, WindowClosingEventArgs e)
    {
        CancelEditorGesture();
        if (_closeConfirmed) return;
        if (_saving) { e.Cancel = true; _saveRequest?.Cancel(); return; }
        if (!IsDirty) return;
        e.Cancel = true;
        if (_askingClose) return;
        _askingClose = true;
        try
        {
            // "Save" overwrites the original when it can (user request 2026-11-05); the question names the overwrite.
            var overwrite = CanSaveOriginal;
            var choice = await ChoiceDialog.ShowAsync(this, L.T("edit.confirmTitle"),
                L.F(overwrite ? "edit.confirmOverwrite" : "edit.confirmMessage", Path.GetFileName(_source)),
                [L.T(overwrite ? "edit.saveOriginal" : "edit.save"), L.T("edit.discard"), L.T("common.cancel")], 0, 2);
            if (choice == 2 || choice == 0 && !await (overwrite ? SaveEditorOriginalAsync(confirmed: true) : SaveEditorAsAsync())) return;
            _discardedOnClose = choice == 1;
            _closeConfirmed = true; Close();
        }
        finally { _askingClose = false; }
    }
}
