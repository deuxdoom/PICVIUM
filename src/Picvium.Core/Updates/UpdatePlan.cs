using System.Text.Json;

namespace Picvium.Core.Updates;

public sealed record UpdatePlan(string Root, string Workspace, string CurrentVersion, UpdateRelease Release, int ParentId, long ParentStartedUtcTicks, string Nonce)
{
    public string Package => UpdatePackage.Inside(Workspace, Release.PackageKind == UpdatePackageKind.Installed ? "setup.exe" : "package.zip");
    public string Staged => UpdatePackage.Inside(Workspace, Release.PackageKind == UpdatePackageKind.Installed ? "helper" : "new");
    public static string InstalledWorkspaceParent => Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Picvium", "updates"));
    public string Backup => UpdatePackage.Inside(Workspace, "backup");
    public string PlanFile => UpdatePackage.Inside(Workspace, "plan.json");
    public string JournalFile => UpdatePackage.Inside(Workspace, "journal.json");
    public string ReadyFile => UpdatePackage.Inside(Workspace, "ready.txt");
    public string ConsentFile => UpdatePackage.Inside(Workspace, "consent.txt");

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Root) || string.IsNullOrWhiteSpace(Workspace) || Release is null || Release.Version is null
            || Release.Asset?.Url is null) throw new InvalidDataException("Incomplete update plan.");
        var root = Path.GetFullPath(Root);
        var workspace = Path.GetFullPath(Workspace);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!Path.IsPathFullyQualified(Root) || !Path.IsPathFullyQualified(Workspace) || !root.Equals(Root, comparison)
            || !workspace.Equals(Workspace, comparison) || root == Path.GetPathRoot(root)
            || !Path.GetDirectoryName(workspace)!.Equals(Release.PackageKind == UpdatePackageKind.Installed
                ? InstalledWorkspaceParent : Path.Combine(root, ".picvium-update"), comparison)
            || Release.PackageKind == UpdatePackageKind.Installed && workspace.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, comparison)
            || !Guid.TryParseExact(Path.GetFileName(workspace), "N", out _) || !Guid.TryParseExact(Nonce, "N", out _))
            throw new InvalidDataException("Invalid update workspace.");
        UpdatePackage.RejectLinks(root); UpdatePackage.RejectLinks(workspace);
        if (Release.Asset is not { } asset || Release.Version <= UpdateRelease.ParseVersion(CurrentVersion)
            || UpdateRelease.ParseVersion(Release.Tag) != Release.Version || ParentId <= 0 || ParentStartedUtcTicks <= 0
            || asset.Size <= 0 || asset.Size > UpdateRelease.MaximumDownload || !UpdateRelease.IsHash(asset.Sha256)
            || asset.Name != UpdateRelease.PackageName(Release.Version, Release.PackageKind)
            || asset.Url.AbsoluteUri != $"https://github.com/{UpdateRelease.Repository}/releases/download/{Release.Tag}/{asset.Name}")
            throw new InvalidDataException("Invalid update plan.");
    }

    public void Save()
    {
        Validate();
        var data = JsonSerializer.SerializeToUtf8Bytes(this, UpdatePackage.JsonOptions);
        if (data.Length > 65536) throw new InvalidDataException("Update plan is too large.");
        using var output = new FileStream(PlanFile, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(data); output.Flush(true);
    }

    public static UpdatePlan Read(string path)
    {
        UpdatePackage.RejectLinks(path);
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("Update plan is too large.");
        using var input = File.OpenRead(path);
        var plan = JsonSerializer.Deserialize<UpdatePlan>(input, UpdatePackage.JsonOptions) ?? throw new InvalidDataException("Empty update plan.");
        plan.Validate();
        if (!Path.GetFullPath(path).Equals(plan.PlanFile, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Update plan path differs.");
        return plan;
    }
}
