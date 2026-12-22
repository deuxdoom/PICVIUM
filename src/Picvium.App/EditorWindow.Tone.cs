using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Editing;

namespace Picvium.App;

internal partial class EditorWindow
{
    private void BuildEditorLevelsTool()
    {
        var settings = _effectDraft?.InputLevels ?? new();
        var plot = new EditorHistogramPlot { Name = "EditorHistogram", Height = 96 };
        Loc.SetName(plot, "editor.histogram");
        var panel = new Border { Child = plot, Padding = new Thickness(6), CornerRadius = new CornerRadius(6) };
        panel.Bind(Border.BackgroundProperty, this.GetResourceObservable("EditorInput"));
        AddEditorField("editor.histogram", panel);
        if (_basis is { } basis) _ = LoadEditorHistogramAsync(plot, basis.Bgra);
        void Change(LevelsSettings value) { settings = value; _effectDraft = value.IsNeutral ? null : ImageEdit.Levels(value); }
        AddAdjustment("Black", "editor.blackPoint", 0, 254, 0, .1, () => settings.Black,
            v => Change(settings with { Black = Math.Min(v, settings.White - .1) }));
        AddAdjustment("White", "editor.whitePoint", 1, 255, 255, .1, () => settings.White,
            v => Change(settings with { White = Math.Max(v, settings.Black + .1) }));
        AddAdjustment("MidGamma", "editor.midGamma", .1, 4, 1, .1, () => settings.Gamma,
            v => Change(settings with { Gamma = v }));
    }

    private void BuildEditorVibranceTool()
    {
        var settings = _effectDraft?.AdaptiveSaturation ?? new();
        AddAdjustment("Vibrance", "editor.vibrance", -100, 100, 0, 1, () => settings.Amount, v =>
        {
            settings = settings with { Amount = v };
            _effectDraft = v == 0 ? null : ImageEdit.Vibrance(settings);
        });
    }

    private async Task LoadEditorHistogramAsync(EditorHistogramPlot plot, byte[] bgra)
    {
        var token = _lifetime.Token;
        try
        {
            var histogram = await Task.Run(() => RgbHistogram.Compute(bgra, token), token);
            if (!_closed) { plot.Histogram = histogram; plot.InvalidateVisual(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}

internal sealed class EditorHistogramPlot : Control
{
    internal RgbHistogram? Histogram { get; set; }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Histogram is not { } data) return;
        var maximum = Math.Max(1, data.Red.Concat(data.Green).Concat(data.Blue).Max());
        (int[] Bins, Color Color)[] channels = [(data.Red, Color.Parse("#FF7D7D")), (data.Green, Color.Parse("#8CD98A")), (data.Blue, Color.Parse("#7BB7FF"))];
        foreach (var (bins, color) in channels)
        {
            var pen = new Pen(new SolidColorBrush(color, .8), Math.Max(1, Bounds.Width / 256));
            for (var i = 0; i < 256; i++)
            {
                var x = (i + .5) * Bounds.Width / 256;
                context.DrawLine(pen, new Point(x, Bounds.Height), new Point(x, Bounds.Height * (1 - bins[i] / (double)maximum)));
            }
        }
    }
}
