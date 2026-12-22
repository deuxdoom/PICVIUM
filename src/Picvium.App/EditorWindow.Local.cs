using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Editing;

namespace Picvium.App;

internal partial class EditorWindow
{
    private bool LocalActive => _tool is EditorTool.RedEye or EditorTool.SpotRepair;
    private RedEyeSettings _localEyes = new();
    private SpotRepairSettings _localRepair = new();
    private LocalEditPoint _localTarget, _localSample, _localStrokeOrigin;
    private LocalEditPoint? _localLastDab;
    private bool _localPainting, _localSyncing;
    private NumericUpDown? _localX, _localY, _localSampleX, _localSampleY;
    private CheckBox? _localSampleMode;
    private TextBlock? _localCount;
    private double LocalRadius => _tool == EditorTool.RedEye ? _localEyes.Radius : _localRepair.Radius;

    private void InitializeEditorLocal()
    {
        EditorViewport.PointerPressed += (_, e) =>
        {
            if (!LocalActive || !Ready || _comparing || !e.GetCurrentPoint(EditorViewport).Properties.IsLeftButtonPressed
                || !TryLocalPoint(e.GetPosition(EditorViewport), out var point)) return;
            e.Handled = true;
            if (_tool == EditorTool.SpotRepair && _localSampleMode?.IsChecked == true)
            {
                _localSample = point; _localSampleMode.IsChecked = false; UpdateEditorLocalOverlay(); return;
            }
            var eyes = _localEyes; var repair = _localRepair; var target = _localTarget;
            _localPainting = true; _localStrokeOrigin = point; _localLastDab = null;
            CaptureEditorGesture(e, () =>
            {
                _localPainting = false; _localLastDab = null;
                _localEyes = eyes; _localRepair = repair; _localTarget = target;
                PreviewEditorStroke();
            });
            AddEditorLocalDab(point); PreviewEditorStroke();
        };
        void MoveBrush(PointerEventArgs e)
        {
            if (!LocalActive || !Ready || _comparing || !TryLocalPoint(e.GetPosition(EditorViewport), out var point)) return;
            _localTarget = point;
            if (_localPainting && _tool == EditorTool.SpotRepair && _localLastDab is { } last)
            {
                var dx = (double)point.X - last.X; var dy = (double)point.Y - last.Y; var distance = Math.Sqrt(dx * dx + dy * dy);
                var spacing = Math.Max(1, LocalRadius / 3);
                if (distance >= spacing)
                {
                    var count = _localRepair.Dabs.Length;
                    var steps = (int)Math.Ceiling(distance / spacing);
                    for (var i = 1; i <= steps && _localRepair.Dabs.Length < LocalBrush.MaxDabs; i++)
                        AddEditorLocalDab(new(last.X + (int)Math.Round(dx * i / (double)steps), last.Y + (int)Math.Round(dy * i / (double)steps)));
                    if (_localRepair.Dabs.Length == LocalBrush.MaxDabs) EditorStatus.Text = L.T("editor.localLimit");
                    // A single pointer event may interpolate hundreds of dabs. Render the final stroke once.
                    if (_localRepair.Dabs.Length != count) { PreviewEditorStroke(); return; }
                }
            }
            UpdateEditorLocalOverlay();
        }
        EditorViewport.PointerMoved += (_, e) => MoveBrush(e);
        EditorViewport.PointerReleased += (_, e) =>
        {
            if (!_localPainting) return;
            MoveBrush(e); _localPainting = false; ReleaseEditorGesture(); e.Handled = true;
        };
    }

    private bool TryLocalPoint(Point at, out LocalEditPoint point)
    {
        var image = EditorImagePoint(at); point = new((int)Math.Floor(image.X), (int)Math.Floor(image.Y));
        return point.IsInside(_basis!.ImageSize) && image.X >= 0 && image.Y >= 0;
    }

