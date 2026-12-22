using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Editing;

namespace Picvium.App;

internal partial class EditorWindow
{
    private void BuildEditorCurveTool()
    {
        var plot = new EditorCurvePlot { Name = "EditorCurve", Height = 200 };
        plot.Initialize(_effectDraft?.Curve ?? new()); Loc.SetName(plot, "editor.toneCurve");
        plot.Bind(EditorCurvePlot.CurveBrushProperty, this.GetResourceObservable("Accent"));
        plot.Bind(EditorCurvePlot.GridBrushProperty, this.GetResourceObservable("Border"));
        plot.Bind(EditorCurvePlot.PointBrushProperty, this.GetResourceObservable("TextPrimary"));
        var border = new Border { Child = plot, CornerRadius = new CornerRadius(6) };
        border.Bind(Border.BackgroundProperty, this.GetResourceObservable("EditorInput"));
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap }; Loc.SetKey(note, "editor.curveHint");
        EditorToolPanel.Children.Add(note); EditorToolPanel.Children.Add(border);
        var x = new NumericUpDown { Name = "EditorCurveX", Minimum = 0, Maximum = 1, Increment = .01m, FormatString = "0.###" };
        var y = new NumericUpDown { Name = "EditorCurveY", Minimum = 0, Maximum = 1, Increment = .01m, FormatString = "0.###" };
        AddEditorField("editor.curveX", x); AddEditorField("editor.curveY", y);
        var add = EditorButton("EditorCurveAdd", "editor.curveAdd", plot.AddPoint);
        var remove = EditorButton("EditorCurveRemove", "editor.curveRemove", plot.RemoveSelected);
        EditorToolPanel.Children.Add(add); EditorToolPanel.Children.Add(remove);
        var syncing = false;
        void Synchronize()
        {
            syncing = true;
            try
            {
                x.Value = (decimal)plot.Selected.X; y.Value = (decimal)plot.Selected.Y;
                x.IsEnabled = plot.CanRemove; remove.IsEnabled = plot.CanRemove; add.IsEnabled = plot.Curve.Points.Length < 32;
            }
            finally { syncing = false; }
        }
        void ChangePoint()
        { if (!syncing && x.Value is { } input && y.Value is { } output) plot.MoveSelected((double)input, (double)output); }
        plot.SelectionChanged += (_, _) => Synchronize();
        plot.CurveChanged += (_, _) =>
        {
            _effectDraft = plot.Curve.IsNeutral ? null : ImageEdit.ToneCurve(plot.Curve);
            UpdateEditorState(); _ = PreviewEditorDraftAsync();
        };
        x.ValueChanged += (_, _) => ChangePoint(); y.ValueChanged += (_, _) => ChangePoint(); Synchronize();
    }

    private void BuildEditorBlurTool()
    {
        var settings = _effectDraft?.Gaussian ?? new();
        AddAdjustment("BlurRadius", "editor.radius", 0, 100, 0, .1, () => settings.Radius, v =>
        {
            settings = settings with { Radius = v }; _effectDraft = v == 0 ? null : ImageEdit.Blur(settings);
        });
    }
}
