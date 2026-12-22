using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Imaging;

namespace Picvium.App;

internal sealed class HistogramWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private bool _closed;
    internal RgbHistogram? Histogram { get; private set; }
    internal HistogramWindow(string source, int page, EditorPreview? preview = null)
    {
        Name="HistogramWindow"; Title=L.T("viewer.histogram"); Width=560; Height=360; MinWidth=380; MinHeight=280;
        WindowStartupLocation=WindowStartupLocation.CenterOwner; ShowInTaskbar=false;
        Bind(BackgroundProperty,this.GetResourceObservable("Background")); Bind(ForegroundProperty,this.GetResourceObservable("TextPrimary"));
        var plot=new EditorHistogramPlot { Name="ViewerHistogram",MinHeight=160,HorizontalAlignment=HorizontalAlignment.Stretch };
        var text=new TextBlock { Text=L.T("viewer.histogramNote"),TextWrapping=TextWrapping.Wrap };
        var grid=new Grid { Margin=new Thickness(20),RowDefinitions=new("*,Auto"),RowSpacing=16 }; grid.Children.Add(plot); Grid.SetRow(text,1); grid.Children.Add(text); Content=grid;
        Opened+=async (_,_) =>
        {
            var token=_lifetime.Token;
            try
            {
                var result=await Task.Run(() => preview is null ? ImageAnalysis.Histogram(source,page,token) : RgbHistogram.Compute(preview.Bgra,token),token);
                if (!_closed) { Histogram=result; plot.Histogram=result; plot.InvalidateVisual(); text.Text=L.F("viewer.histogramSamples",result.SampleCount)+Environment.NewLine+L.T("viewer.histogramNote"); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!_closed) text.Text=ex.Message; }
        };
        KeyDown+=(_,e) => { if (e.Key==Key.Escape) { e.Handled=true; Close(); } };
        Closed+=(_,_) => { _closed=true; _lifetime.Cancel(); _lifetime.Dispose(); };
    }
}
