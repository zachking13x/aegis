using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Aegis.Core.Tools;

/// <summary>
/// Resolves "the one pinned to my taskbar" at launch time, so re-pinning a different build (Store vs dev) is
/// followed without a code change. Classic apps pin as .lnk files in User Pinned\TaskBar; Store/MSIX apps pin
/// only inside the Taskband "Favorites" blob, which holds the package family name but NOT the app id — that
/// comes from the installed package's AppxManifest.xml.
/// </summary>
public static class TaskbarPins
{
    private const string TaskbandKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
    private const string PackagesKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    /// <summary>What to launch for the pinned app matching <paramref name="hint"/>: an AUMID (packaged) or a .lnk
    /// path (classic), or null when nothing matching is pinned. Read fresh every call — no caching.</summary>
    public static (string Spec, bool IsUwp)? Find(string hint)
    {
        var key = Squash(hint);

        var pinDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        if (Directory.Exists(pinDir))
            foreach (var lnk in Directory.EnumerateFiles(pinDir, "*.lnk"))
                if (Squash(Path.GetFileNameWithoutExtension(lnk)).Contains(key, StringComparison.Ordinal))
                    return (lnk, false);

        using var band = Registry.CurrentUser.OpenSubKey(TaskbandKey);
        if (band?.GetValue("Favorites") is not byte[] blob) return null;
        foreach (var family in FamilyNames(Encoding.Unicode.GetString(blob), key))
            if (AppId(family) is { } id) return ($"{family}!{id}", true);
        return null;
    }

    // Family name = "<name>_<13-char publisher id>" (no version; package names can't contain '_'). The blob also
    // carries full names ("<name>_1.0.28.0_neutral__<pub>"), which the regex skips — those go stale after an update.
    internal static IEnumerable<string> FamilyNames(string decodedBlob, string squashedHint) =>
        Regex.Matches(decodedBlob, @"(?<![\w.\-])[A-Za-z0-9.\-]+_[a-z0-9]{13}(?![\w.\-])")
            .Select(m => m.Value)
            .Where(f => Squash(f[..f.LastIndexOf('_')]).Contains(squashedHint, StringComparison.Ordinal))
            .Distinct();

    // The pin survives updates, so look up whichever version of that family is installed now.
    private static string? AppId(string family)
    {
        var (name, publisher) = (family[..family.LastIndexOf('_')], family[(family.LastIndexOf('_') + 1)..]);
        using var packages = Registry.CurrentUser.OpenSubKey(PackagesKey);
        if (packages is null) return null;
        foreach (var full in packages.GetSubKeyNames())
        {
            if (!full.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase) ||
                !full.EndsWith("_" + publisher, StringComparison.OrdinalIgnoreCase)) continue;
            using var pkg = packages.OpenSubKey(full);
            if (pkg?.GetValue("PackageRootFolder") is not string root) continue;
            var manifest = Path.Combine(root, "AppxManifest.xml");
            if (File.Exists(manifest) && ManifestAppId(File.ReadAllText(manifest)) is { } id) return id;
        }
        return null;
    }

    internal static string? ManifestAppId(string xml) =>
        Regex.Match(xml, @"<Application\s[^>]*\bId=""(?<id>[^""]+)""") is { Success: true } m ? m.Groups["id"].Value : null;

    internal static string Squash(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
