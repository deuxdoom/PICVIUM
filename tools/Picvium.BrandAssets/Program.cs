using System.Text.Json;
using System.Text.RegularExpressions;
using SkiaSharp;
using Svg.Skia;

// Dev-only tool (not shipped): builds the PICVIUM CI icon assets.
//   template SVG (geometry) + theme tokens (colors) -> themed SVGs -> PNG / ICO / ICNS exports + review previews.
// Usage: pwsh -NoProfile -File scripts/Export-BrandAssets.ps1   (passes the repository root)

if (args.Length != 1 || !Directory.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: Picvium.BrandAssets <repository root>");
    return 2;
}

var root = Path.GetFullPath(args[0]);
var branding = Path.Combine(root, "design", "branding");
var references = Path.Combine(root, "design", "references");
var svgDirectory = Path.Combine(branding, "svg");
var previewDirectory = Path.Combine(branding, "previews");
var pngDirectory = Path.Combine(branding, "exports", "png");
var platformDirectory = Path.Combine(branding, "exports", "platform");
foreach (var directory in new[] { svgDirectory, previewDirectory, pngDirectory, platformDirectory })
{
    Directory.CreateDirectory(directory);
}

var themes = LoadThemes(Path.Combine(branding, "picvium-logo-theme-tokens.json"));
var masterTemplate = File.ReadAllText(Path.Combine(branding, "src", "picvium-icon.template.svg"));
var smallTemplate = File.ReadAllText(Path.Combine(branding, "src", "picvium-icon-optical-small.template.svg"));

// 1) Themed SVGs (identical geometry, theme colors only).
var masterSvgs = new Dictionary<string, string>();
foreach (var theme in themes.Keys)
{
    masterSvgs[theme] = Generate(masterTemplate, themes[theme], theme, "master");
    WriteText(Path.Combine(svgDirectory, $"picvium-icon-{theme}.svg"), masterSvgs[theme]);
}
WriteText(Path.Combine(svgDirectory, "picvium-icon-master.svg"), masterSvgs["dark"]);

var smallThemes = new Dictionary<string, string> { ["dark"] = "", ["light"] = "-light", ["monochrome"] = "-monochrome", ["monochrome-inverse"] = "-monochrome-inverse" };
var smallSvgs = new Dictionary<string, string>();
foreach (var (theme, suffix) in smallThemes)
{
    smallSvgs[theme] = Generate(smallTemplate, themes[theme], theme, "optical-small");
    WriteText(Path.Combine(svgDirectory, $"picvium-icon-optical-small{suffix}.svg"), smallSvgs[theme]);
}

// 2) PNG exports: >= 48 px from the master geometry, <= 32 px from the optical-small geometry.
int[] masterSizes = [1024, 512, 256, 128, 64, 48];
int[] smallSizes = [32, 24, 16];
foreach (var theme in smallThemes.Keys)
{
    var directory = Path.Combine(pngDirectory, theme);
    Directory.CreateDirectory(directory);
    foreach (var size in masterSizes)
    {
        WriteBytes(Path.Combine(directory, $"picvium-icon-{size}.png"), EncodePng(Render(masterSvgs[theme], size)));
    }
    foreach (var size in smallSizes)
    {
        WriteBytes(Path.Combine(directory, $"picvium-icon-{size}.png"), EncodePng(Render(smallSvgs[theme], size)));
    }
}

// 3) Platform containers (dark = default app icon).
byte[] IconPng(int size) => EncodePng(Render(size <= 32 ? smallSvgs["dark"] : masterSvgs["dark"], size));
WriteBytes(Path.Combine(platformDirectory, "picvium.ico"),
    BuildIco([16, 20, 24, 32, 40, 48, 64, 128, 256], IconPng));
WriteBytes(Path.Combine(platformDirectory, "picvium.icns"), BuildIcns(
[
    ("icp4", 16), ("icp5", 32), ("icp6", 64), ("ic07", 128), ("ic08", 256), ("ic09", 512), ("ic10", 1024),
    ("ic11", 32), ("ic12", 64), ("ic13", 256), ("ic14", 512),
], IconPng));

