using System.Reflection;
using System.Text.RegularExpressions;

namespace Aria2Fast.Web.Infrastructure;

/// <summary>
/// A release version taken from a tag such as <c>v1.2.3</c> or <c>1.2.3-beta.1</c>. Release builds embed their tag as the
/// informational version (the SDK may append <c>+commit</c>); local builds report <c>0.0.0-dev</c>.
/// </summary>
public sealed partial record AppVersion(Version Number, string Label, string Text)
{
    // Declared before Current: static initializers run in source order.
    public static AppVersion Development { get; } = new(new Version(0, 0, 0), "dev", "0.0.0-dev");

    public static AppVersion Current { get; } = Parse(
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion) ?? Development;

    public bool IsPrerelease => Label.Length > 0;
    public bool IsDevelopment => Number == Development.Number;
    /// <summary>The version as shown to users, e.g. <c>v1.2.3</c>.</summary>
    public string Display => IsDevelopment ? "开发版" : "v" + Text;

    public static AppVersion? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var match = Tag().Match(value.Trim());
        if (!match.Success) return null;
        var parts = new[] { match.Groups[1], match.Groups[2], match.Groups[3] }.Select(g => g.Success ? int.Parse(g.Value) : 0).ToArray();
        var label = match.Groups[4].Success ? match.Groups[4].Value : "";
        var number = new Version(parts[0], parts[1], parts[2]);
        return new(number, label, number.ToString(3) + (label.Length > 0 ? "-" + label : ""));
    }

    /// <summary>A release is newer when its number is higher, or equal with this build a prerelease and it a final release.</summary>
    public bool IsOlderThan(AppVersion other) =>
        Number.CompareTo(other.Number) is var order && (order < 0 || order == 0 && IsPrerelease && !other.IsPrerelease);

    [GeneratedRegex(@"^v?(\d{1,9})(?:\.(\d{1,9}))?(?:\.(\d{1,9}))?(?:-([0-9A-Za-z.-]+))?(?:\+.*)?$")]
    private static partial Regex Tag();
}
