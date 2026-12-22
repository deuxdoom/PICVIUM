using System.Diagnostics;
using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;

namespace Picvium.Imaging.Upscale;

public enum UpscaleStage { Preparing, Inferring, Finishing }

/// <summary>
/// Progress of an AI upscale. <see cref="Fraction"/> is the engine's own tile progress of the current inference step
/// (0–1) and null outside inference: no invented overall percentage (MASTER_SPEC [5.6]).
/// </summary>
public readonly record struct UpscaleProgress(UpscaleStage Stage, int Step, int Steps, double? Fraction);

/// <summary>
/// The AI upscale (STAGE 5A, D-075): ImageUpscaler's processing rules (Engine/UpscalePipeline.cs) on Picvium's decoder,
/// with the official Real-ESRGAN engine as a separate process. The source is never changed; the result is a new image.
/// No engine image object lives across an engine run, because the engine's per-image time limit (D-029) would end a
/// long inference's later steps; step images go through PNG files in a per-run workspace that is always removed.
/// </summary>
public static class AiUpscaler
{
    /// <summary>The engine is verified for Windows x64 only (D-075); elsewhere the command is not offered.</summary>
    public static bool IsPlatformSupported { get; } = OperatingSystem.IsWindows()
        && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;

    /// <summary>Whether the installed engine can run here. Vulkan is checked separately (<see cref="VulkanProbe"/>).</summary>
    public static AiUpscaleSupport Support => RealEsrganEngine.Check(RealEsrganEngine.InstalledFolder, out _);

    /// <summary>
    /// Upscales the page of <paramref name="sourcePath"/> after <paramref name="edits"/> (decoded again at full precision,
    /// orientation applied once, like Save As) on a worker thread.
    /// </summary>
    /// <exception cref="UpscaleException">The engine is unavailable, the size is over the limits, or the engine failed.</exception>
    /// <exception cref="ImageDecodeException">The source could not be decoded.</exception>
    public static Task<UpscaledImage> UpscaleAsync(string sourcePath, int? page, IReadOnlyList<ImageEdit> edits, UpscaleModel model,
        int scale, IProgress<UpscaleProgress>? progress, CancellationToken token)
    {
        var support = RealEsrganEngine.Check(RealEsrganEngine.InstalledFolder, out var engine);
        if (engine is null)
            throw new UpscaleException(support == AiUpscaleSupport.RuntimeMissing ? UpscaleFailure.RuntimeMissing : UpscaleFailure.Unavailable,
                $"The AI upscale engine is unavailable ({support}).") { Support = support };
        return Task.Run(async () =>
        {
            progress?.Report(new UpscaleProgress(UpscaleStage.Preparing, 0, 0, null));
            MagickImage image;
            using (var decoded = ImageDecoder.Decode(sourcePath, token, page: page))
                image = decoded.Detach();
            using (image)
            {
                foreach (var edit in edits)
                {
                    token.ThrowIfCancellationRequested();
                    ImageEncoder.Apply(image, edit, token);
                }
                return await UpscaleAsync(image, model, scale, engine, progress, token).ConfigureAwait(false);
            }
        }, token);
    }

