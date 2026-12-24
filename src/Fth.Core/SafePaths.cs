namespace Fth.Core;

public static class SafePaths
{
    public static string ResolveRoot(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(full))
            throw new CoreException(ErrorCode.PATH_INVALID, path);
        RejectLinks(full);
        return full;
    }

    public static string ResolveIdentity(string path)
    {
        var full = ResolveRoot(path);
        // Resolve each component to its actual disk name, preserving distinct Case/case directories.
        // The same disk entry has one identity regardless of caller casing.
        var prefix = Path.GetPathRoot(full)!;
        var current = OperatingSystem.IsWindows() ? prefix.ToUpperInvariant() : prefix;
        foreach (var part in full[prefix.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var names = Directory.EnumerateDirectories(current).Select(Path.GetFileName).ToArray();
            var exact = names.FirstOrDefault(count => string.Equals(count, part, StringComparison.Ordinal));
            if (exact is not null)
            {
                current = Path.Combine(current, exact);
                continue;
            }

            var matches = names.Where(count => string.Equals(count, part, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1)
                throw new CoreException(ErrorCode.PATH_INVALID, path);
            current = Path.Combine(current, matches[0]!);
        }

        return current;
    }

    public static string ResolveSourcePath(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') || relative.Contains('\0'))
            throw new CoreException(ErrorCode.PATH_INVALID, relative);
        var parts = relative.Replace('\\', '/').Split('/');
        foreach (var part in parts)
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.Equals(".git",
                StringComparison.OrdinalIgnoreCase) || part.Equals("Source_Archive", StringComparison.OrdinalIgnoreCase))
                throw new CoreException(ErrorCode.PATH_INVALID, relative);
        if (!new[]{ ".md", ".yaml", ".yml", ".json", ".txt" }.Contains(Path.GetExtension(parts[^1]).ToLowerInvariant()))
            throw new CoreException(ErrorCode.PATH_INVALID, relative);
        var full = Path.Combine(ResolveRoot(root), Path.Combine(parts));
        RejectLinks(full);
        return full;
    }

    internal static void RejectLinks(string full)
    {
        var current = Path.GetPathRoot(full)!;
        foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new CoreException(ErrorCode.PATH_LINK, current);
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    internal static (byte[] Bytes, string Text) Read(string root, string relative)
    {
        try
        {
            var path = ResolveSourcePath(root, relative);
            var bytes = File.ReadAllBytes(path);
            RejectLinks(path);
            var text = Codec.Utf8.GetString(bytes);
            if (text.StartsWith('\uFEFF'))
                text = text[1..];
            if (text.Contains('\0'))
                throw new CoreException(ErrorCode.SOURCE_UNAVAILABLE, relative);
            return (bytes, text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            throw new CoreException(ErrorCode.SOURCE_UNAVAILABLE, relative);
        }
    }
}
