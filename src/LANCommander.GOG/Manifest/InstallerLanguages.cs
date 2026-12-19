namespace LANCommander.GOG.Manifest;

/// <summary>
/// Picks which of an installer's languages to install.
/// </summary>
/// <remarks>
/// <para>
/// A GOG installer that carries several languages stores each language's files at the same
/// path, guarded by a <c>Languages:</c> condition. Extracting all of them writes every
/// language's copy over the one before, so the game ends up in whichever language came last.
/// Choosing one language and keeping only the files that apply to it is what the installer
/// itself does.
/// </para>
/// <para>
/// The matching rules are the same as LCX Packer's (<c>InstallerLanguages.Choose</c>): an exact
/// id, an id that starts with the code (<c>en-US</c>, <c>en_GB</c>), then the language's name in
/// English or in the language itself; failing that, English; failing that, nothing is filtered.
/// </para>
/// </remarks>
public static class InstallerLanguages
{
    /// <summary>GOG's own codes that are not the ISO ones installers use.</summary>
    private static readonly Dictionary<string, string[]> GogCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["br"] = ["pt-BR", "pt_BR", "brazilian", "brazilianportuguese", "portuguese (brazil)", "português (brasil)"],
        ["cz"] = ["cs"],
        ["jp"] = ["ja"],
        ["cn"] = ["zh"],
        ["gk"] = ["el"],
        ["sb"] = ["sr"],
    };

    /// <summary>A code's names in English and in the language itself.</summary>
    private static readonly Dictionary<string, string[]> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = ["english"], ["sv"] = ["swedish", "svenska"], ["de"] = ["german", "deutsch"],
        ["fr"] = ["french", "français", "francais"], ["es"] = ["spanish", "español", "espanol"],
        ["it"] = ["italian", "italiano"], ["pl"] = ["polish", "polski"], ["ru"] = ["russian", "русский"],
        ["pt"] = ["portuguese", "português", "portugues"], ["nl"] = ["dutch", "nederlands"],
        ["da"] = ["danish", "dansk"], ["no"] = ["norwegian", "norsk"], ["fi"] = ["finnish", "suomi"],
        ["cs"] = ["czech", "čeština", "cestina"], ["hu"] = ["hungarian", "magyar"], ["ja"] = ["japanese", "日本語"],
        ["zh"] = ["chinese", "中文"], ["ko"] = ["korean", "한국어"], ["tr"] = ["turkish", "türkçe", "turkce"],
        ["uk"] = ["ukrainian", "українська"], ["el"] = ["greek", "ελληνικά"], ["ro"] = ["romanian", "română"],
        ["sr"] = ["serbian", "srpski"], ["ar"] = ["arabic", "العربية"],
    };

    /// <summary>
    /// The language to install: <paramref name="wanted"/>, else English, else
    /// <see langword="null"/>. Also <see langword="null"/> when the installer offers one language
    /// or none, as there is nothing to choose.
    /// </summary>
    /// <param name="languages">The installer's languages.</param>
    /// <param name="wanted">A code (<c>en</c>, GOG's <c>br</c>), an id (<c>de-DE</c>) or a name (<c>German</c>).</param>
    public static LanguageEntry? Choose(IReadOnlyList<LanguageEntry> languages, string? wanted)
    {
        if (languages.Count < 2)
            return null;

        return Find(languages, wanted) ?? Find(languages, "en");
    }

    /// <summary>
    /// The language matching <paramref name="wanted"/>, without falling back to English, or
    /// <see langword="null"/> when the installer does not offer it.
    /// </summary>
    public static LanguageEntry? Match(IReadOnlyList<LanguageEntry> languages, string? wanted)
        => Find(languages, wanted);

    private static LanguageEntry? Find(IReadOnlyList<LanguageEntry> languages, string? wanted, int depth = 0)
    {
        if (string.IsNullOrWhiteSpace(wanted) || depth > 3)
            return null;

        wanted = wanted.Trim();

        // GOG's codes first, as "cz" or "jp" mean nothing to an installer.
        if (GogCodes.TryGetValue(wanted, out var aliases))
        {
            foreach (var alias in aliases)
                if (Find(languages, alias, depth + 1) is { } found)
                    return found;

            return null;
        }

        // Exact id (en, en-US, english), then an id that starts with the code (en-US, en_GB)
        foreach (var language in languages)
            if (language.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                return language;

        foreach (var language in languages)
            if (language.Name.StartsWith(wanted + "-", StringComparison.OrdinalIgnoreCase)
                || language.Name.StartsWith(wanted + "_", StringComparison.OrdinalIgnoreCase))
                return language;

        // Names: the code's names in English and in the language itself, or what was written
        var code = Names.ContainsKey(wanted)
            ? wanted
            : Names.FirstOrDefault(pair => pair.Value.Contains(wanted, StringComparer.OrdinalIgnoreCase)).Key;

        if (code is not null && !wanted.Equals(code, StringComparison.OrdinalIgnoreCase))
            return Find(languages, code, depth + 1);

        var names = code is not null ? Names[code] : [wanted];

        foreach (var language in languages)
            if (names.Any(name => language.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                  || language.DisplayName.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
                return language;

        return null;
    }

    /// <summary>True when an entry guarded by <paramref name="condition"/> belongs to <paramref name="language"/>.</summary>
    /// <param name="condition">The entry's <see cref="EntryConditions.Languages"/>.</param>
    /// <param name="language">The chosen language, or <see langword="null"/> for every entry.</param>
    public static bool Applies(string? condition, LanguageEntry? language)
        => language is null || Inno.InnoExpression.Matches(condition, language.Name);

    /// <summary>How a language reads in a report, e.g. <c>English (en-US)</c>.</summary>
    public static string Describe(LanguageEntry language)
        => string.IsNullOrWhiteSpace(language.DisplayName) || language.DisplayName.Equals(language.Name, StringComparison.OrdinalIgnoreCase)
            ? language.Name
            : $"{language.DisplayName} ({language.Name})";
}
