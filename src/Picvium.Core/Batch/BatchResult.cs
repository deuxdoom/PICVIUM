namespace Picvium.Core.Batch;

public enum BatchOutcome { Succeeded, Failed, Skipped }

public sealed record BatchFileResult(BatchItem Item, BatchOutcome Outcome, BatchReason Reason = BatchReason.None, string? Detail = null);

public sealed record BatchProgress(int Total, int Completed, int Succeeded, int Failed, int Skipped, string? CurrentSource);

public sealed record BatchResult(int Total, IReadOnlyList<BatchFileResult> Files, bool Cancelled)
{
    public int Succeeded => Files.Count(f => f.Outcome == BatchOutcome.Succeeded);
    public int Failed => Files.Count(f => f.Outcome == BatchOutcome.Failed);
    public int Skipped => Files.Count(f => f.Outcome == BatchOutcome.Skipped);
    public int Unprocessed => Total - Files.Count;
}
