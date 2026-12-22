namespace Picvium.Imaging;

public enum ImageDecodeFailure
{
    /// <summary>The file signature is not a format the app can open yet.</summary>
    UnsupportedFormat,
    /// <summary>
    /// The header declares dimensions above <see cref="ImageDecodeLimits"/>, or decoding hit an engine resource
    /// limit (memory/disk, frame count, time).
    /// </summary>
    TooLarge,
    /// <summary>The file needs something the security policy denies (e.g. an embedded format that is not allowed).</summary>
    Blocked,
    /// <summary>The engine could not decode the data (damaged, truncated or malformed).</summary>
    Corrupt,
}

public sealed class ImageDecodeException(ImageDecodeFailure failure, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public ImageDecodeFailure Failure { get; } = failure;
}
