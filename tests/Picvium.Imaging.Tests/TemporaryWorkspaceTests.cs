namespace Picvium.Imaging.Tests;

public sealed class TemporaryWorkspaceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-workspace-tests-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Expired(string parent, string prefix, string? marker = TemporaryWorkspace.LeaseContents)
    {
        var directory = Directory.CreateDirectory(Path.Combine(parent, prefix + Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(directory, "snapshot.bin"), "private snapshot");
        if (marker is not null) File.WriteAllText(Path.Combine(directory, TemporaryWorkspace.LeaseName), marker);
        Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow.AddDays(-2));
        return directory;
    }

    [Fact]
    public void CleanupReclaimsOnlyExpiredOwnedIdleFoldersAndPreservesActiveRecentLegacyAndForeignData()
    {
        var editor = Expired(_root, "editor-");
        var upscale = Expired(Path.Combine(_root, "upscale"), "");
        var legacy = Expired(_root, "editor-", marker: null);
        var foreign = Expired(_root, "editor-", marker: "foreign marker");
        var invalidName = Directory.CreateDirectory(Path.Combine(_root, "editor-not-a-guid")).FullName;
        File.WriteAllText(Path.Combine(invalidName, TemporaryWorkspace.LeaseName), TemporaryWorkspace.LeaseContents);
        Directory.SetLastWriteTimeUtc(invalidName, DateTime.UtcNow.AddDays(-2));
        using var active = TemporaryWorkspace.Create(_root, "editor-");
        Directory.SetLastWriteTimeUtc(active.DirectoryPath, DateTime.UtcNow.AddDays(-2));
        using var recent = TemporaryWorkspace.Create(_root, "editor-");
        var original = Path.Combine(_root, "original.bin"); File.WriteAllText(original, "original bytes");

        Assert.Equal(2, TemporaryWorkspaceMaintenance.Cleanup(_root, DateTime.UtcNow, TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(editor)); Assert.False(Directory.Exists(upscale));
        foreach (var retained in new[] { legacy, foreign, invalidName, active.DirectoryPath, recent.DirectoryPath })
            Assert.True(Directory.Exists(retained));
        Assert.Equal("original bytes", File.ReadAllText(original));
        Assert.Equal(0, TemporaryWorkspaceMaintenance.Cleanup(_root, DateTime.UtcNow, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void LeasePreventsAnotherOwnerAndDisposalRemovesOnlyItsOwnDirectory()
    {
        var unrelated = Directory.CreateDirectory(Path.Combine(_root, "user-data")).FullName;
        File.WriteAllText(Path.Combine(unrelated, "source.raw"), "keep");
        var workspace = TemporaryWorkspace.Create(_root, "editor-");
        Assert.Throws<IOException>(() => { using var attemptedLease = new FileStream(Path.Combine(workspace.DirectoryPath, TemporaryWorkspace.LeaseName),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
        workspace.Dispose(); workspace.Dispose();
        Assert.False(Directory.Exists(workspace.DirectoryPath));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(unrelated, "source.raw")));
    }

    [Fact]
    public void CanceledCleanupDoesNotRemoveCandidates()
    {
        var expired = Expired(_root, "editor-");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Equal(0, TemporaryWorkspaceMaintenance.Cleanup(_root, DateTime.UtcNow, cancellation.Token));
        Assert.True(Directory.Exists(expired));
    }

    [Fact]
    public void FailedSnapshotDeletionRetainsOwnershipForTheNextCleanup()
    {
        var workspace = TemporaryWorkspace.Create(_root, "editor-");
        var path = workspace.DirectoryPath;
        using (var locked = new FileStream(Path.Combine(path, "snapshot.bin"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            workspace.Dispose();
            // Windows denies deletion of the open snapshot. Unix may unlink it successfully.
            if (Directory.Exists(path)) Assert.True(File.Exists(Path.Combine(path, TemporaryWorkspace.LeaseName)));
            else Assert.False(OperatingSystem.IsWindows());
        }
        if (Directory.Exists(path))
        {
            Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
            Assert.Equal(1, TemporaryWorkspaceMaintenance.Cleanup(_root, DateTime.UtcNow, TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(path));
        }
    }
}
