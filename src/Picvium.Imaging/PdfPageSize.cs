namespace Picvium.Imaging;

/// <summary>PDF page dimensions in points (1/72 inch), after CropBox and page rotation.</summary>
public sealed record PdfPageSize(double WidthPoints, double HeightPoints);

/// <summary>A device-pixel rectangle within a PDF page rendered at PageWidth × PageHeight.</summary>
public sealed record PdfRenderRegion(int PageWidth, int PageHeight, int X, int Y, int Width, int Height)
{
    internal void Validate()
    {
        if (PageWidth <= 0 || PageHeight <= 0 || X < 0 || Y < 0 || Width <= 0 || Height <= 0
            || Width > 4096 || Height > 4096 || (long)X + Width > PageWidth || (long)Y + Height > PageHeight)
            throw new ArgumentOutOfRangeException(nameof(PdfRenderRegion));
    }
}
