namespace Picvium.App.Platform;

/// <summary>The sans-serif UI families each operating system ships for a language, most common first.</summary>
internal static class SystemFontFamilies
{
    /// <summary>Families for <paramref name="code"/>, then those that cover Latin, Cyrillic and Hangul file names.</summary>
    internal static IReadOnlyList<string> For(string code)
    {
        // For semi-bold text Windows answers "Microsoft YaHei UI" with the bold face of "Microsoft YaHei" (JhengHei alike).
        // Avalonia skips a face of another name, so without the second name Latin letters would come from Segoe UI.
        var (korean, japanese, simplified, traditional, latin) = OperatingSystem.IsWindows()
            ? (new[] { "Malgun Gothic" }, new[] { "Yu Gothic UI", "Meiryo" }, new[] { "Microsoft YaHei UI", "Microsoft YaHei" },
                new[] { "Microsoft JhengHei UI", "Microsoft JhengHei" }, new[] { "Segoe UI" })
            : OperatingSystem.IsMacOS()
            ? (["Apple SD Gothic Neo"], ["Hiragino Sans"], ["PingFang SC"], ["PingFang TC"], ["Helvetica Neue"])
            : (["Noto Sans CJK KR", "Noto Sans KR"], ["Noto Sans CJK JP", "Noto Sans JP"], ["Noto Sans CJK SC", "Noto Sans SC"],
                ["Noto Sans CJK TC", "Noto Sans TC"], ["Noto Sans", "DejaVu Sans"]);
        string[] own = code switch { "ko" => korean, "ja" => japanese, "zh-Hans" => simplified, "zh-Hant" => traditional, _ => latin };
        return [.. own.Concat(latin).Concat(korean).Distinct()];
    }
}