// 4) Review previews.
var referencePath = Path.Combine(references, "picvium_ci_reference_master-2048.png");
if (File.Exists(referencePath))
{
    // User-provided 2048 crop of the large dark icon. Its tile spans x 2.5..2044.5 and y 31.5..2023.5 (slightly
    // shorter than wide); scale by the tile width and center vertically, i.e. the same frame used for measuring.
    using var reference = NormalizeReference(referencePath, new SKRect(2.5f, 6.5f, 2044.5f, 2048.5f), 1024);
    WriteBytes(Path.Combine(previewDirectory, "compare-reference-vs-svg.png"),
        EncodePng(CompareSheet(reference, Render(masterSvgs["dark"], 1024))));
}
else
{
    Console.WriteLine($"[warn] reference image not found: {referencePath} (comparison sheet skipped)");
}

WriteBytes(Path.Combine(previewDirectory, "logo-theme-contact-sheet.png"), EncodePng(ThemeSheet(masterSvgs)));
WriteBytes(Path.Combine(previewDirectory, "logo-small-size-grid.png"), EncodePng(SmallSizeGrid(masterSvgs, smallSvgs)));

// 5) Wordmark: template + tokens -> themed SVGs, PNG exports and review previews.
var wordmarkDirectory = Path.Combine(root, "design", "wordmark");
if (Directory.Exists(wordmarkDirectory))
{
    BuildWordmark(wordmarkDirectory, Path.Combine(references, "picvium_ci_reference.png"));
}

Console.WriteLine("done");
return 0;

// ---------------------------------------------------------------------------------------------------------------

static Dictionary<string, Dictionary<string, string>> LoadThemes(string path)
{
    using var document = JsonDocument.Parse(File.ReadAllText(path));
    var raw = document.RootElement.GetProperty("themes");
    var resolved = new Dictionary<string, Dictionary<string, string>>();

    Dictionary<string, string> Resolve(string name, HashSet<string> visiting)
    {
        if (resolved.TryGetValue(name, out var done))
        {
            return done;
        }
        if (!visiting.Add(name))
        {
            throw new InvalidOperationException($"Theme inheritance cycle at '{name}'.");
        }

        var theme = raw.GetProperty(name);
        var tokens = theme.TryGetProperty("extends", out var parent)
            ? new Dictionary<string, string>(Resolve(parent.GetString()!, visiting))
            : new Dictionary<string, string>();
        foreach (var token in theme.GetProperty("tokens").EnumerateObject())
        {
            tokens[token.Name] = token.Value.GetString()!;
        }

        resolved[name] = tokens;
        return tokens;
    }

    foreach (var theme in raw.EnumerateObject())
    {
        Resolve(theme.Name, []);
    }
    return resolved;
}

static string Generate(string template, Dictionary<string, string> tokens, string theme, string variant)
{
    var missing = new SortedSet<string>();
    var svg = Regex.Replace(template, @"\{\{([A-Za-z0-9_.\-]+)\}\}", match =>
    {
        var key = match.Groups[1].Value;
        if (key == "meta.theme")
        {
            return theme;
        }
        if (key == "meta.variant")
        {
            return variant;
        }
        if (tokens.TryGetValue(key, out var value))
        {
            return value;
        }
        missing.Add(key);
        return match.Value;
    });

    if (missing.Count > 0)
    {
        throw new InvalidOperationException($"Theme '{theme}' ({variant}) is missing tokens: {string.Join(", ", missing)}");
    }
    if (svg.Contains("{{") || svg.Contains("<image", StringComparison.OrdinalIgnoreCase) || svg.Contains("base64", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Theme '{theme}' ({variant}): unresolved placeholder or embedded raster.");
    }

    // Well-formed XML and no external references (scripts, stylesheets, links).
    var xml = System.Xml.Linq.XDocument.Parse(svg);
    if (xml.Descendants().Any(e => e.Name.LocalName is "script" or "style" or "image" or "a" or "foreignObject"))
    {
        throw new InvalidOperationException($"Theme '{theme}' ({variant}): disallowed element.");
    }
    return svg;
}

static SKPicture LoadPicture(string svg)
{
    var svgDocument = new SKSvg();
    return svgDocument.FromSvg(svg) ?? throw new InvalidOperationException("SVG could not be parsed.");
}

static SKImage Render(string svg, int size) => RenderCore(svg, size, size, null);

static SKImage RenderWidth(string svg, int width)
{
    using var picture = LoadPicture(svg);
    var height = (int)Math.Round(width * picture.CullRect.Height / picture.CullRect.Width);
    return RenderCore(svg, width, height, null);
}

static SKImage RenderCore(string svg, int width, int height, SKColor? background)
{
    using var picture = LoadPicture(svg);
    using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
        ?? throw new InvalidOperationException("Could not create surface.");
    var canvas = surface.Canvas;
    canvas.Clear(background ?? SKColors.Transparent);
    canvas.Scale(width / picture.CullRect.Width, height / picture.CullRect.Height);
    canvas.DrawPicture(picture);
    canvas.Flush();
    return surface.Snapshot();
}

static byte[] EncodePng(SKImage image)
{
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    var bytes = data.ToArray();
    image.Dispose();
    return bytes;
}

static SKImage NormalizeReference(string path, SKRect source, int size)
{
    using var image = SKImage.FromEncodedData(path) ?? throw new InvalidOperationException($"Cannot decode {path}");
    using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul))!;
    surface.Canvas.Clear(SKColors.White);
    surface.Canvas.DrawImage(image, source, new SKRect(0, 0, size, size), new SKSamplingOptions(SKCubicResampler.Mitchell));
    return surface.Snapshot();
}

