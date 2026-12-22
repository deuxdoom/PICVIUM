using System.Text.Json;
using System.Text.Json.Serialization;

namespace Picvium.Core.Imaging;

public sealed record ImageSaveOptions
{
    public bool PreserveMetadata { get; init; } = true;
    public int JpegSubsampling { get; init; }
    public bool JpegProgressive { get; init; }
    public int PngCompression { get; init; } = 6;
    public bool PreserveAnimation { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
    public void Validate()
    {
        if (JpegSubsampling is < 0 or > 3 || PngCompression is < 0 or > 9) throw new ArgumentException("Invalid image encoding options.");
    }
}
