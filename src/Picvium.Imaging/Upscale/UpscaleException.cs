namespace Picvium.Imaging.Upscale;

/// <summary>Whether the AI upscale engine can run here (Vulkan is checked separately by <see cref="Platform.VulkanProbe"/>).</summary>
public enum AiUpscaleSupport
{
    Available,
    /// <summary>The engine is verified for Windows x64 only (D-075).</summary>
    UnsupportedPlatform,
    /// <summary>The engine or a model file is missing from lib/realesrgan.</summary>
    EngineMissing,
    /// <summary>The model path is longer than the engine's 240-character path buffer allows.</summary>
    PathTooLong,
    /// <summary>Microsoft's OpenMP runtime (vcomp140.dll) is neither beside the engine nor installed.</summary>
    RuntimeMissing,
}

/// <summary>Result codes of a failed AI upscale; the UI maps them to its own messages (MASTER_SPEC [20.3]).</summary>
public enum UpscaleFailure
{
    /// <summary>The engine is not available (<see cref="UpscaleException.Support"/> says why).</summary>
    Unavailable,
    /// <summary>The scale is not offered or a working frame exceeds 48 MP or 32,768 px per side.</summary>
    TooLarge,
    /// <summary>The engine could not load a library it needs (the OpenMP runtime or the Vulkan loader).</summary>
    RuntimeMissing,
    /// <summary>The engine reached its memory limit.</summary>
    OutOfMemory,
    /// <summary>The engine stopped with an error or wrote no result (usually the GPU driver or Vulkan).</summary>
    EngineFailed,
    /// <summary>The engine's result had the wrong size or failed the damage check; nothing is shown or saved.</summary>
    DamagedOutput,
}

public sealed class UpscaleException(UpscaleFailure failure, string message, string? engineLog = null, Exception? inner = null)
    : Exception(message, inner)
{
    public UpscaleFailure Failure { get; } = failure;

    /// <summary>Why the engine is unavailable, for <see cref="UpscaleFailure.Unavailable"/>.</summary>
    public AiUpscaleSupport Support { get; init; } = AiUpscaleSupport.Available;

    /// <summary>The engine's own messages (at most 12,000 characters), for details and bug reports.</summary>
    public string? EngineLog { get; } = engineLog;
}
