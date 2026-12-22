using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using PixelRect = Picvium.Core.Imaging.PixelRect;

namespace Picvium.App;

internal partial class EditorWindow
{
    private enum EditorCropDrag { None, New, Move, Corner }
    private PixelRect _editorCropArea, _editorCropStartArea;
    private Point _editorCropStart, _editorCropImageStart;
    private EditorCropDrag _editorCropDrag;
    private int _editorCropCorner, _editorCropRatioIndex;
    private bool _updatingCropInputs;
    private readonly Rectangle[] _editorCropHandles = Enumerable.Range(0, 4).Select(_ => new Rectangle
    { Width = 9, Height = 9, Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 1, IsVisible = false }).ToArray();
    private readonly Line[] _editorCropGuides = Enumerable.Range(0, 4).Select(_ => new Line { Stroke = Brushes.White, Opacity = 0.5, StrokeThickness = 1 }).ToArray();
    private NumericUpDown? _cropX, _cropY, _cropWidth, _cropHeight;
    private Button? _applyCropButton;
    private bool CropActive => _tool == EditorTool.Crop;
    private bool RegionActive => _tool is EditorTool.Mosaic or EditorTool.RegionBlur;
    private bool SelectionActive => CropActive || RegionActive;
    private bool HasPendingCrop => CropActive && _editorCropArea.Width > 0 && _editorCropArea.Height > 0
        && (_basis is null || _editorCropArea != new PixelRect(0, 0, _basis.ImageSize.Width, _basis.ImageSize.Height));

    private void InitializeEditorCrop()
    {
        foreach (var guide in _editorCropGuides) EditorCropOverlay.Children.Add(guide);
        foreach (var handle in _editorCropHandles) EditorCropOverlay.Children.Add(handle);
        EditorViewport.PointerPressed += OnEditorCropPressed;
        EditorViewport.PointerMoved += OnEditorCropMoved;
        EditorViewport.PointerReleased += OnEditorCropReleased;
    }

    private (double Left, double Top, double Scale) EditorImageLayout()
        => ((EditorViewport.Bounds.Width - EditorImage.Width) / 2 + _editorPan.X, (EditorViewport.Bounds.Height - EditorImage.Height) / 2 + _editorPan.Y,
            EditorImage.Width / _basis!.ImageSize.Width);

    private (double X, double Y) EditorImagePoint(Point point)
    {
        // Use the arranged bitmap bounds for pixel coverage. Rounding the display to physical
        // pixels can shift the hit point by several source pixels when zoomed out.
        if (RegionActive && EditorImage.Bounds.Width > 0 && EditorImage.Bounds.Height > 0
            && EditorImage.TranslatePoint(default, EditorViewport) is { } origin)
            return ((point.X - origin.X) * _basis!.ImageSize.Width / EditorImage.Bounds.Width,
                (point.Y - origin.Y) * _basis.ImageSize.Height / EditorImage.Bounds.Height);
        var (left, top, scale) = EditorImageLayout();
        return ((point.X - left) / scale, (point.Y - top) / scale);
    }

    private Rect EditorCropFrameBounds()
    {
        var (left, top, scale) = EditorImageLayout();
        return new(left + _editorCropArea.X * scale, top + _editorCropArea.Y * scale,
            _editorCropArea.Width * scale, _editorCropArea.Height * scale);
    }

    private void BuildEditorCropTool()
    {
        if (_basis is null) return;
        EditorCropOverlay.IsVisible = true;
        var ratios = new ComboBox { Name = "EditorCropRatio", ItemsSource = CropSelection.Ratios.Select(ratio => ratio.Label switch
        { "free" => L.T("crop.ratio.free"), "original" => L.T("crop.ratio.original"), var label => label }).ToArray(),
            SelectedIndex = _editorCropRatioIndex, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        ratios.SelectionChanged += (_, _) =>
        {
            if (ratios.SelectedIndex < 0) return;
            _editorCropRatioIndex = ratios.SelectedIndex;
            if (_editorCropArea.Width > 0)
            {
                var ratio = CropSelection.Resolve(CropSelection.Ratios[_editorCropRatioIndex].Ratio, _basis.ImageSize);
                _editorCropArea = CropSelection.FromDrag(_editorCropArea.X, _editorCropArea.Y,
                    _editorCropArea.X + _editorCropArea.Width, _editorCropArea.Y + _editorCropArea.Height, ratio, _basis.ImageSize);
                UpdateEditorCropOverlay();
            }
        };
        AddEditorField("crop.ratioName", ratios);
        BuildEditorSelectionInputs();
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 }; Loc.SetKey(hint, "crop.dragHint"); EditorToolPanel.Children.Add(hint);
        _applyCropButton = EditorButton("EditorApplyCrop", "crop.apply", () => _ = CommitEditorCropAsync());
        EditorToolPanel.Children.Add(_applyCropButton);
        EditorToolPanel.Children.Add(EditorButton("EditorResetCrop", "editor.reset", () => { CancelEditorCrop(); RefreshEditorTool(); }));
        UpdateEditorCropOverlay();
    }