    private void BuildEditorLocalTool()
    {
        var size = _basis!.ImageSize;
        _localEyes = _effectDraft?.RedEyes ?? new(); _localRepair = _effectDraft?.Repair ?? new();
        _localPainting = false; _localLastDab = null;
        _localTarget = _tool == EditorTool.RedEye && !_localEyes.Centers.IsEmpty ? _localEyes.Centers[^1]
            : _tool == EditorTool.SpotRepair && !_localRepair.Dabs.IsEmpty ? _localRepair.Dabs[^1].Target : new(size.Width / 2, size.Height / 2);
        _localSample = !_localRepair.Dabs.IsEmpty ? _localRepair.Dabs[^1].Source : new(size.Width / 4, size.Height / 2);
        _localSampleX = _localSampleY = null; _localSampleMode = null;
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        Loc.SetKey(hint, _tool == EditorTool.RedEye ? "editor.redEyeHint" : "editor.spotRepairHint"); EditorToolPanel.Children.Add(hint);
        NumericUpDown Coordinate(string name, string key, int maximum, int value, Action<int> set)
        {
            var number = new NumericUpDown { Name = name, Minimum = 0, Maximum = maximum, Increment = 1, FormatString = "0", Value = value };
            number.ValueChanged += (_, _) => { if (!_buildingTool && !_localSyncing && number.Value is { } v) { set((int)v); UpdateEditorLocalOverlay(); } };
            AddEditorField(key, number); return number;
        }
        if (_tool == EditorTool.SpotRepair)
        {
            _localSampleMode = new CheckBox { Name = "EditorLocalSampleMode", IsChecked = _localRepair.Dabs.IsEmpty };
            Loc.SetKey(_localSampleMode, "editor.pickSample"); EditorToolPanel.Children.Add(_localSampleMode);
            _localSampleX = Coordinate("EditorLocalSampleX", "editor.sampleX", size.Width - 1, _localSample.X, v => _localSample = _localSample with { X = v });
            _localSampleY = Coordinate("EditorLocalSampleY", "editor.sampleY", size.Height - 1, _localSample.Y, v => _localSample = _localSample with { Y = v });
        }
        _localX = Coordinate("EditorLocalX", "editor.targetX", size.Width - 1, _localTarget.X, v => _localTarget = _localTarget with { X = v });
        _localY = Coordinate("EditorLocalY", "editor.targetY", size.Height - 1, _localTarget.Y, v => _localTarget = _localTarget with { Y = v });
        EditorToolPanel.Children.Add(EditorButton("EditorLocalAdd", "editor.addLocal", () =>
        { if (_localSampleMode is not null) _localSampleMode.IsChecked = false; _localStrokeOrigin = _localTarget; _localLastDab = null; AddEditorLocalDab(_localTarget); PreviewEditorStroke(); }));
        _localCount = new TextBlock { Name = "EditorLocalCount", TextWrapping = TextWrapping.Wrap }; EditorToolPanel.Children.Add(_localCount);
        AddAdjustment("LocalRadius", "editor.radius", 1, 256, _tool == EditorTool.RedEye ? 12 : 16, 1, () => LocalRadius, v =>
        { _localEyes = _localEyes with { Radius = v }; _localRepair = _localRepair with { Radius = v }; UpdateEditorLocalDraft(); });
        AddAdjustment("LocalAmount", "editor.amount", 0, 100, 100, 1, () => _tool == EditorTool.RedEye ? _localEyes.Amount : _localRepair.Amount, v =>
        { _localEyes = _localEyes with { Amount = v }; _localRepair = _localRepair with { Amount = v }; UpdateEditorLocalDraft(); });
        AddAdjustment("LocalFeather", "editor.feather", 0, 100, 50, 1, () => _tool == EditorTool.RedEye ? _localEyes.Feather : _localRepair.Feather, v =>
        { _localEyes = _localEyes with { Feather = v }; _localRepair = _localRepair with { Feather = v }; UpdateEditorLocalDraft(); });
        if (_tool == EditorTool.RedEye)
            AddAdjustment("RedThreshold", "editor.redThreshold", 1, 3, 1.5, .1, () => _localEyes.Threshold, v =>
            { _localEyes = _localEyes with { Threshold = v }; UpdateEditorLocalDraft(); });
        UpdateEditorLocalOverlay();
    }

