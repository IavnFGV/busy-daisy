using System.Reflection;
using System.Text.RegularExpressions;

namespace AppSupport;

/// <summary>Who this application is. The only thing a new application has to fill in.</summary>
/// <param name="Id">Name registered in Report Hub.</param>
/// <param name="Repo">GitHub "owner/name" with the releases.</param>
/// <param name="Asset">Beginning of the release file name, before the version.</param>
/// <param name="DataFolder">Where the journal and the installation number live.</param>
public sealed record AppInfo(string Id, string Repo, string Asset, string DataFolder, BuildVersion Version, string? Commit)
{
    /// <summary>Reads what CI wrote into the program. A build made by hand has number 0.</summary>
    public static AppInfo From(Assembly assembly, string id, string repo, string asset, string dataFolder)
    {
        var text = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var match = Regex.Match(text, @"^(\d+)\.(\d+)\.(\d+)(?:-build\.(\d+))?(?:\+([0-9a-f]{40}))?");
        var version = match.Success
            ? new BuildVersion(Number(1), Number(2), Number(3), match.Groups[4].Success ? Number(4) : 0)
            : new BuildVersion(0, 0, 0, 0);
        return new AppInfo(id, repo, asset, dataFolder, version, match.Groups[5].Success ? match.Groups[5].Value : null);
        int Number(int group) => int.Parse(match.Groups[group].Value);
    }
}

/// <summary>Product version and build number, as in the tag v0.1.0-build.0007.</summary>
public sealed partial record BuildVersion(int Major, int Minor, int Patch, int Build) : IComparable<BuildVersion>
{
    public string Product => $"{Major}.{Minor}.{Patch}";
    public string Tag => $"v{Product}-build.{Build:0000}";
    public bool Released => Build > 0;

    public static BuildVersion? Parse(string? tag)
    {
        if (tag is not { Length: < 60 } || TagPattern().Match(tag) is not { Success: true } match) return null;
        var numbers = new int[4];
        for (var i = 0; i < 4; i++)
            if (!int.TryParse(match.Groups[i + 1].Value, out numbers[i])) return null;
        var version = new BuildVersion(numbers[0], numbers[1], numbers[2], numbers[3]);
        return version.Released && version.Tag == tag ? version : null; // Links are built from the version.
    }

    public int CompareTo(BuildVersion? other) => other is null ? 1
        : (Major, Minor, Patch, Build).CompareTo((other.Major, other.Minor, other.Patch, other.Build));

    [GeneratedRegex(@"^v([0-9]+)\.([0-9]+)\.([0-9]+)-build\.([0-9]{4,})\z")]
    private static partial Regex TagPattern();
}