    /// <param name="source">Decoded, upright pixels; prepared in place (8-bit sRGB) and not kept.</param>
    internal static async Task<UpscaledImage> UpscaleAsync(MagickImage source, UpscaleModel model, int scale, IUpscaleEngine engine,
        IProgress<UpscaleProgress>? progress, CancellationToken token)
    {
        ImagingEngine.EnsureInitialized();
        var plan = UpscalePlan.Create(new ImagePixelSize((int)source.Width, (int)source.Height), scale)
            ?? throw new UpscaleException(UpscaleFailure.TooLarge, $"{source.Width}×{source.Height} at {scale}× exceeds the AI upscale limits.");
        var timer = Stopwatch.StartNew();
        var (rgba, hasAlpha) = Prepare(source);
        var width = plan.Source.Width;
        var height = plan.Source.Height;
        var alpha = AlphaEdges.Extract(rgba, hasAlpha);
        var workspaceLease = TemporaryWorkspace.CreateUpscale();
        var workspace = workspaceLease.DirectoryPath;
        try
        {
            var input = Path.Combine(workspace, "input-0.png");
            using (var color = FromPixels(AlphaEdges.ColorInput(rgba, width, height, hasAlpha, token), width, height, PixelMapping.RGB))
                WritePng(color, input);
            var devices = new List<string>();
            var size = plan.Source;
            for (var step = 0; step < plan.Steps.Count; step++)
            {
                token.ThrowIfCancellationRequested();
                var number = step + 1;
                var inferred = Path.Combine(workspace, $"inferred-{step}.png");
                progress?.Report(new UpscaleProgress(UpscaleStage.Inferring, number, plan.Steps.Count, 0));
                var reported = await engine.InferAsync(input, inferred, model, size, workspace,
                    f => progress?.Report(new UpscaleProgress(UpscaleStage.Inferring, number, plan.Steps.Count, f)), token).ConfigureAwait(false);
                devices.AddRange(reported.Except(devices));
                token.ThrowIfCancellationRequested();
                var output = ReadPng(inferred);
                try
                {
                    if (output.Width != size.Width * 4 || output.Height != size.Height * 4)
                        throw new UpscaleException(UpscaleFailure.DamagedOutput,
                            $"The AI engine returned {output.Width}×{output.Height} for a {size.Width}×{size.Height} input.");
                    // Checked against what the step received, weighted by the visible alpha (ImageUpscaler: WithAlpha).
                    using (var reference = step == 0 ? FromPixels(rgba, width, height, hasAlpha ? PixelMapping.RGBA : null) : ReadPng(input))
                    {
                        if (step > 0) AlphaEdges.Apply(reference, alpha, width, height);
                        OutputIntegrity.Validate(reference, output);
                    }
                    File.Delete(inferred);
                    if (plan.Steps[step] == 2)
                    {
                        // Both models infer at 4×; a 2× step reduces that result with Lanczos.
                        output.FilterType = FilterType.Lanczos;
                        output.Resize(new MagickGeometry((uint)size.Width * 2, (uint)size.Height * 2) { IgnoreAspectRatio = true });
                    }
                    size = new ImagePixelSize((int)output.Width, (int)output.Height);
                    if (step + 1 < plan.Steps.Count)
                    {
                        File.Delete(input);
                        input = Path.Combine(workspace, $"input-{step + 1}.png");
                        WritePng(output, input);
                        output.Dispose();
                        continue;
                    }
                    progress?.Report(new UpscaleProgress(UpscaleStage.Finishing, number, plan.Steps.Count, null));
                    AlphaEdges.Apply(output, alpha, width, height);
                    return new UpscaledImage(output, plan, model, devices, timer.Elapsed, rgba);
                }
                catch
                {
                    output.Dispose();
                    throw;
                }
            }
            throw new UnreachableException();
        }
        finally { workspaceLease.Dispose(); }
    }

    /// <summary>
    /// ImageUpscaler's input rules (Imaging/ImageCodec.Load): opaque alpha dropped, an embedded RGB ICC profile converted
    /// to sRGB, 8 bits per channel. Returns packed 8-bit RGBA.
    /// </summary>
    private static (byte[] Rgba, bool HasAlpha) Prepare(MagickImage image)
    {
        if (image.HasAlpha && image.IsOpaque) image.Alpha(AlphaAction.Off);
        ImageColorManagement.Normalize(image, CancellationToken.None);
        image.Depth = 8;
        using var pixels = image.GetPixels();
        return (pixels.ToByteArray(PixelMapping.RGBA)!, image.HasAlpha);
    }

    /// <param name="mapping">RGB or RGBA; null reads packed RGBA without its alpha.</param>
    private static MagickImage FromPixels(byte[] pixels, int width, int height, PixelMapping? mapping)
    {
        var image = new MagickImage();
        try
        {
            image.ReadPixels(pixels, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, mapping ?? PixelMapping.RGBA));
            if (mapping != PixelMapping.RGBA) image.Alpha(AlphaAction.Off);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    /// <summary>8-bit RGB PNG (color type 2), the engine's input.</summary>
    private static void WritePng(MagickImage image, string path)
    {
        image.Depth = 8;
        image.Settings.SetDefine(MagickFormat.Png, "bit-depth", "8");
        image.Settings.SetDefine(MagickFormat.Png, "color-type", "2");
        image.Write(path, MagickFormat.Png);
    }

    private static MagickImage ReadPng(string path)
    {
        var image = new MagickImage();
        try
        {
            image.Read(path, new MagickReadSettings { Format = MagickFormat.Png });
            return image;
        }
        catch (MagickException ex)
        {
            image.Dispose();
            throw new UpscaleException(UpscaleFailure.DamagedOutput, "The AI engine result could not be read.", null, ex);
        }
    }

}
