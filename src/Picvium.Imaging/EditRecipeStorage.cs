using Picvium.Core.Editing;

namespace Picvium.Imaging;

public static class EditRecipeStorage
{
    public static Task<EditRecipe> LoadAsync(string path, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        using var input = File.OpenRead(path);
        if (input.Length > EditRecipe.MaximumBytes) throw new IOException("Recipe exceeds one MiB.");
        var bytes = new byte[checked((int)input.Length)]; input.ReadExactly(bytes);
        token.ThrowIfCancellationRequested(); return EditRecipe.Parse(bytes);
    }, token);
    public static Task SaveAsync(string path, EditRecipe recipe, bool overwrite, CancellationToken token) => Task.Run(() =>
    {
        var bytes = recipe.Serialize();
        if (bytes.Length > EditRecipe.MaximumBytes) throw new IOException("Recipe exceeds one MiB.");
        var target = Path.GetFullPath(path); var temporary = Path.Combine(Path.GetDirectoryName(target)!, $".picvium-{Guid.NewGuid():N}.tmp");
        try
        {
            token.ThrowIfCancellationRequested();
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(bytes); output.Flush(true); }
            token.ThrowIfCancellationRequested(); File.Move(temporary, target, overwrite);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("Recipe temporary cleanup failed."); }
        }
    }, token);
}
