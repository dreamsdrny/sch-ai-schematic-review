namespace SchAi.Core.Services;

public static class PathBoundary
{
    public static string RequireWithin(string root, string path)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.GetFullPath(path);
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            !full.Equals(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("路径越出允许的目录: " + path);
        // Reject existing junctions/symlinks between the trusted root and target.
        for (var current = full; !current.Equals(root, StringComparison.OrdinalIgnoreCase); current = Path.GetDirectoryName(current)!)
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("工作区路径不能经过符号链接或目录联接: " + current);
        }
        return full;
    }
}
