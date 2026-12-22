using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Animation;

/// <summary>
/// One frame split out of an animation container: a standalone still image in <see cref="Coder"/> that the engine
/// decodes on its own, plus where and how it is drawn. <see cref="Entry"/> picks one image of a multi-image file
/// (the largest icon of an ANI frame).
/// </summary>
internal sealed record EncodedFrame(PixelRect Area, TimeSpan Delay, FrameDisposal Disposal, FrameBlend Blend,
    MagickFormat Coder, byte[] Image, uint Entry = 0, byte[]? ColorProfile = null);

/// <summary>A demuxed animation. <see cref="Truncated"/> is set when the file ended before its terminator.</summary>
internal sealed record AnimationContainer(ImagePixelSize Canvas, int PlayCount, IReadOnlyList<EncodedFrame> Frames,
    bool Truncated);