    private void AddEditorLocalDab(LocalEditPoint point)
    {
        var count = _tool == EditorTool.RedEye ? _localEyes.Centers.Length : _localRepair.Dabs.Length;
        if (count >= LocalBrush.MaxDabs) { EditorStatus.Text = L.T("editor.localLimit"); return; }
        if (_localLastDab == point) return;
        if (_tool == EditorTool.RedEye) _localEyes = _localEyes with { Centers = _localEyes.Centers.Add(point) };
        else
        {
            var sample = new LocalEditPoint(_localSample.X + point.X - _localStrokeOrigin.X, _localSample.Y + point.Y - _localStrokeOrigin.Y);
            if (!sample.IsInside(_basis!.ImageSize)) return;
            _localRepair = _localRepair with { Dabs = _localRepair.Dabs.Add(new(sample, point)) };
        }
        _localTarget = point; _localLastDab = point;
    }

    private void PreviewEditorStroke()
    {
        UpdateEditorLocalDraft(); UpdateEditorState(); _ = PreviewEditorDraftAsync();
    }

    private void UpdateEditorLocalDraft()
    {
        _effectDraft = _tool == EditorTool.RedEye ? _localEyes.IsNeutral ? null : ImageEdit.RedEye(_localEyes)
            : _localRepair.IsNeutral ? null : ImageEdit.SpotRepair(_localRepair);
        UpdateEditorLocalOverlay();
    }

    private void UpdateEditorLocalOverlay()
    {
        EditorLocalOverlay.Children.Clear(); EditorLocalOverlay.IsVisible = LocalActive && !_comparing && _basis is not null;
        if (!EditorLocalOverlay.IsVisible) return;
        var (left, top, scale) = EditorImageLayout();
        Point At(LocalEditPoint p) => new(left + (p.X + .5) * scale, top + (p.Y + .5) * scale);
        void Circle(LocalEditPoint point, double radius, string color, double opacity = 1)
        {
            var at = At(point); var circle = new Ellipse { Width = radius * scale * 2, Height = radius * scale * 2, StrokeThickness = 1.5, Opacity = opacity };
            circle.Bind(Shape.StrokeProperty, this.GetResourceObservable(color));
            Canvas.SetLeft(circle, at.X - radius * scale); Canvas.SetTop(circle, at.Y - radius * scale); EditorLocalOverlay.Children.Add(circle);
        }
        if (_tool == EditorTool.RedEye) foreach (var center in _localEyes.Centers) Circle(center, LocalRadius, "Accent", .6);
        else
        {
            Circle(_localSample, LocalRadius, "EditorBackAccent");
            var sample = At(_localSample);
            foreach (var delta in new[] { new Vector(6, 0), new Vector(0, 6) })
            {
                var line = new Line { StartPoint = sample - delta, EndPoint = sample + delta, StrokeThickness = 1.5 };
                line.Bind(Shape.StrokeProperty, this.GetResourceObservable("EditorBackAccent")); EditorLocalOverlay.Children.Add(line);
            }
        }
        Circle(_localTarget, LocalRadius, "TextPrimary");
        _localSyncing = true;
        try
        {
            if (_localX is not null) _localX.Value = _localTarget.X; if (_localY is not null) _localY.Value = _localTarget.Y;
            if (_localSampleX is not null) _localSampleX.Value = _localSample.X; if (_localSampleY is not null) _localSampleY.Value = _localSample.Y;
        }
        finally { _localSyncing = false; }
        if (_localCount is not null) _localCount.Text = L.F("editor.localCount", _tool == EditorTool.RedEye ? _localEyes.Centers.Length : _localRepair.Dabs.Length);
    }
}
