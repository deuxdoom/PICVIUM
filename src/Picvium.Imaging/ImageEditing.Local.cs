using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

public static partial class ImageEditing
{
    internal static void RegionEffect(MagickImage image, RegionEffectSettings settings, bool mosaic, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested();
        var area = settings.Area;
        if ((long)area.X + area.Width > image.Width || (long)area.Y + area.Height > image.Height)
            throw new ArgumentOutOfRangeException(nameof(settings), "The region is outside the edited image.");
        image.ColorType = image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor;
        using var region = (MagickImage)image.CloneArea(area.X, area.Y, (uint)area.Width, (uint)area.Height);
        region.ResetPage();
        var extent = Math.Min(area.Width, area.Height) * settings.Strength / 100;
        if (mosaic)
        {
            var block = Math.Max(1, (int)Math.Round(extent));
            void Progress(object? sender, ProgressEventArgs e) => e.Cancel = token.IsCancellationRequested;
            region.Progress += Progress;
            try
            {
                // Average real samples into a coarse grid, then expand with nearest-neighbour blocks.
                region.FilterType = FilterType.Box;
                region.Resize(new MagickGeometry((uint)Math.Max(1, (area.Width + block - 1) / block),
                    (uint)Math.Max(1, (area.Height + block - 1) / block)) { IgnoreAspectRatio = true });
                token.ThrowIfCancellationRequested();
                region.FilterType = FilterType.Point;
                region.Resize(new MagickGeometry((uint)area.Width, (uint)area.Height) { IgnoreAspectRatio = true });
                token.ThrowIfCancellationRequested();
            }
            catch (MagickException) when (token.IsCancellationRequested) { token.ThrowIfCancellationRequested(); throw; }
            finally { try { region.Progress -= Progress; } catch (ObjectDisposedException) when (token.IsCancellationRequested) { } }
        }
        else GaussianBlur(region, new BlurSettings(Math.Min(50, extent / 2)), token);
        token.ThrowIfCancellationRequested();
        // Exact Q16 RGB replacement: outside pixels and every original alpha sample remain unchanged.
        image.CopyPixels(region, new MagickGeometry((uint)area.Width, (uint)area.Height), area.X, area.Y, Channels.RGB);
    }

    internal static void RedEye(MagickImage image, RedEyeSettings settings, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if (settings.IsNeutral) return;
        var size = new ImagePixelSize((int)image.Width, (int)image.Height);
        foreach (var center in settings.Centers)
            if (!center.IsInside(size)) throw new ArgumentOutOfRangeException(nameof(settings), "An eye region is outside the edited image.");
        image.ColorType = image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor;
        using var pixels = image.GetPixels();
        var channels = (int)pixels.Channels;
        var red = (int)pixels.GetChannelIndex(PixelChannel.Red)!.Value;
        var green = (int)pixels.GetChannelIndex(PixelChannel.Green)!.Value;
        var blue = (int)pixels.GetChannelIndex(PixelChannel.Blue)!.Value;
        var alpha = pixels.GetChannelIndex(PixelChannel.Alpha);
        foreach (var center in settings.Centers)
        {
            var bounds = LocalBrush.Bounds(center, settings.Radius, size);
            for (var y = bounds.Y; y < bounds.Y + bounds.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                var row = pixels.GetArea(bounds.X, y, (uint)bounds.Width, 1)!;
                for (var x = 0; x < bounds.Width; x++)
                {
                    var i = x * channels;
                    if (alpha is { } a && row[i + (int)a] == 0) continue;
                    var r = row[i + red]; var g = row[i + green]; var b = row[i + blue];
                    if (r <= Math.Max(g, b) * settings.Threshold || r < 6553) continue;
                    var dx = bounds.X + x - center.X; var dy = y - center.Y;
                    var weight = settings.Amount / 100 * LocalBrush.Weight(Math.Sqrt(dx * dx + dy * dy), settings.Radius, settings.Feather);
                    row[i + red] = (ushort)Math.Clamp(Math.Round(r + weight * ((g + b) / 2.0 - r)), 0, 65535);
                }
                pixels.SetArea(bounds.X, y, (uint)bounds.Width, 1, row);
            }
        }
    }

    internal static void SpotRepair(MagickImage image, SpotRepairSettings settings, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if (settings.IsNeutral) return;
        var size = new ImagePixelSize((int)image.Width, (int)image.Height);
        foreach (var dab in settings.Dabs)
            if (!dab.Source.IsInside(size) || !dab.Target.IsInside(size))
                throw new ArgumentOutOfRangeException(nameof(settings), "A repair center is outside the edited image.");
        image.ColorType = image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor;
        using var original = (MagickImage)image.Clone();
        // Separate the immutable sampling cache before source/target pixel views coexist (D-121).
        image.Evaluate(Channels.RGB, EvaluateOperator.Add, 0); token.ThrowIfCancellationRequested();
        using var source = original.GetPixels(); using var target = image.GetPixels();
        var channels = (int)target.Channels;
        var red = (int)target.GetChannelIndex(PixelChannel.Red)!.Value;
        var green = (int)target.GetChannelIndex(PixelChannel.Green)!.Value;
        var blue = (int)target.GetChannelIndex(PixelChannel.Blue)!.Value;
        var alpha = target.GetChannelIndex(PixelChannel.Alpha);
        foreach (var dab in settings.Dabs)
        {
            var bounds = LocalBrush.Bounds(dab.Target, settings.Radius, size);
            var shiftX = dab.Source.X - dab.Target.X; var shiftY = dab.Source.Y - dab.Target.Y;
            // Clip both grids together; a source outside the canvas never supplies a fabricated sample.
            var left = Math.Max(bounds.X, -shiftX); var right = Math.Min(bounds.X + bounds.Width, size.Width - shiftX);
            var top = Math.Max(bounds.Y, -shiftY); var bottom = Math.Min(bounds.Y + bounds.Height, size.Height - shiftY);
            if (right <= left || bottom <= top) continue;
            for (var y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                var samples = source.GetArea(left + shiftX, y + shiftY, (uint)(right - left), 1)!;
                var row = target.GetArea(left, y, (uint)(right - left), 1)!;
                for (var x = left; x < right; x++)
                {
                    var i = (x - left) * channels;
                    if (alpha is { } a && (row[i + (int)a] == 0 || samples[i + (int)a] == 0)) continue;
                    var dx = x - dab.Target.X; var dy = y - dab.Target.Y;
                    var weight = settings.Amount / 100 * LocalBrush.Weight(Math.Sqrt(dx * dx + dy * dy), settings.Radius, settings.Feather)
                        * (alpha is { } aa ? samples[i + (int)aa] / 65535.0 : 1);
                    row[i + red] = Mix(row[i + red], samples[i + red], weight);
                    row[i + green] = Mix(row[i + green], samples[i + green], weight);
                    row[i + blue] = Mix(row[i + blue], samples[i + blue], weight);
                }
                target.SetArea(left, y, (uint)(right - left), 1, row);
            }
        }
        static ushort Mix(ushort target, ushort source, double weight) => (ushort)Math.Clamp(Math.Round(target + weight * (source - target)), 0, 65535);
    }
}
