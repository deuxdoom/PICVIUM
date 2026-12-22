using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Picvium.Core.Editing;

namespace Picvium.App;

/// <summary>Keyboard/pointer RGB master curve editor. Point data remains immutable in committed history.</summary>
internal sealed class EditorCurvePlot : Control
{
    public static readonly StyledProperty<IBrush> CurveBrushProperty = AvaloniaProperty.Register<EditorCurvePlot, IBrush>(nameof(CurveBrush), Brushes.DeepSkyBlue);
    public static readonly StyledProperty<IBrush> GridBrushProperty = AvaloniaProperty.Register<EditorCurvePlot, IBrush>(nameof(GridBrush), Brushes.Gray);
    public static readonly StyledProperty<IBrush> PointBrushProperty = AvaloniaProperty.Register<EditorCurvePlot, IBrush>(nameof(PointBrush), Brushes.White);
    public IBrush CurveBrush { get => GetValue(CurveBrushProperty); set => SetValue(CurveBrushProperty, value); }
    public IBrush GridBrush { get => GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public IBrush PointBrush { get => GetValue(PointBrushProperty); set => SetValue(PointBrushProperty, value); }
    internal CurveSettings Curve { get; private set; } = new();
    internal int SelectedIndex { get; private set; }
    internal CurvePoint Selected => Curve.Points[SelectedIndex];
    internal bool CanRemove => SelectedIndex > 0 && SelectedIndex < Curve.Points.Length - 1;
    internal event EventHandler? CurveChanged;
    internal event EventHandler? SelectionChanged;
    private bool _dragging;

    static EditorCurvePlot() => AffectsRender<EditorCurvePlot>(CurveBrushProperty, GridBrushProperty, PointBrushProperty, IsFocusedProperty);
    public EditorCurvePlot() { Focusable = true; ClipToBounds = true; }
    internal void Initialize(CurveSettings curve) { curve.Validate(); Curve = curve; SelectedIndex = 0; InvalidateVisual(); }
    private Point Position(CurvePoint point) => new(8 + point.X * Math.Max(1, Bounds.Width - 16), 8 + (1 - point.Y) * Math.Max(1, Bounds.Height - 16));
    private CurvePoint Normalize(Point point) => new(Math.Clamp((point.X - 8) / Math.Max(1, Bounds.Width - 16), 0, 1),
        Math.Clamp(1 - (point.Y - 8) / Math.Max(1, Bounds.Height - 16), 0, 1));
    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    private void Select(int index) { SelectedIndex = index; SelectionChanged?.Invoke(this, EventArgs.Empty); InvalidateVisual(); }
    private void SetPoints(CurvePoint[] points)
    {
        var value = new CurveSettings { Points = points.ToImmutableArray() }; value.Validate(); Curve = value;
        SelectedIndex = Math.Min(SelectedIndex, points.Length - 1);
        CurveChanged?.Invoke(this, EventArgs.Empty); SelectionChanged?.Invoke(this, EventArgs.Empty); InvalidateVisual();
    }
    internal void MoveSelected(double x, double y)
    {
        var points = Curve.Points.ToArray();
        if (SelectedIndex == 0) x = 0;
        else if (SelectedIndex == points.Length - 1) x = 1;
        else
        {
            var left = points[SelectedIndex - 1].X; var right = points[SelectedIndex + 1].X;
            var padding = Math.Min(.001, (right - left) / 4);
            x = Math.Clamp(x, left + padding, right - padding);
        }
        points[SelectedIndex] = new(x, Math.Clamp(y, 0, 1)); SetPoints(points);
    }
    internal void RemoveSelected()
    {
        if (!CanRemove) return;
        var points = Curve.Points.ToList(); points.RemoveAt(SelectedIndex); SelectedIndex--;
        SetPoints(points.ToArray());
    }
    internal void AddPoint()
    {
        if (Curve.Points.Length == 32) return;
        var gap = Enumerable.Range(1, Curve.Points.Length - 1).MaxBy(i => Curve.Points[i].X - Curve.Points[i - 1].X);
        var x = (Curve.Points[gap].X + Curve.Points[gap - 1].X) / 2;
        AddAt(new(x, Curve.Apply(x)));
    }
    private void AddAt(CurvePoint point)
    {
        if (Curve.Points.Length == 32) return;
        var near = Enumerable.Range(0, Curve.Points.Length).MinBy(i => Math.Abs(Curve.Points[i].X - point.X));
        if (Math.Abs(Curve.Points[near].X - point.X) < .002) { Select(near); MoveSelected(point.X, point.Y); return; }
        var points = Curve.Points.ToList(); var index = points.FindIndex(p => p.X > point.X);
        points.Insert(index, point); SelectedIndex = index; SetPoints(points.ToArray());
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e); Focus();
        var position = e.GetPosition(this);
        var index = Enumerable.Range(0, Curve.Points.Length).MinBy(i => Distance(Position(Curve.Points[i]), position));
        var nearby = Distance(Position(Curve.Points[index]), position) <= 10;
        var buttons = e.GetCurrentPoint(this).Properties;
        if (buttons.IsRightButtonPressed) { if (nearby) { Select(index); RemoveSelected(); } e.Handled = true; return; }
        if (!buttons.IsLeftButtonPressed) return;
        if (nearby) Select(index); else AddAt(Normalize(position));
        _dragging = true; e.Pointer.Capture(this); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e); if (!_dragging) return;
        var point = Normalize(e.GetPosition(this)); MoveSelected(point.X, point.Y); e.Handled = true;
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    { base.OnPointerReleased(e); _dragging = false; e.Pointer.Capture(null); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    { base.OnPointerCaptureLost(e); _dragging = false; }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Delete) { RemoveSelected(); e.Handled = true; return; }
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? .1 : .01;
        var point = Selected;
        switch (e.Key)
        {
            case Key.Left: MoveSelected(point.X - step, point.Y); break;
            case Key.Right: MoveSelected(point.X + step, point.Y); break;
            case Key.Up: MoveSelected(point.X, point.Y + step); break;
            case Key.Down: MoveSelected(point.X, point.Y - step); break;
            default: return;
        }
        e.Handled = true;
    }
    public override void Render(DrawingContext context)
    {
        base.Render(context); var grid = new Pen(GridBrush, .7); var curve = new Pen(CurveBrush, 2);
        for (var i = 0; i <= 4; i++)
        {
            var n = i / 4.0;
            context.DrawLine(grid, Position(new(n, 0)), Position(new(n, 1)));
            context.DrawLine(grid, Position(new(0, n)), Position(new(1, n)));
        }
        for (var i = 1; i < Curve.Points.Length; i++) context.DrawLine(curve, Position(Curve.Points[i - 1]), Position(Curve.Points[i]));
        for (var i = 0; i < Curve.Points.Length; i++)
            context.DrawEllipse(i == SelectedIndex ? CurveBrush : PointBrush, null, Position(Curve.Points[i]), i == SelectedIndex ? 5 : 4, i == SelectedIndex ? 5 : 4);
        if (IsFocused) context.DrawRectangle(new Pen(CurveBrush, 1), new Rect(Bounds.Size).Deflate(1));
    }
}