static SKImage CompareSheet(SKImage reference, SKImage svg)
{
    const int panel = 512, label = 36, gap = 16;
    var width = (panel * 4) + (gap * 5);
    var height = panel + label + (gap * 2);
    using var surface = SKSurface.Create(new SKImageInfo(width, height))!;
    var canvas = surface.Canvas;
    canvas.Clear(new SKColor(0xF2, 0xF4, 0xF7));
    var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);

    SKRect Slot(int index) => SKRect.Create(gap + (index * (panel + gap)), gap + label, panel, panel);
    canvas.DrawImage(reference, Slot(0), sampling);
    canvas.DrawImage(svg, Slot(1), sampling);

    canvas.DrawImage(reference, Slot(2), sampling);
    using (var half = new SKPaint { Color = SKColors.White.WithAlpha(128) })
    {
        canvas.SaveLayer(Slot(2), half);
        canvas.DrawImage(svg, Slot(2), sampling);
        canvas.Restore();
    }

    canvas.DrawImage(reference, Slot(3), sampling);
    using (var difference = new SKPaint { BlendMode = SKBlendMode.Difference })
    {
        canvas.DrawImage(svg, Slot(3), sampling, difference);
    }

    string[] titles = ["CI reference (large dark icon, normalized)", "SVG master (dark)", "Overlay 50%", "Difference (black = match)"];
    for (var i = 0; i < titles.Length; i++)
    {
        DrawLabel(canvas, titles[i], gap + (i * (panel + gap)), gap + 24, SKColors.Black);
    }
    return surface.Snapshot();
}

static SKImage ThemeSheet(Dictionary<string, string> svgs)
{
    const int icon = 192, cell = 224, labelWidth = 230, header = 40;
    SKColor[] backgrounds = [SKColors.White, new SKColor(0xE9, 0xEE, 0xF5), new SKColor(0x6B, 0x72, 0x80), new SKColor(0x0B, 0x0F, 0x14), SKColors.Black];
    string[] backgroundNames = ["#FFFFFF", "#E9EEF5", "#6B7280", "#0B0F14", "#000000"];
    var width = labelWidth + (cell * backgrounds.Length);
    var height = header + (cell * svgs.Count);
    using var surface = SKSurface.Create(new SKImageInfo(width, height))!;
    var canvas = surface.Canvas;
    canvas.Clear(new SKColor(0xF2, 0xF4, 0xF7));
    for (var c = 0; c < backgrounds.Length; c++)
    {
        DrawLabel(canvas, backgroundNames[c], labelWidth + (c * cell) + 60, 28, SKColors.Black);
    }

    var row = 0;
    foreach (var (theme, svg) in svgs)
    {
        DrawLabel(canvas, theme, 12, header + (row * cell) + (cell / 2), SKColors.Black);
        using var image = Render(svg, icon);
        for (var c = 0; c < backgrounds.Length; c++)
        {
            var cellRect = SKRect.Create(labelWidth + (c * cell), header + (row * cell), cell, cell);
            using var fill = new SKPaint { Color = backgrounds[c] };
            canvas.DrawRect(cellRect, fill);
            canvas.DrawImage(image, cellRect.Left + ((cell - icon) / 2f), cellRect.Top + ((cell - icon) / 2f), SKSamplingOptions.Default);
        }
        row++;
    }
    return surface.Snapshot();
}

