using System.Text;

namespace LANCommander.GOG.Packaging;

/// <summary>
/// Renders strings taken out of an installer as PowerShell that means the same thing.
/// </summary>
/// <remarks>
/// Installer strings are arbitrary text that may carry quotes, dollar signs, and Inno Setup
/// constants such as <c>{app}</c>. Interpolating them into a double-quoted PowerShell string
/// would let a value execute; everything here goes into single-quoted literals instead, with
/// <c>{app}</c> spliced back in as the launcher's <c>$InstallDirectory</c> and the common folder
/// constants as the matching environment lookups.
/// </remarks>
public static class PowerShellText
{
    /// <summary>The variable the launcher hands a script the install directory in.</summary>
    public const string InstallDirectoryVariable = "$InstallDirectory";

    /// <summary>
    /// The Inno constants that mean the same thing outside the installer, and the PowerShell for
    /// each. Each expression is parenthesised so that it stays one argument to a cmdlet.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> WindowsFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["app"] = InstallDirectoryVariable,
        ["win"] = "$env:SystemRoot",
        ["sys"] = "([Environment]::SystemDirectory)",
        ["sd"] = "$env:SystemDrive",
        ["userdocs"] = "([Environment]::GetFolderPath('MyDocuments'))",
        ["mydocs"] = "([Environment]::GetFolderPath('MyDocuments'))",
        ["commondocs"] = "([Environment]::GetFolderPath('CommonDocuments'))",
        ["userappdata"] = "$env:APPDATA",
        ["localappdata"] = "$env:LOCALAPPDATA",
        ["commonappdata"] = "$env:ProgramData",
        ["userdesktop"] = "([Environment]::GetFolderPath('Desktop'))",
        ["usersavedgames"] = "(Join-Path $env:USERPROFILE 'Saved Games')",
    };

    /// <summary>The variable a Linux script holds the install directory in, as Wine sees it (<c>Z:\...</c>).</summary>
    public const string WineInstallDirectoryVariable = "$gogApp";

    /// <summary>
    /// The same folders as Wine sees them, for values written into a prefix's registry from
    /// Linux. Proton and umu name the prefix's user <c>steamuser</c>.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> WineFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["app"] = WineInstallDirectoryVariable,
        ["win"] = "'C:\\windows'",
        ["sys"] = "'C:\\windows\\system32'",
        ["sd"] = "'C:'",
        ["userdocs"] = "'C:\\users\\steamuser\\Documents'",
        ["mydocs"] = "'C:\\users\\steamuser\\Documents'",
        ["commondocs"] = "'C:\\users\\Public\\Documents'",
        ["userappdata"] = "'C:\\users\\steamuser\\AppData\\Roaming'",
        ["localappdata"] = "'C:\\users\\steamuser\\AppData\\Local'",
        ["commonappdata"] = "'C:\\ProgramData'",
        ["userdesktop"] = "'C:\\users\\steamuser\\Desktop'",
        ["usersavedgames"] = "'C:\\users\\steamuser\\Saved Games'",
    };

    /// <summary>Quotes a value as a PowerShell string literal that expands nothing.</summary>
    public static string Literal(string? value)
        => "'" + (value ?? string.Empty).Replace("'", "''") + "'";

    /// <summary>
    /// Renders an installer string as a PowerShell expression, substituting <c>{app}</c> with
    /// <see cref="InstallDirectoryVariable"/> and the common folder constants with their lookups.
    /// </summary>
    /// <param name="value">The installer string, with its constants unresolved.</param>
    /// <param name="unresolved">
    /// Receives the name of every other constant found, which stays in the output verbatim.
    /// </param>
    public static string Expression(string? value, ICollection<string> unresolved)
        => Expression(value, unresolved, WindowsFolders);

    /// <summary>
    /// The same as <see cref="Expression(string?, ICollection{string})"/>, with the constants
    /// rendered by <paramref name="folders"/>.
    /// </summary>
    public static string Expression(string? value, ICollection<string> unresolved, IReadOnlyDictionary<string, string> folders)
    {
        var parts = Split(value ?? string.Empty, unresolved, folders);

        if (parts.Count == 0)
            return "''";

        return string.Join(" + ", parts);
    }

    /// <summary>
    /// The same as <see cref="Expression"/>, parenthesised when it is compound so that it can be
    /// passed straight to a cmdlet parameter.
    /// </summary>
    public static string Argument(string? value, ICollection<string> unresolved)
    {
        var parts = Split(value ?? string.Empty, unresolved, WindowsFolders);

        return parts.Count switch
        {
            0 => "''",
            1 => parts[0],
            _ => "(" + string.Join(" + ", parts) + ")",
        };
    }

    /// <summary>
    /// Breaks an installer string into alternating literals and variable references.
    /// </summary>
    private static List<string> Split(string value, ICollection<string> unresolved, IReadOnlyDictionary<string, string> folders)
    {
        var parts = new List<string>();
        var literal = new StringBuilder();

        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != '{')
            {
                literal.Append(value[index]);

                continue;
            }

            // Inno writes a literal brace as "{{".
            if (index + 1 < value.Length && value[index + 1] == '{')
            {
                literal.Append('{');
                index++;

                continue;
            }

            var end = value.IndexOf('}', index);

            if (end < 0)
            {
                literal.Append(value[index]);

                continue;
            }

            var constant = value[(index + 1)..end];

            if (folders.TryGetValue(constant, out var folder))
            {
                if (literal.Length > 0)
                {
                    parts.Add(Literal(literal.ToString()));
                    literal.Clear();
                }

                parts.Add(folder);
            }
            else
            {
                // Anything else has no stand-in here. It stays as written so that a reader can
                // see what was meant, and the build reports it rather than guessing.
                unresolved.Add("{" + constant + "}");
                literal.Append(value[index..(end + 1)]);
            }

            index = end;
        }

        if (literal.Length > 0)
            parts.Add(Literal(literal.ToString()));

        return parts;
    }

    /// <summary>
    /// Converts a Win32 registry key path to the PowerShell provider path for the same key.
    /// </summary>
    /// <remarks>
    /// Copied from <c>LANCommander.Packager.Services.ScriptGeneratorService</c>, where it is
    /// private, so that this tool stays self-contained.
    /// </remarks>
    public static string RegistryPath(string keyPath)
    {
        if (keyPath.StartsWith("HKEY_LOCAL_MACHINE\\", StringComparison.OrdinalIgnoreCase))
            return "HKLM:\\" + keyPath["HKEY_LOCAL_MACHINE\\".Length..];

        if (keyPath.StartsWith("HKEY_CURRENT_USER\\", StringComparison.OrdinalIgnoreCase))
            return "HKCU:\\" + keyPath["HKEY_CURRENT_USER\\".Length..];

        if (keyPath.StartsWith("HKEY_CLASSES_ROOT\\", StringComparison.OrdinalIgnoreCase))
            return "HKCR:\\" + keyPath["HKEY_CLASSES_ROOT\\".Length..];

        if (keyPath.StartsWith("HKEY_USERS\\", StringComparison.OrdinalIgnoreCase))
            return "HKU:\\" + keyPath["HKEY_USERS\\".Length..];

        if (keyPath.StartsWith("HKEY_CURRENT_CONFIG\\", StringComparison.OrdinalIgnoreCase))
            return "HKCC:\\" + keyPath["HKEY_CURRENT_CONFIG\\".Length..];

        if (keyPath.StartsWith("HKLM\\", StringComparison.OrdinalIgnoreCase))
            return "HKLM:\\" + keyPath["HKLM\\".Length..];

        if (keyPath.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase))
            return "HKCU:\\" + keyPath["HKCU\\".Length..];

        return keyPath;
    }
}
