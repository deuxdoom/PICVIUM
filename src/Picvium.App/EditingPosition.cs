using Picvium.Core.Editing;
using Picvium.Core.Viewing;

namespace Picvium.App;

// Preserve the physical width and relative centre even when a RAW preview or PDF page becomes a raster.
// The display proxy's pixel dimensions are deliberately absent.
internal readonly record struct EditingPosition(double PixelWidth, DipVector RelativePan, bool Fit, bool WidthFit, bool Top)
{
    internal static EditingPosition From(DipSize display, DipVector pan, double scale, bool fit, bool widthFit = false, bool top = false)
        => new(display.Width * scale, new(pan.X / display.Width, pan.Y / display.Height), fit, widthFit, top);

    internal double Zoom(double unitWidth, double scale)
        => Math.Min(ViewZoom.Maximum, PixelWidth / (unitWidth * scale));

    internal DipVector Pan(DipSize display)
        => new(RelativePan.X * display.Width, RelativePan.Y * display.Height);

    internal static DipVector Transform(DipVector delta, EditKind kind, bool undo) => kind switch
    {
        EditKind.RotateRight => undo ? new(delta.Y, -delta.X) : new(-delta.Y, delta.X),
        EditKind.RotateLeft => undo ? new(-delta.Y, delta.X) : new(delta.Y, -delta.X),
        EditKind.Rotate180 => new(-delta.X, -delta.Y),
        EditKind.FlipHorizontal => new(-delta.X, delta.Y),
        EditKind.FlipVertical => new(delta.X, -delta.Y),
        _ => delta,
    };
}

public partial class MainWindow
{
    private EditingPosition? CaptureViewerPosition()
    {
        var display = DisplayedImageSize(_zoom);
        return HasImage && !display.IsEmpty
            ? EditingPosition.From(display, _offset, RenderScaling, _fitMode, _viewerWidthFit || _pdfWidthFit, _pdfWidthAtTop)
            : null;
    }

    private void RestoreViewerPosition(EditingPosition? position)
    {
        if (_windowClosed || !HasImage || position is not { } view) return;
        _fitMode = view.Fit;
        _pdfWidthFit = view.WidthFit && IsPdfPageView;
        _viewerWidthFit = view.WidthFit && !IsPdfPageView;
        _pdfWidthAtTop = view.Top && view.WidthFit;
        _zoom = view.Zoom(DisplayedImageSize(1).Width, RenderScaling);
        _offset = view.Pan(DisplayedImageSize(_zoom));
        UpdateView();
    }
}

internal partial class EditorWindow
{
    private EditingPosition? _initialPosition, _savedPosition;

    private EditingPosition? CaptureEditorPosition()
    {
        var display = ViewFit.DisplaySize(_editorViewSize, _editorZoom, RenderScaling);
        return display.IsEmpty ? null : EditingPosition.From(display, _editorOffset, RenderScaling, _editorFit);
    }

    private void StartEditorView()
    {
        _editorFit = true;
        _editorOffset = default;
        if (_initialPosition is { } position && (!position.Fit || position.WidthFit))
        {
            _editorFit = false;
            _editorZoom = position.Zoom(_editorViewSize.Width / RenderScaling, RenderScaling);
            _editorOffset = position.Pan(ViewFit.DisplaySize(_editorViewSize, _editorZoom, RenderScaling));
        }
        _initialPosition = null;
    }
}