static SKImage SmallSizeGrid(Dictionary<string, string> masters, Dictionary<string, string> smalls)
{
    int[] sizes = [16, 24, 32, 48, 64, 128];
    (string Theme, SKColor Background, string Label)[] rows =
    [
        ("dark", SKColors.White, "dark on light"), ("dark", new SKColor(0x20, 0x20, 0x20), "dark on dark"),
        ("light", SKColors.White, "light on light"), ("light", new SKColor(0x20, 0x20, 0x20), "light on dark"),
        ("monochrome", SKColors.White, "monochrome on light"), ("monochrome-inverse", new SKColor(0x20, 0x20, 0x20), "monochrome-inverse on dark"),
    ];
    const int rowHeight = 150, labelWidth = 320, zoom = 4;
    var width = labelWidth + sizes.Sum(s => s + 24) + ((16 + 24 + 32) * zoom) + 80;
    var height = 40 + (rowHeight * rows.Length);
    using var surface = SKSurface.Create(new SKImageInfo(width, height))!;
    var canvas = surface.Canvas;
    canvas.Clear(new SKColor(0xF2, 0xF4, 0xF7));
    DrawLabel(canvas, "1x: 16 24 32 (optical-small) 48 64 128 (master)  |  4x nearest zoom: 16 24 32", 12, 28, SKColors.Black);
    var nearest = new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None);

    var row = 0;
    foreach (var (theme, background, label) in rows)
    {
        {
            var top = 40 + (row * rowHeight);
            using (var fill = new SKPaint { Color = background })
            {
                canvas.DrawRect(SKRect.Create(0, top, width, rowHeight), fill);
            }
            DrawLabel(canvas, label, 12, top + 80,
                background == SKColors.White ? SKColors.Black : SKColors.White);

            var x = (float)labelWidth;
            foreach (var size in sizes)
            {
                using var image = Render(size <= 32 ? smalls[theme] : masters[theme], size);
                canvas.DrawImage(image, x, top + ((rowHeight - size) / 2f), SKSamplingOptions.Default);
                x += size + 24;
            }
            x += 40;
            foreach (var size in new[] { 16, 24, 32 })
            {
                using var image = Render(smalls[theme], size);
                var destination = SKRect.Create(x, top + ((rowHeight - (size * zoom)) / 2f), size * zoom, size * zoom);
                canvas.DrawImage(image, destination, nearest);
                x += (size * zoom) + 12;
            }
            row++;
        }
    }
    return surface.Snapshot();
}

