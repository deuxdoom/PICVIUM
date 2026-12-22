namespace Picvium.Core.Imaging;

/// <summary>Size in decoded image pixels. Never mixed with UI DIP sizes (see <see cref="Viewing.DipSize"/>).</summary>
public readonly record struct ImagePixelSize(int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public long PixelCount => (long)Width * Height;

    public override string ToString() => $"{Width}×{Height}";
}
