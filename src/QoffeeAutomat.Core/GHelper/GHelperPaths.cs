using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>
/// The rules for the paths of G-Helper (PLAN.md S09, D-058, T728). A path comes from the settings, a running process or a startup task, and the
/// agent starts and writes nothing that does not pass here. The rules are those of Windows paths and do not depend on the platform that checks
/// them, so the settings are validated alike everywhere.
/// </summary>
public static class GHelperPaths
{
    /// <summary>The name of the configuration file of G-Helper.</summary>
    public const string ConfigFileName = "config.json";

    private const int MaxLength = 260;
    private const string ForbiddenCharacters = "<>:\"/|?*";

    /// <summary>Whether a path may be the program: an absolute path on a local drive whose file name is <see cref="GHelperNames.ExecutableName"/>.</summary>
    /// <param name="path">The path.</param>
    /// <returns>True when it may be started.</returns>
    public static bool IsValidExePath(string? path)
    {
        return IsLocalFilePath(path)
            && string.Equals(FileNameOf(path!), GHelperNames.ExecutableName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a path may be the configuration file: an absolute path on a local drive that ends in <c>.json</c>.</summary>
    /// <param name="path">The path.</param>
    /// <returns>True when it may be read and written.</returns>
    public static bool IsValidConfigPath(string? path)
    {
        return IsLocalFilePath(path) && FileNameOf(path!) is { Length: > 5 } name && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The configuration file next to the program, which G-Helper prefers when it exists.</summary>
    /// <param name="exePath">A valid path of the program.</param>
    /// <returns>The path of the file.</returns>
    public static string ConfigNextTo(string exePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(exePath);

        return exePath[..(exePath.LastIndexOf('\\') + 1)] + ConfigFileName;
    }

    private static string FileNameOf(string path)
    {
        return path[(path.LastIndexOf('\\') + 1)..];
    }

    private static bool IsLocalFilePath(string? path)
    {
        if (path is null
            || path.Length is < 4 or > MaxLength
            || !char.IsAsciiLetter(path[0])
            || path[1] != ':'
            || path[2] != '\\')
        {
            return false;
        }

        // Every part is a plain name: no traversal, no alternate data stream, no wildcard, nothing that Windows would trim.
        return path[3..].Split('\\').All(part => part.Length > 0
            && !part.EndsWith('.')
            && !part.EndsWith(' ')
            && !part.Any(character => char.IsControl(character) || ForbiddenCharacters.Contains(character)));
    }
}