static void BuildWordmark(string directory, string boardPath)
{
    var themes = LoadThemes(Path.Combine(directory, "picvium-wordmark-theme-tokens.json"));
    var template = File.ReadAllText(Path.Combine(directory, "src", "picvium-wordmark.template.svg"));
    var svgDirectory = Path.Combine(directory, "svg");
    var pngDirectory = Path.Combine(directory, "exports", "png");
    var previewDirectory = Path.Combine(directory, "previews");
    foreach (var path in new[] { svgDirectory, pngDirectory, previewDirectory })
    {
        Directory.CreateDirectory(path);
    }

    var svgs = new Dictionary<string, string>();
    foreach (var theme in themes.Keys)
    {
        svgs[theme] = Generate(template, themes[theme], theme, "wordmark");
        WriteText(Path.Combine(svgDirectory, $"picvium-wordmark-{theme}.svg"), svgs[theme]);
    }
    WriteText(Path.Combine(svgDirectory, "picvium-wordmark-master.svg"), svgs["light"]);

    // Widths: app/web header 160/320/480 (1x/2x/3x), README 480/960, intro page 720/1440/2160.
    int[] widths = [160, 320, 480, 720, 960, 1440, 2160];
    foreach (var theme in new[] { "light", "dark", "monochrome" })
    {
        var themeDirectory = Path.Combine(pngDirectory, theme);
        Directory.CreateDirectory(themeDirectory);
        foreach (var width in widths)
        {
            WriteBytes(Path.Combine(themeDirectory, $"picvium-wordmark-{width}.png"), EncodePng(RenderWidth(svgs[theme], width)));
        }
    }

    // Flat variant (50 % stop everywhere) to show the gradient next to a solid fill.
    var flatTokens = new Dictionary<string, string>(themes["light"]);
    foreach (var stop in new[] { "body.stop0", "body.stop25", "body.stop75", "body.stop100" })
    {
        flatTokens[stop] = themes["light"]["body.stop50"];
    }
    var flat = Generate(template, flatTokens, "light-flat", "wordmark");

    using var svgImage = RenderWidth(svgs["light"], 1200);
    using var flatImage = RenderWidth(flat, 1200);
    if (File.Exists(boardPath))
    {
        // Board crop (149,284)-(1349,576) is the template coordinate frame at 1:1.
        using var reference = CropReference(boardPath, SKRect.Create(149, 284, 1200, 292));
        var referenceProfile = LuminanceProfile(reference, opaqueReference: true);
        var svgProfile = LuminanceProfile(svgImage, opaqueReference: false);
        Console.WriteLine($"wordmark body luminance  P: reference {Band(referenceProfile, 25, 215):F1} / svg {Band(svgProfile, 25, 215):F1}" +
                          $"  m: reference {Band(referenceProfile, 937, 1177):F1} / svg {Band(svgProfile, 937, 1177):F1}");
        WriteBytes(Path.Combine(previewDirectory, "compare-reference-vs-svg.png"), EncodePng(WordmarkCompare(reference, svgImage)));
        WriteBytes(Path.Combine(previewDirectory, "wordmark-gradient-check.png"),
            EncodePng(GradientCheck(svgImage, flatImage, referenceProfile, svgProfile, LuminanceProfile(flatImage, opaqueReference: false))));
    }
    WriteBytes(Path.Combine(previewDirectory, "wordmark-theme-sheet.png"), EncodePng(WordmarkThemeSheet(svgs)));
}

static SKImage CropReference(string path, SKRect source)
{
    using var image = SKImage.FromEncodedData(path) ?? throw new InvalidOperationException($"Cannot decode {path}");
    using var surface = SKSurface.Create(new SKImageInfo((int)source.Width, (int)source.Height, SKColorType.Rgba8888, SKAlphaType.Premul))!;
    surface.Canvas.DrawImage(image, source, SKRect.Create(0, 0, source.Width, source.Height), SKSamplingOptions.Default);
    return surface.Snapshot();
}

// Mean luminance of letter-body pixels per 8 px column band, rows 100..265 (below the dots).
static double[] LuminanceProfile(SKImage image, bool opaqueReference)
{
    using var bitmap = SKBitmap.FromImage(image);
    var bands = new double[(bitmap.Width + 7) / 8];
    var counts = new int[bands.Length];
    for (var y = 100; y < Math.Min(266, bitmap.Height); y++)
    {
        for (var x = 0; x < bitmap.Width; x++)
        {
            var c = bitmap.GetPixel(x, y);
            var luminance = (0.2126 * c.Red) + (0.7152 * c.Green) + (0.0722 * c.Blue);
            var isBody = opaqueReference ? luminance < 120 : c.Alpha > 250;
            if (isBody)
            {
                bands[x / 8] += luminance;
                counts[x / 8]++;
            }
        }
    }
    for (var i = 0; i < bands.Length; i++)
    {
        bands[i] = counts[i] > 40 ? bands[i] / counts[i] : double.NaN;
    }
    return bands;
}

static double Band(double[] profile, int x0, int x1) =>
    profile.Skip(x0 / 8).Take((x1 - x0) / 8).Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Average();