    private void BuildEditorSelectionInputs()
    {
        var prefix = RegionActive ? "EditorRegion" : "EditorCrop";
        NumericUpDown Number(string name, int minimum, int maximum) => new()
        { Name = name, Minimum = minimum, Maximum = maximum, Increment = 1, FormatString = "0" };
        _cropX = Number(prefix + "X", 0, _basis!.ImageSize.Width - 1);
        _cropY = Number(prefix + "Y", 0, _basis.ImageSize.Height - 1);
        _cropWidth = Number(prefix + "Width", 1, _basis.ImageSize.Width);
        _cropHeight = Number(prefix + "Height", 1, _basis.ImageSize.Height);
        AddEditorField("editor.cropX", _cropX); AddEditorField("editor.cropY", _cropY);
        AddEditorField("resize.width", _cropWidth); AddEditorField("resize.height", _cropHeight);
        foreach (var number in new[] { _cropX, _cropY, _cropWidth, _cropHeight })
            number.ValueChanged += (_, _) => CropFromEditorInputs(number == _cropHeight);
    }

    private void CropFromEditorInputs(bool fromHeight)
    {
        if (_updatingCropInputs || _buildingTool || !Ready || _cropWidth?.Value is not { } w || _cropHeight?.Value is not { } h) return;
        var size = _basis!.ImageSize;
        var x = (int)(_cropX?.Value ?? 0); var y = (int)(_cropY?.Value ?? 0);
        var ratio = RegionActive ? 0 : CropSelection.Resolve(CropSelection.Ratios[_editorCropRatioIndex].Ratio, size);
        if (ratio > 0) { if (fromHeight) w = (decimal)((double)h * ratio); else h = (decimal)((double)w / ratio); }
        _editorCropArea = CropSelection.FromDrag(x, y, x + (double)w, y + (double)h, ratio, size);
        UpdateEditorCropOverlay();
        SyncEditorRegionDraft();
    }

