namespace SchAi.Core.Services;

public static class ProcessArtifacts
{
    /// <summary>Remove only known generated success markers, never an arbitrary directory.</summary>
    public static void Prepare(string directory, params string[] fileNames)
    {
        foreach (var name in fileNames)
        {
            if (Path.GetFileName(name) != name) throw new ArgumentException("产物名称必须是文件名。");
            var path = PathBoundary.RequireWithin(directory, Path.Combine(directory, name));
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
