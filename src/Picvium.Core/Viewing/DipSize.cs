namespace Picvium.Core.Viewing;

/// <summary>Size in device-independent pixels of the UI.</summary>
public readonly record struct DipSize(double Width, double Height)
{
    public bool IsEmpty => !(Width > 0) || !(Height > 0);
}
