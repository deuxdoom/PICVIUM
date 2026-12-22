namespace Picvium.Imaging;

/// <summary>
/// Formats the app opens (T1-01, T1-FMT-B1). Further REQ-FMT-05 formats are added by later T1-FMT tickets;
/// see <see cref="ImageFormats.All"/> for names and extensions.
/// </summary>
public enum ImageFileFormat
{
    Jpeg,
    Png,
    Bmp,
    Gif,
    Tiff,
    WebP,
    Avif,
    Heic,
    JpegXl,
    /// <summary>JPEG 2000 in the JP2 box container.</summary>
    Jpeg2000,
    /// <summary>Raw JPEG 2000 codestream (J2K, J2C, JPC).</summary>
    Jpeg2000Codestream,
    Pcx,
    Dcx,
    Tga,
    Wbmp,
    Psd,
    Psb,
    Pict,
    Ico,
    Cur,
    /// <summary>Animated cursor (RIFF ACON); its frames are ICO/CUR images (T1-FMT-B2b).</summary>
    Ani,
    Svg,
    Svgz,
    Wmf,
    Emf,
    /// <summary>
    /// Camera RAW decoded by LibRaw through the engine's DNG coder (T1-FMT-C2b): only the 21 extensions whose CC0 samples
    /// decoded in full in T1-FMT-C1. CS1 and Creo HDR stay rejected (T1-FMT-C3); X3F and GPR have separate decoders below.
    /// </summary>
    CameraRaw,
    /// <summary>Sigma Foveon X3F, through the separate LibRaw/X3FTOOLS library (T1-FMT-C3b).</summary>
    SigmaX3f,
    /// <summary>GoPro GPR (VC-5 DNG): isolated GPR SDK worker, then the same LibRaw library (T1-FMT-C3c).</summary>
    GoProGpr,
    /// <summary>Static PDF pages rendered with PDFium (no scripts or interactive forms).</summary>
    Pdf,
    /// <summary>DOS EPS with an embedded TIFF or WMF preview. PostScript is never interpreted.</summary>
    EpsPreview,
}