static SKImage OnWhite(SKImage image)
{
    using var surface = SKSurface.Create(new SKImageInfo(image.Width, image.Height))!;
    surface.Canvas.Clear(SKColors.White);
    surface.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
    return surface.Snapshot();
}

static SKImage WordmarkCompare(SKImage reference, SKImage svg)
{
    const int label = 34, gap = 14;
    var width = 1200 + (gap * 2);
    var height = ((292 + label + gap) * 4) + gap;
    using var svgOnWhite = OnWhite(svg);
    using var surface = SKSurface.Create(new SKImageInfo(width, height))!;
    var canvas = surface.Canvas;
    canvas.Clear(new SKColor(0xF2, 0xF4, 0xF7));
    string[] titles = ["CI board main logo (light background, reference)", "SVG master (light theme)", "Overlay 50%", "Difference (black = match)"];
    for (var i = 0; i < titles.Length; i++)
    {
        var top = gap + (i * (292 + label + gap));
        DrawLabel(canvas, titles[i], gap, top + 24, SKColors.Black);
        var slot = SKRect.Create(gap, top + label, 1200, 292);
        canvas.DrawImage(i == 1 ? svgOnWhite : reference, slot, SKSamplingOptions.Default);
        if (i == 2)
        {
            using var half = new SKPaint { Color = SKColors.White.WithAlpha(128) };
            canvas.SaveLayer(slot, half);
            canvas.DrawImage(svgOnWhite, slot, SKSamplingOptions.Default);
            canvas.Restore();
        }
        else if (i == 3)
        {
            using var difference = new SKPaint { BlendMode = SKBlendMode.Difference };
            canvas.DrawImage(svgOnWhite, slot, SKSamplingOptions.Default, difference);
        }
    }
    return surface.Snapshot();
}

static SKImage GradientCheck(SKImage gradient, SKImage flat, double[] referenceProfile, double[] svgProfile, double[] flatProfile)
{
    const int gap = 14, label = 34, chartHeight = 220;
    var width = 1200 + (gap * 2);
    var height = gap + ((label + 292 + gap) * 2) + label + chartHeight + gap;
    using var surface = SKSurface.Create(new SKImageInfo(width, height))!;
    var canvas = surface.Canvas;
    canvas.Clear(SKColors.White);
    var y = (float)gap;
    DrawLabel(canvas, "Light theme: one continuous left-to-right body gradient (shared userSpaceOnUse gradient)", gap, y + 24, SKColors.Black);
    canvas.DrawImage(gradient, gap, y + label, SKSamplingOptions.Default);
    y += label + 292 + gap;
    DrawLabel(canvas, "Same paths with a flat fill (50% stop) for comparison", gap, y + 24, SKColors.Black);
    canvas.DrawImage(flat, gap, y + label, SKSamplingOptions.Default);
    y += label + 292 + gap;
    DrawLabel(canvas, "Body luminance per 8 px column: gray = reference, blue = SVG gradient, orange = flat", gap, y + 24, SKColors.Black);
    var chart = SKRect.Create(gap, y + label, 1200, chartHeight);
    using (var frame = new SKPaint { Color = new SKColor(0xDD, 0xDD, 0xDD), Style = SKPaintStyle.Stroke })
    {
        canvas.DrawRect(chart, frame);
    }

    void Plot(double[] profile, SKColor color)
    {
        using var paint = new SKPaint { Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, IsAntialias = true };
        using var builder = new SKPathBuilder();
        var started = false;
        for (var i = 0; i < profile.Length; i++)
        {
            if (double.IsNaN(profile[i]))
            {
                started = false;
                continue;
            }
            var px = chart.Left + (i * 8) + 4;
            var py = chart.Bottom - (float)(profile[i] / 120.0 * chart.Height);
            if (started)
            {
                builder.LineTo(px, py);
            }
            else
            {
                builder.MoveTo(px, py);
            }
            started = true;
        }
        using var path = builder.Detach();
        canvas.DrawPath(path, paint);
    }

    Plot(referenceProfile, new SKColor(0x88, 0x88, 0x88));
    Plot(flatProfile, new SKColor(0xF0, 0x8A, 0x24));
    Plot(svgProfile, new SKColor(0x2F, 0x7C, 0xF6));
    return surface.Snapshot();
}

