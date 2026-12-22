using Picvium.Core.Imaging;

namespace Picvium.Imaging;

public interface IAnimationSource : IDisposable
{
    ImageFileFormat Format { get; }
    ImagePixelSize Size { get; }
    int FrameCount { get; }
    int PlayCount { get; }
    bool IsTruncated { get; }
    bool IsStreaming { get; }
    IReadOnlyList<TimeSpan> Delays { get; }
    byte[] ReadFrame(int index, CancellationToken token);
    void CopyFrameTo(int index, nint destination, int rowBytes);
    void ApplyDisplayProfile(byte[]? profile, CancellationToken token);
}
