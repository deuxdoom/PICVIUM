using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.App.Platform;

namespace Picvium.App.Tests;

// One bundled family (SUIT) for Korean and English; every other language uses the operating system's sans-serif.
public sealed class UiFontTests
{
    private static FontFamily Family => (FontFamily)Application.Current!.Resources[UiFonts.ResourceKey]!;
    private static GlyphTypeface Face(FontWeight weight)
        => FontManager.Current.TryGetGlyphTypeface(new Typeface(Family, weight: weight), out var face) ? face : throw new InvalidOperationException("No typeface");
    private static string Name(GlyphTypeface face) => face.TypographicFamilyName is { Length: > 0 } name ? name : face.FamilyName;

    [Fact]
    public Task EachLanguageUsesOneFamilyThatDrawsItsWholeAlphabet()
        => ViewerUi.Run(async () =>
        {
            try
            {
                foreach (var language in Picvium.Core.Localization.Languages.Supported)
                {
                    await LanguageService.ApplyAsync(language.Code);
                    var (regular, semiBold) = (Face(FontWeight.Normal), Face(FontWeight.SemiBold));
                    var bundled = language.Code is "ko" or "en";
                    Assert.Equal(bundled, Name(regular) == "SUIT");
                    Assert.StartsWith(Name(semiBold), Name(regular)); // "Microsoft YaHei UI" has its bold face in "Microsoft YaHei"
                    Assert.Equal(FontWeight.Normal, regular.Weight);
                    Assert.True(semiBold.Weight >= FontWeight.SemiBold, $"{language.Code}: {semiBold.Weight}");
                    if (!OperatingSystem.IsWindows()) continue;
                    if (!bundled) Assert.Equal(SystemFontFamilies.For(language.Code)[0], Name(regular));
                    var missing = string.Concat(Strings.Localizer.Current.Strings.Values).EnumerateRunes().Distinct()
                        .Where(r => !Rune.IsWhiteSpace(r) && !regular.CharacterToGlyphMap.ContainsGlyph(r.Value)).ToArray();
                    // Every letter comes from the one family; only signs such as "–" or "↔" may come from the next one.
                    Assert.True(!missing.Any(Rune.IsLetterOrDigit), $"{language.Code}: {string.Join(' ', missing.Select(r => $"U+{r.Value:X4}"))}");
                    Assert.All(missing, r => Assert.True(FontManager.Current.TryMatchCharacter(r.Value, FontStyle.Normal, FontWeight.Normal,
                        FontStretch.Normal, Family, null, out _), $"{language.Code}: U+{r.Value:X4}"));
                }
            }
            finally { await LanguageService.ApplyAsync("ko"); }
            return 0;
        });

    [Fact]
    public async Task WithoutTheBundledFilesTheOsFontIsUsed()
    {
        if (ViewerUi.NativeDesktop) return; // that session keeps the fonts it has loaded
        var folder = UiFonts.FontDirectory;
        var empty = Directory.CreateTempSubdirectory("picvium-no-fonts-").FullName;
        UiFonts.FontDirectory = empty;
        try
        {
            await ViewerUi.Run(async () =>
            {
                var window = ViewerUi.Show();
                await ViewerUi.Settle();
                Assert.False(UiFonts.IsReady);
                Assert.DoesNotContain("SUIT", window.FontFamily.ToString());
                Assert.True(ViewerUi.Control<MenuItem>(window, "FileMenu").Bounds.Width > 0);
                if (OperatingSystem.IsWindows()) Assert.Equal("Malgun Gothic", Name(Face(FontWeight.Normal)));
                window.Close();
                return 0;
            });
        }
        finally { UiFonts.FontDirectory = folder; Directory.Delete(empty); }
    }
}