    private void OnEditorCropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!SelectionActive || !Ready || _comparing || !e.GetCurrentPoint(EditorViewport).Properties.IsLeftButtonPressed) return;
        _editorCropStart = e.GetPosition(EditorViewport); _editorCropStartArea = _editorCropArea;
        var start = EditorImagePoint(_editorCropStart);
        _editorCropImageStart = new(start.X, start.Y);
        _editorCropDrag = EditorCropDrag.New;
        if (_editorCropArea.Width > 0)
        {
            var frame = EditorCropFrameBounds();
            Point[] corners = [frame.TopLeft, frame.TopRight, frame.BottomRight, frame.BottomLeft];
            for (var i = 0; i < 4; i++)
                if (Math.Abs(_editorCropStart.X - corners[i].X) <= 12 && Math.Abs(_editorCropStart.Y - corners[i].Y) <= 12)
                { _editorCropDrag = EditorCropDrag.Corner; _editorCropCorner = i; break; }
            if (_editorCropDrag == EditorCropDrag.New && frame.Contains(_editorCropStart)) _editorCropDrag = EditorCropDrag.Move;
        }
        if (_editorCropDrag == EditorCropDrag.New && (start.X < 0 || start.Y < 0
            || start.X >= _basis!.ImageSize.Width || start.Y >= _basis.ImageSize.Height))
        {
            _editorCropDrag = EditorCropDrag.None;
            return;
        }
        CaptureEditorGesture(e, () =>
        {
            _editorCropDrag = EditorCropDrag.None;
            _editorCropArea = _editorCropStartArea;
            UpdateEditorCropOverlay();
        });
    }

    private void OnEditorCropMoved(object? sender, PointerEventArgs e)
    {
        if (!SelectionActive || !Ready || _editorCropDrag == EditorCropDrag.None) return;
        e.Handled = true;
        UpdateEditorDragArea(e.GetPosition(EditorViewport));
    }

    private void UpdateEditorDragArea(Point point)
    {
        if (!RegionDrag.Moved(_editorCropStart, point))
        {
            if (_editorCropArea != _editorCropStartArea) { _editorCropArea = _editorCropStartArea; UpdateEditorCropOverlay(); }
            return;
        }
        var at = EditorImagePoint(point);
        var start = _editorCropImageStart; var scale = EditorImageLayout().Scale;
        var size = _basis!.ImageSize;
        var ratio = RegionActive ? 0 : CropSelection.Resolve(CropSelection.Ratios[_editorCropRatioIndex].Ratio, size);
        _editorCropArea = _editorCropDrag switch
        {
            EditorCropDrag.Move => CropSelection.Move(_editorCropStartArea, (point.X - _editorCropStart.X) / scale, (point.Y - _editorCropStart.Y) / scale, size),
            EditorCropDrag.Corner => CropSelection.ResizeCorner(_editorCropStartArea, _editorCropCorner, at.X, at.Y, ratio, size),
            EditorCropDrag.New when RegionActive => RegionDrag.Area(start, new Point(at.X, at.Y), size),
            _ => CropSelection.FromDrag(start.X, start.Y, at.X, at.Y, ratio, size),
        };
        UpdateEditorCropOverlay();
    }

    private void OnEditorCropReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_editorCropDrag == EditorCropDrag.None) return;
        e.Handled = true;
        var point = e.GetPosition(EditorViewport);
        if (!SelectionActive || !Ready || e.InitialPressMouseButton != MouseButton.Left || !RegionDrag.Moved(_editorCropStart, point))
        { CancelEditorGesture(); return; }
        // The final pointer position may differ from the last move, especially for fast drags.
        UpdateEditorDragArea(point);
        _editorCropDrag = EditorCropDrag.None;
        ReleaseEditorGesture();
        if (!RegionActive) return;
        if (HasDraft)
        {
            // A rectangle typed in the coordinate fields stays adjustable until explicitly applied.
            SyncEditorRegionDraft();
            return;
        }
        var edit = EditorRegionEdit();
        _editorCropArea = default;
        UpdateEditorCropOverlay();
        if (edit is not null) _ = ApplyEditorStepAsync(edit);
    }

    private void UpdateEditorCropOverlay()
    {
        if (!SelectionActive || _basis is null || _comparing) { EditorCropOverlay.IsVisible = false; return; }
        EditorCropOverlay.IsVisible = true;
        var selected = _editorCropArea.Width > 0 && _editorCropArea.Height > 0;
        var frame = EditorCropFrameBounds();
        EditorCropShade.Data = selected && CropActive ? new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(EditorViewport.Bounds.Size)), new RectangleGeometry(frame)) : null;
        EditorCropFrame.IsVisible = selected;
        Canvas.SetLeft(EditorCropFrame, frame.X); Canvas.SetTop(EditorCropFrame, frame.Y);
        EditorCropFrame.Width = frame.Width; EditorCropFrame.Height = frame.Height;
        Point[] corners = [frame.TopLeft, frame.TopRight, frame.BottomRight, frame.BottomLeft];
        for (var i = 0; i < 4; i++)
        {
            var handle = _editorCropHandles[i]; handle.IsVisible = selected && (CropActive || HasDraft);
            Canvas.SetLeft(handle, corners[i].X - 4.5); Canvas.SetTop(handle, corners[i].Y - 4.5);
            var guide = _editorCropGuides[i]; guide.IsVisible = selected && CropActive;
            var fraction = (i % 2 + 1) / 3.0;
            guide.StartPoint = i < 2 ? new(frame.X + frame.Width * fraction, frame.Top) : new(frame.Left, frame.Y + frame.Height * fraction);
            guide.EndPoint = i < 2 ? new(frame.X + frame.Width * fraction, frame.Bottom) : new(frame.Right, frame.Y + frame.Height * fraction);
        }
        _updatingCropInputs = true;
        try
        {
            if (_cropX is not null) _cropX.Value = _editorCropArea.X;
            if (_cropY is not null) _cropY.Value = _editorCropArea.Y;
            if (_cropWidth is not null) _cropWidth.Value = selected ? _editorCropArea.Width : _basis.ImageSize.Width;
            if (_cropHeight is not null) _cropHeight.Value = selected ? _editorCropArea.Height : _basis.ImageSize.Height;
        }
        finally { _updatingCropInputs = false; }
        if (_applyCropButton is not null) _applyCropButton.IsEnabled = HasPendingCrop;
        UpdateEditorState();
    }

    private void CancelEditorCrop()
    {
        _editorCropArea = default; _editorCropDrag = EditorCropDrag.None;
        EditorCropOverlay.IsVisible = false;
    }

    private async Task CommitEditorCropAsync()
    {
        if (!Ready || !HasPendingCrop) return;
        var area = _editorCropArea; CancelEditorCrop();
        if (!await ApplyEditorStepAsync(ImageEdit.Crop(area))) _editorCropArea = area;
        RefreshEditorTool();
    }
}
