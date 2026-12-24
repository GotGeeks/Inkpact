namespace Inkpact.Api.Tests.Testing;

/// <summary>The files of the repository, for tests that compare what is written there with the code.</summary>
internal static class RepositoryFiles
{
    public static readonly string Root = Find();

    public static string Read(string path) => File.ReadAllText(PathOf(path)).ReplaceLineEndings("\n");

    public static string PathOf(string path) => Path.Combine([Root, .. path.Split('/')]);

    /// <summary>Every file below a folder with this extension, without what a build leaves; paths from the root, with slashes.</summary>
    public static IReadOnlyList<string> Below(string folder, string pattern) =>
    [
        .. Directory.EnumerateFiles(PathOf(folder), pattern, SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(Root, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(file => !file.Split('/').Any(part => part is "bin" or "obj" or "node_modules"))
            .Order(StringComparer.Ordinal),
    ];

    private static string Find()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "pnpm-workspace.yaml")) && Directory.Exists(Path.Combine(directory.FullName, "server")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository was not found above the test assembly");
    }
}