static SKImage WordmarkThemeSheet(Dictionary<string, string> svgs)
{
    const int cellWidth = 520, cellHeight = 160, labelWidth = 230, header = 40, logoWidth = 440;
    SKColor[] backgrounds = [SKColors.White, new SKColor(0xE9, 0xEE, 0xF5), new SKColor(0x0B, 0x0F, 0x14), SKColors.Black];
    string[] names = ["#FFFFFF", "#E9EEF5", "#0B0F14 (navy)", "#000000"];
    var width = labelWidth + (cellWidth * backgrounds.Length);
    var height = header + (cellHeight * svgs.Count);
    using var surface = SKSurface.Create(new SKImageInfo(width, height))!;
    var canvas = surface.Canvas;
    canvas.Clear(new SKColor(0xF2, 0xF4, 0xF7));
    for (var c = 0; c < backgrounds.Length; c++)
    {
        DrawLabel(canvas, names[c], labelWidth + (c * cellWidth) + 20, 28, SKColors.Black);
    }

    var row = 0;
    foreach (var (theme, svg) in svgs)
    {
        DrawLabel(canvas, theme, 12, header + (row * cellHeight) + (cellHeight / 2), SKColors.Black);
        using var image = RenderWidth(svg, logoWidth);
        for (var c = 0; c < backgrounds.Length; c++)
        {
            var cell = SKRect.Create(labelWidth + (c * cellWidth), header + (row * cellHeight), cellWidth, cellHeight);
            using var fill = new SKPaint { Color = backgrounds[c] };
            canvas.DrawRect(cell, fill);
            canvas.DrawImage(image, cell.Left + ((cellWidth - image.Width) / 2f), cell.Top + ((cellHeight - image.Height) / 2f), SKSamplingOptions.Default);
        }
        row++;
    }
    return surface.Snapshot();
}

static void DrawLabel(SKCanvas canvas, string text, float x, float y, SKColor color)
{
    using var font = new SKFont(SKTypeface.Default, 20);
    using var paint = new SKPaint { Color = color, IsAntialias = true };
    canvas.DrawText(text, x, y, SKTextAlign.Left, font, paint);
}

// ICO container with PNG-compressed entries (Windows Vista and later).
static byte[] BuildIco(int[] sizes, Func<int, byte[]> png)
{
    var images = sizes.Select(size => (Size: size, Png: png(size))).ToList();
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream);
    writer.Write((ushort)0);
    writer.Write((ushort)1);
    writer.Write((ushort)images.Count);
    var offset = 6 + (16 * images.Count);
    foreach (var (size, data) in images)
    {
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(data.Length);
        writer.Write(offset);
        offset += data.Length;
    }
    foreach (var (_, data) in images)
    {
        writer.Write(data);
    }
    writer.Flush();
    return stream.ToArray();
}

// ICNS container with PNG entries (big-endian lengths). Not verified on macOS yet.
static byte[] BuildIcns((string Type, int Size)[] entries, Func<int, byte[]> png)
{
    var chunks = entries.Select(entry => (entry.Type, Data: png(entry.Size))).ToList();
    using var stream = new MemoryStream();
    void WriteBigEndian(uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    stream.Write("icns"u8);
    WriteBigEndian((uint)(8 + chunks.Sum(chunk => 8 + chunk.Data.Length)));
    foreach (var (type, data) in chunks)
    {
        stream.Write(System.Text.Encoding.ASCII.GetBytes(type));
        WriteBigEndian((uint)(8 + data.Length));
        stream.Write(data);
    }
    return stream.ToArray();
}

static void WriteText(string path, string text)
{
    File.WriteAllText(path, text.ReplaceLineEndings("\n"), new System.Text.UTF8Encoding(false));
    Console.WriteLine($"{Path.GetFileName(path),-44} {text.Length,10:N0} chars");
}

static void WriteBytes(string path, byte[] bytes)
{
    File.WriteAllBytes(path, bytes);
    Console.WriteLine($"{Path.GetRelativePath(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!, path),-44} {bytes.Length,10:N0} bytes");
}
