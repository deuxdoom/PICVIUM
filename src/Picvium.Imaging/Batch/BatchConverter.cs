using Picvium.Core.Batch;
using Picvium.Core.Editing;
using Picvium.Imaging.Upscale;
using Picvium.Imaging.Platform;

namespace Picvium.Imaging.Batch;

/// <summary>Bounded workers, original-order results and atomic creation without source overwrites.</summary>
public static class BatchConverter
{
    public static Task<BatchResult> RunAsync(BatchPlan plan, SaveFormatInfo format, int quality,
        IProgress<BatchProgress>? progress, CancellationToken token, BatchRunOptions? options = null)
    {
        if (!ImageEncoder.Formats.Contains(format) || format.Extension != plan.Extension || format.HasQuality && quality is < 1 or > 100)
            throw new ArgumentException("The format or quality does not match the batch plan.");
        options ??= new(); options.Validate();
        options = options with { Recipe = EditRecipe.Parse(new EditRecipe { Steps = options.Recipe }.Serialize()).Steps };
        return Task.Run(() => RunAsyncCore(plan, format, quality, progress, token, options));
    }

    private static async Task<BatchResult> RunAsyncCore(BatchPlan plan, SaveFormatInfo format, int quality, IProgress<BatchProgress>? progress, CancellationToken token, BatchRunOptions options)
    {
        var results = new BatchFileResult?[plan.Items.Count];
        var next = -1; var completed = 0; var sync = new object();
        var succeeded = 0;
        var failed = 0;
        var skipped = 0;
        void Report(string? current) => progress?.Report(new BatchProgress(plan.Items.Count, completed, succeeded, failed, skipped, current));
        async Task Worker()
        {
          while (!token.IsCancellationRequested)
          {
            var index = Interlocked.Increment(ref next); if (index >= plan.Items.Count) break;
            var item = plan.Items[index];
            lock (sync) Report(item.Source);
            BatchFileResult result;
            try
            {
                token.ThrowIfCancellationRequested();
                if (item.SkipReason != BatchReason.None)
                    result = new(item, BatchOutcome.Skipped, item.SkipReason);
                else if (File.Exists(item.Target) || Directory.Exists(item.Target))
                    result = new(item, BatchOutcome.Skipped, BatchReason.TargetExists);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(item.Target)!);
                    if (options.AiScale == 0) ImageEncoder.SaveNew(item.Source, item.Target, format, quality, token, options);
                    else await SaveAiAsync(item, format, quality, options, token).ConfigureAwait(false);
                    result = new(item, BatchOutcome.Succeeded);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (ImageDecodeException ex)
            {
                var reason = ex.Failure switch
                {
                    ImageDecodeFailure.UnsupportedFormat => BatchReason.UnsupportedFormat,
                    ImageDecodeFailure.TooLarge => BatchReason.TooLarge,
                    ImageDecodeFailure.Blocked => BatchReason.Blocked,
                    _ => BatchReason.Corrupt,
                };
                result = new(item, BatchOutcome.Failed, reason, ex.Message);
            }
            catch (UnauthorizedAccessException ex) { result = new(item, BatchOutcome.Failed, BatchReason.AccessDenied, ex.Message); }
            catch (IOException ex)
            {
                // A target may have appeared since the existence check. File.Move(false) keeps it intact.
                result = File.Exists(item.Target) || Directory.Exists(item.Target)
                    ? new(item, BatchOutcome.Skipped, BatchReason.TargetExists)
                    : new(item, BatchOutcome.Failed, BatchReason.IoError, ex.Message);
            }
            catch (ArgumentException ex) { result = new(item, BatchOutcome.Failed, BatchReason.IoError, ex.Message); }
            catch (UpscaleException ex) { result = new(item, BatchOutcome.Failed, BatchReason.IoError, ex.Message); }
            catch (ImageMagick.MagickException ex)
            { result = new(item, BatchOutcome.Failed, ex is ImageMagick.MagickResourceLimitErrorException ? BatchReason.TooLarge
                : ex is ImageMagick.MagickPolicyErrorException ? BatchReason.Blocked : BatchReason.Corrupt, ex.Message); }
            lock (sync)
            {
            results[index] = result; completed++;
            switch (result.Outcome)
            {
                case BatchOutcome.Succeeded: succeeded++; break;
                case BatchOutcome.Failed: failed++; break;
                case BatchOutcome.Skipped: skipped++; break;
            }
            Report(null);
            }
          }
        }
        await Task.WhenAll(Enumerable.Range(0, options.AiScale > 0 ? 1 : options.Workers).Select(_ => Task.Run(Worker))).ConfigureAwait(false);
        return new BatchResult(plan.Items.Count, Array.AsReadOnly(results.OfType<BatchFileResult>().ToArray()), token.IsCancellationRequested);
    }

    private static async Task SaveAiAsync(BatchItem item, SaveFormatInfo format, int quality, BatchRunOptions options, CancellationToken token)
    {
        using var decoded = ImageDecoder.Decode(item.Source, token);
        using var source = decoded.Detach();
        foreach (var step in options.Steps(decoded.Size)) ImageEncoder.Apply(source, step, token);
        var profiles = options.PreserveMetadata ? source.ProfileNames.Where(n => n is "exif" or "xmp" or "iptc")
            .Select(n => source.GetProfile(n)!).ToArray() : [];
        var support = RealEsrganEngine.Check(RealEsrganEngine.InstalledFolder, out var engine);
        if (engine is null) throw new UpscaleException(UpscaleFailure.Unavailable, $"AI engine unavailable: {support}");
        using var output = await AiUpscaler.UpscaleAsync(source, options.AiModel, options.AiScale, engine, null, token).ConfigureAwait(false);
        using var image = (ImageMagick.MagickImage)output.Image.Clone();
        foreach (var profile in profiles) image.SetProfile(profile);
        if (!options.PreserveMetadata) ImageEncoder.RemoveMetadata(image);
        ImageEncoder.Write(image, item.Target, format, quality, token, overwrite: false, options: options.Encoding with { PreserveMetadata = options.PreserveMetadata });
    }
}
