namespace Picvium.Core.Viewing;

/// <summary>Frame order for playback: one delay per frame and the file's play count (0 = forever).</summary>
public sealed class AnimationPlayback
{
    private readonly TimeSpan[] _delays;
    private int _completedPlays;

    public AnimationPlayback(IReadOnlyList<TimeSpan> delays, int playCount)
    {
        ArgumentOutOfRangeException.ThrowIfZero(delays.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(playCount);
        _delays = [.. delays];
        PlayCount = playCount;
    }

    public int FrameCount => _delays.Length;

    /// <summary>How many times the whole animation plays; 0 means it repeats until stopped.</summary>
    public int PlayCount { get; }

    public int FrameIndex { get; private set; }

    /// <summary>True after the last play ended; the last frame stays visible.</summary>
    public bool IsFinished { get; private set; }

    public TimeSpan CurrentDelay => _delays[FrameIndex];
    public void Seek(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index,(uint)FrameCount,nameof(index));
        FrameIndex=index; _completedPlays=0; IsFinished=false;
    }

    /// <summary>Steps to the next frame. Returns false, and stays on the last frame, when the last play ends.</summary>
    public bool Advance()
    {
        if (IsFinished)
            return false;
        if (FrameIndex + 1 < _delays.Length)
        {
            FrameIndex++;
            return true;
        }
        _completedPlays++;
        if (PlayCount != 0 && _completedPlays >= PlayCount)
        {
            IsFinished = true;
            return false;
        }
        FrameIndex = 0;
        return true;
    }

    public void Restart()
    {
        FrameIndex = 0;
        _completedPlays = 0;
        IsFinished = false;
    }
}
