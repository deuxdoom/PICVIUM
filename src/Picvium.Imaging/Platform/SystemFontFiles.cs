using Picvium.Core.Editing;

namespace Picvium.Imaging.Platform;

/// <summary>Font files of the sans-serif families each operating system ships, for text drawn into an image.</summary>
internal static class SystemFontFiles
{
    /// <summary>Installed files for the language of <paramref name="font"/>, most common first.</summary>
    internal static IEnumerable<(string Name, string Path)> For(AnnotationFont font)
        => Known(font).Where(file => File.Exists(file.Path));

    private static IEnumerable<(string Name, string Path)> Known(AnnotationFont font)
    {
        if (OperatingSystem.IsWindows())
        {
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            (string Name, string File)[] files = font switch
            {
                AnnotationFont.Korean => [("Malgun Gothic", "malgun.ttf")],
                AnnotationFont.Japanese => [("Yu Gothic", "YuGothR.ttc"), ("Meiryo", "meiryo.ttc"), ("MS Gothic", "msgothic.ttc")],
                AnnotationFont.SimplifiedChinese => [("Microsoft YaHei", "msyh.ttc")],
                AnnotationFont.TraditionalChinese => [("Microsoft JhengHei", "msjh.ttc")],
                _ => [("Segoe UI", "segoeui.ttf")],
            };
            return files.Select(f => (f.Name, Path.Combine(folder, f.File)));
        }
        if (OperatingSystem.IsMacOS())
        {
            const string Fonts = "/System/Library/Fonts/";
            return font switch
            {
                AnnotationFont.Korean => [("Apple SD Gothic Neo", Fonts + "AppleSDGothicNeo.ttc")],
                AnnotationFont.Japanese => [("Hiragino Sans", Fonts + "ヒラギノ角ゴシック W3.ttc")],
                AnnotationFont.SimplifiedChinese => [("PingFang", Fonts + "PingFang.ttc"), ("Hiragino Sans GB", Fonts + "Hiragino Sans GB.ttc")],
                AnnotationFont.TraditionalChinese => [("PingFang", Fonts + "PingFang.ttc"), ("Heiti TC", Fonts + "STHeiti Light.ttc")],
                _ => [("Helvetica Neue", Fonts + "HelveticaNeue.ttc"), ("Helvetica", Fonts + "Helvetica.ttc")],
            };
        }
        const string Shared = "/usr/share/fonts/";
        return font == AnnotationFont.Latin
            ? [("Noto Sans", Shared + "truetype/noto/NotoSans-Regular.ttf"), ("Noto Sans", Shared + "noto/NotoSans-Regular.ttf"),
                ("DejaVu Sans", Shared + "truetype/dejavu/DejaVuSans.ttf"), ("DejaVu Sans", Shared + "TTF/DejaVuSans.ttf")]
            : [("Noto Sans CJK", Shared + "opentype/noto/NotoSansCJK-Regular.ttc"), ("Noto Sans CJK", Shared + "noto-cjk/NotoSansCJK-Regular.ttc"),
                ("Noto Sans CJK", Shared + "google-noto-sans-cjk-fonts/NotoSansCJK-Regular.ttc")];
    }
}
