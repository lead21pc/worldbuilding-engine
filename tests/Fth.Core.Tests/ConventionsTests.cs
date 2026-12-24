namespace Fth.Core.Tests;

internal static class ConventionsTests
{
    internal static void Register(Action<string, string, Action> add)
    {
        add("conventions", "source_is_ascii_except_localized_files", () =>
        {
            var root = FindApplicationRoot();
            var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(path => !Path.GetRelativePath(root,
                path).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));
            foreach (var path in files)
            {
                Assert.IsTrue(Path.GetRelativePath(root, path).All(character => character <= 127), path);
                if (Path.GetRelativePath(root, path).StartsWith("src" + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal) && Path.GetExtension(path) == ".cs"
                        && Path.GetFileName(path) is not ("UserText.cs" or "CanonCue.cs"))
                    Assert.IsTrue(File.ReadAllBytes(path).All(value => value <= 127), path);
            }
        });
        add("conventions", "control_files_follow_the_format", ControlFiles.Check);
    }

    internal static string FindApplicationRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "Fth.Core", "Fth.Core.csproj")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new Exception("Cannot locate the application root.");
    }
}
