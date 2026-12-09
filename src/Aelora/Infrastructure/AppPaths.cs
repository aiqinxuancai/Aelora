namespace Aelora.Infrastructure;

public sealed record AppPaths
{
    public string? ContentRoot { get; }
    public string DataDirectory { get; private init; }
    public string BundledAria2 { get; }
    public bool IsMacBundle { get; }

    public AppPaths()
    {
        var executableDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        if (OperatingSystem.IsMacOS() && executableDirectory.Name == "MacOS"
            && executableDirectory.Parent is { Name: "Contents" } contents
            && contents.Parent?.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) == true)
        {
            IsMacBundle = true;
            ContentRoot = Path.Combine(contents.FullName, "Resources");
            BundledAria2 = Path.Combine(contents.FullName, "Helpers", "aria2c");
            var support = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support");
            DataDirectory = ResolveMacBundleDataDirectory(Path.Combine(support, "Aelora"), Path.Combine(support, "Aria2Fast.Web"));
            return;
        }

        var baseDirectory = executableDirectory.FullName;
        ContentRoot = Directory.Exists(Path.Combine(baseDirectory, "wwwroot")) ? baseDirectory : null;
        BundledAria2 = Path.Combine(baseDirectory, "aria2", OperatingSystem.IsWindows() ? "aria2c.exe" : "aria2c");
        DataDirectory = Path.Combine(baseDirectory, "data");
    }

    public AppPaths WithDataDirectory(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? this : this with { DataDirectory = Path.GetFullPath(configured) };

    public static string ResolveMacBundleDataDirectory(string preferred, string legacy) =>
        !Directory.Exists(preferred) && Directory.Exists(legacy) ? legacy : preferred;
}
