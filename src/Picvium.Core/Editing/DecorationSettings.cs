using Picvium.Core.Imaging;

namespace Picvium.Core.Editing;

public enum AnnotationKind { Text, Arrow, Rectangle, Ellipse, Line }
public enum AnnotationFont { Latin, Korean, Japanese, SimplifiedChinese, TraditionalChinese }
public static class DecorationValidation
{
    public static void Color(string value)
    { if (value is null || value.Length is not (7 or 9) || value[0]!='#' || value.AsSpan(1).ContainsAnyExcept("0123456789abcdefABCDEF")) throw new ArgumentException("Use #RRGGBB or #RRGGBBAA."); }
    public static void Text(string value,int maximum)
    { if (value is null || value.Length>maximum || value.Any(char.IsControl)) throw new ArgumentException("Invalid annotation text."); }
}
public sealed record AnnotationSettings
{
    public AnnotationKind Kind { get; init; }
    public int X { get; init; } public int Y { get; init; }
    public int EndX { get; init; }=100; public int EndY { get; init; }=100;
    public string Text { get; init; }="PICVIUM";
    public AnnotationFont Font { get; init; }=AnnotationFont.Korean;
    public double FontSize { get; init; }=48;
    public double StrokeWidth { get; init; }=3;
    public string Color { get; init; }="#FF4040";
    public bool Filled { get; init; }
    public double Opacity { get; init; }=100;
    public void Validate()
    {
        if (!Enum.IsDefined(Kind) || !Enum.IsDefined(Font) || new[]{X,Y,EndX,EndY}.Any(v=>v is < 0 or > 65535)
            || !double.IsFinite(FontSize+StrokeWidth+Opacity) || FontSize is < 1 or > 2048 || StrokeWidth is < .1 or > 512 || Opacity is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(AnnotationSettings));
        DecorationValidation.Color(Color); DecorationValidation.Text(Text,500);
        if (FontSize*Text.Length>65536) throw new ArgumentException("The annotation text exceeds its layout limit.");
    }
}
public sealed record WatermarkSettings
{
    public string Text { get; init; }="PICVIUM";
    public AnnotationFont Font { get; init; }=AnnotationFont.Korean;
    public string Color { get; init; }="#FFFFFF";
    public double SizePercent { get; init; }=5;
    public double MarginPercent { get; init; }=3;
    public double Opacity { get; init; }=50;
    public int Position { get; init; }=8;
    public void Validate()
    {
        DecorationValidation.Text(Text,200); DecorationValidation.Color(Color);
        if (!Enum.IsDefined(Font) || Position is < 0 or > 8 || !double.IsFinite(SizePercent+MarginPercent+Opacity)
            || SizePercent is < .1 or > 20 || MarginPercent is < 0 or > 25 || Opacity is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(WatermarkSettings));
    }
}
public sealed record CanvasSettings(ImagePixelSize Target,int Anchor=4,string Color="#00000000")
{
    public void Validate()
    {
        DecorationValidation.Color(Color);
        if (Target.IsEmpty || Target.Width>65535 || Target.Height>65535 || Target.PixelCount>400_000_000 || Anchor is < 0 or > 8) throw new ArgumentOutOfRangeException(nameof(CanvasSettings));
    }
}
public sealed record BorderSettings(int Thickness=10,string Color="#FFFFFF")
{
    public void Validate() { DecorationValidation.Color(Color); if (Thickness is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(Thickness)); }
}
