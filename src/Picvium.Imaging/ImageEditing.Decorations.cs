using ImageMagick;
using ImageMagick.Drawing;
using Picvium.Core.Editing;

namespace Picvium.Imaging;

public static partial class ImageEditing
{
    private static string DecorationFont(AnnotationFont font,CancellationToken token)
    {
        var name=font switch { AnnotationFont.Latin=>"PretendardStd-Regular.otf",AnnotationFont.Korean=>"Pretendard-Regular.otf",AnnotationFont.Japanese=>"PretendardJP-Regular.otf",AnnotationFont.SimplifiedChinese=>"NotoSansSC-Regular.otf",AnnotationFont.TraditionalChinese=>"NotoSansTC-Regular.otf",_=>throw new ArgumentOutOfRangeException(nameof(font)) };
        var path=Path.Combine(AppContext.BaseDirectory,"fonts",name);
        return AnnotationFonts.Resolve(path,token);
    }
    internal static void Annotate(MagickImage image,AnnotationSettings settings,CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested();
        var color=new MagickColor(settings.Color); var draws=new Drawables().StrokeColor(color).FillColor(settings.Filled ? color : MagickColors.Transparent)
            .StrokeWidth(settings.StrokeWidth).FillOpacity(new Percentage(settings.Opacity)).StrokeOpacity(new Percentage(settings.Opacity));
        var x=settings.X; var y=settings.Y; var endX=settings.EndX; var endY=settings.EndY;
        switch(settings.Kind)
        {
            case AnnotationKind.Text:
                draws.StrokeColor(MagickColors.Transparent).FillColor(color).Font(DecorationFont(settings.Font,token)).FontPointSize(settings.FontSize).Text(x,y+settings.FontSize,settings.Text); break;
            case AnnotationKind.Rectangle: draws.Rectangle(Math.Min(x,endX),Math.Min(y,endY),Math.Max(x,endX),Math.Max(y,endY)); break;
            case AnnotationKind.Ellipse: draws.Ellipse((x+endX)/2d,(y+endY)/2d,Math.Abs(endX-x)/2d,Math.Abs(endY-y)/2d,0,360); break;
            case AnnotationKind.Line: draws.Line(x,y,endX,endY); break;
            case AnnotationKind.Arrow:
                draws.Line(x,y,endX,endY); var angle=Math.Atan2(endY-y,endX-x); var head=Math.Max(8,settings.StrokeWidth*4);
                draws.FillColor(color).Polygon(new PointD(endX,endY),new PointD(endX-head*Math.Cos(angle-.5),endY-head*Math.Sin(angle-.5)),new PointD(endX-head*Math.Cos(angle+.5),endY-head*Math.Sin(angle+.5))); break;
        }
        draws.Draw(image); token.ThrowIfCancellationRequested();
    }
    internal static void Watermark(MagickImage image,WatermarkSettings settings,CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if(settings.Text.Length==0) return;
        var edge=Math.Min(image.Width,image.Height); var margin=edge*settings.MarginPercent/100; var size=Math.Clamp(edge*settings.SizePercent/100,1,2048);
        var font=DecorationFont(settings.Font,token); image.Settings.Font=font; image.Settings.FontPointsize=size;
        var draws=new Drawables().Font(font).FontPointSize(size).FillColor(new MagickColor(settings.Color)).StrokeColor(MagickColors.Transparent).FillOpacity(new Percentage(settings.Opacity));
        var metrics=image.FontTypeMetrics(settings.Text) ?? throw new InvalidDataException("The font metrics are unavailable."); var width=Math.Max(1,image.Width-2*margin);
        if(metrics.TextWidth>width) { size*=width/metrics.TextWidth; draws.FontPointSize(size); image.Settings.FontPointsize=size; metrics=image.FontTypeMetrics(settings.Text) ?? throw new InvalidDataException("The font metrics are unavailable."); }
        var column=settings.Position%3; var row=settings.Position/3;
        var x=column==0 ? margin : column==1 ? (image.Width-metrics.TextWidth)/2 : image.Width-margin-metrics.TextWidth;
        var y=row==0 ? margin+metrics.Ascent : row==1 ? (image.Height+metrics.Ascent+metrics.Descent)/2 : image.Height-margin+metrics.Descent;
        draws.Text(x,y,settings.Text).Draw(image); token.ThrowIfCancellationRequested();
    }
    internal static Gravity DecorationGravity(int anchor)=>anchor switch
    { 0=>Gravity.Northwest,1=>Gravity.North,2=>Gravity.Northeast,3=>Gravity.West,4=>Gravity.Center,5=>Gravity.East,6=>Gravity.Southwest,7=>Gravity.South,8=>Gravity.Southeast,_=>throw new ArgumentOutOfRangeException(nameof(anchor)) };
}
