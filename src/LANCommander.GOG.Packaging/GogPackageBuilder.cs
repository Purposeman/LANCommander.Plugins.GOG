using LANCommander.GOG.Gog;
using LANCommander.GOG.Script;
using Microsoft.Extensions.Logging;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.GOG.Packaging;

/// <summary>The part of building a package that is under way.</summary>
public enum GogPackageStage
{
    /// <summary>Producing the finished game tree from the installer.</summary>
    Extracting,

    /// <summary>Writing the game tree, scripts and manifest into the package.</summary>
    Packaging,
}

/// <summary>How far building a package has got.</summary>
public readonly record struct GogPackageProgress(GogPackageStage Stage, GameTreeProgress Progress);

/// <summary>What to build, and how.</summary>
public sealed record GogPackageOptions
{
    /// <summary>
    /// Check every extracted file against the checksum the installer records for it. On by default.
    /// </summary>
    public bool VerifyChecksums { get; init; } = true;

    /// <summary>
    /// Carry the registry, INI, and file changes the installer's compiled script makes into the
    /// install script. On by default.
    /// </summary>
    public bool IncludeScript { get; init; } = true;

    /// <summary>
    /// The id to give the game record, so that importing the package updates a game imported
    /// before rather than adding another.
    /// </summary>
    public Guid? GameId { get; init; }

    /// <summary>
    /// The language to install from an installer that carries several: a GOG code (<c>en</c>,
    /// <c>de</c>, <c>br</c>), an installer language id or a name. English when the installer
    /// does not offer it. Null means English.
    /// </summary>
    public string? Language { get; init; }

    /// <summary>
    /// The server platform the game is for, matched by name; the server adds one it lacks.
    /// LANCommander's metadata calls Windows <c>PC (Microsoft Windows)</c>.
    /// </summary>
    public string Platform { get; init; } = GameManifestMapper.DefaultPlatform;

    /// <summary>
    /// A Runtime Pack is linked: the runtime installers GOG ships under <c>__redist</c> are left out
    /// of the archive, as it installs them.
    /// </summary>
    public bool RuntimePackLinked { get; init; }

    /// <summary>The name the import report gets as a file at the root of the game's folder.</summary>
    public const string DefaultReportFileName = "GOG-import.txt";

    /// <summary>The import report as a file at the root of the game's folder, under this name; null leaves it out.</summary>
    public string? ReportFileName { get; init; } = DefaultReportFileName;

    /// <summary>The import report goes into the game's notes. When false, the notes are <see cref="Notes"/>.</summary>
    public bool ReportInNotes { get; init; }

    /// <summary>
    /// The game's notes when the report does not go there: on an update, the notes it already
    /// has, since importing writes every field of the game.
    /// </summary>
    public string? Notes { get; init; }

    /// <summary>
    /// What the package is: a game, or an addon such as an expansion for <see cref="BaseGameId"/>.
    /// </summary>
    public LANCommander.SDK.Enums.GameType Type { get; init; } = LANCommander.SDK.Enums.GameType.MainGame;

    /// <summary>The game an addon belongs to; its files install into that game's folder.</summary>
    public Guid? BaseGameId { get; init; }

    /// <summary>Title to fall back on when the installer names none.</summary>
    public string? FallbackTitle { get; init; }

    /// <summary>GOG product id to record when the installer does not carry one.</summary>
    public string? FallbackProductId { get; init; }

    /// <summary>Recorded as the creator of every record in the package.</summary>
    public string Author { get; init; } = LcxWriterService.DefaultAuthor;

    /// <summary>
    /// Redistributables already on the server to link the game to. The server matches each by id,
    /// or failing that by name, and skips any it does not have.
    /// </summary>
    public IReadOnlyList<GogRedistributableLink> Redistributables { get; init; } = [];
}

/// <summary>A redistributable on the server for the game to be linked to.</summary>
/// <param name="Id">The redistributable's id on the server.</param>
/// <param name="Name">Its name, which the server falls back on when the id is not found.</param>
public sealed record GogRedistributableLink(Guid Id, string Name);

/// <summary>What building a package produced.</summary>
/// <param name="OutputPath">Where the package was written.</param>
/// <param name="Game">The manifest the package carries.</param>
/// <param name="Tree">What producing the game tree wrote.</param>
/// <param name="Warnings">Things worth a look before the package is relied on.</param>
/// <param name="Report">What the import did, as written to the report file or the notes.</param>
public sealed record GogPackageResult(
    string OutputPath,
    Sdk.Game Game,
    GameTreeResult Tree,
    IReadOnlyList<string> Warnings,
    string Report = "");

/// <summary>
/// Turns a GOG installer into an <c>.lcx</c> package: extracts the finished game tree, maps the
/// installer's metadata onto a game manifest, composes the install and uninstall scripts, and
/// writes the lot out.
/// </summary>
public static class GogPackageBuilder
{
    /// <summary>
    /// Builds a package from the installer at <paramref name="installerPath"/>.
    /// </summary>
    /// <param name="installerPath">The installer executable. Its <c>-N.bin</c> slices must sit beside it.</param>
    /// <param name="treeDirectory">Scratch directory the game tree is extracted into.</param>
    /// <param name="outputPath">Where to write the package.</param>
    /// <param name="options">What to build, and how.</param>
    /// <param name="logger">Receives what the build finds along the way.</param>
    /// <param name="progress">Receives how far the build has got.</param>
    /// <param name="cancellationToken">Cancels the build.</param>
    /// <exception cref="GogInstallerException">The installer could not be read.</exception>
    public static async Task<GogPackageResult> BuildAsync(
        string installerPath,
        string treeDirectory,
        string outputPath,
        GogPackageOptions options,
        ILogger logger,
        IProgress<GogPackageProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var installer = GogInstaller.Open(installerPath);

        var manifest = installer.Manifest;
        var installerFileName = Path.GetFileName(installer.Path);

        logger.LogInformation(
            "Opened {Installer}: {AppName} {Version} (Inno Setup {InnoVersion})",
            installerFileName, manifest.AppName, manifest.AppVersion, manifest.InnoVersion);

        var tree = await GameTreeExtractor.ExtractAsync(
            installer,
            treeDirectory,
            options.VerifyChecksums,
            options.Language,
            logger,
            Relay(progress, GogPackageStage.Extracting),
            cancellationToken);

        var info = await LoadGameInfoAsync(installer, treeDirectory, logger, cancellationToken);
        var script = options.IncludeScript ? LoadScript(installer, logger) : null;

        // Files the installer places outside the game's folder, for the scripts to put back
        var external = await ExternalFiles.ExtractAsync(
            installer, treeDirectory, options.VerifyChecksums, tree.Language, logger, cancellationToken);

        // GOG's runtime installers, which a Runtime Pack covers
        var redist = options.RuntimePackLinked ? RemoveRedist(treeDirectory, logger) : (0, 0L);

        var game = GameManifestMapper.Map(manifest, info, installerFileName, options.Platform);

        ApplyOptions(game, options);

        var effects = script is null ? ScriptEffects.None : ScriptEffectExtractor.Extract(script.Unit);
        var scripts = new List<ComposedScript>(InstallScriptComposer.ComposeAll(manifest, effects, installerFileName, external));

        if (UninstallScriptComposer.Compose(manifest, installerFileName) is { } uninstall)
            scripts.Add(uninstall with { Name = "Uninstall (Windows)" });

        var warnings = scripts.SelectMany(composed => composed.Warnings).Distinct().ToList();

        // A different language than asked for is worth knowing before anyone plays it.
        if (tree.LanguageFellBack && tree.LanguageNote is { } languageNote)
            warnings.Insert(0, languageNote);

        if (external.Unsupported.Count > 0)
            warnings.Add($"Files the installer places under {string.Join(", ", external.Unsupported)} were left out; there is nowhere for them outside the installer.");

        var report = ImportReport.Write(manifest, installerFileName, game, tree, external, redist, scripts, options);

        if (options.ReportInNotes)
            game.Notes = report;
        else
            game.Notes = options.Notes!;

        if (!string.IsNullOrWhiteSpace(options.ReportFileName))
            await File.WriteAllTextAsync(
                Path.Combine(treeDirectory, ReportEntryName(options.ReportFileName, treeDirectory)),
                report.ReplaceLineEndings("\r\n"),
                cancellationToken);

        await LcxWriterService.WriteAsync(
            outputPath,
            game,
            treeDirectory,
            scripts,
            logger,
            Relay(progress, GogPackageStage.Packaging),
            options.Author,
            cancellationToken);

        logger.LogInformation(
            "Wrote {Output}: {Files} files, {Megabytes:N0} MB, {Actions} action(s), {Scripts} script(s)",
            outputPath,
            tree.FilesWritten,
            tree.BytesWritten / 1_000_000d,
            game.Actions.Count,
            scripts.Count);

        return new GogPackageResult(outputPath, game, tree, warnings, report);
    }

    /// <summary>
    /// Removes GOG's <c>__redist</c> folder from the tree: DirectX, Visual C++ and the like, which
    /// a Runtime Pack installs. Returns how many files and bytes it held.
    /// </summary>
    private static (int Files, long Bytes) RemoveRedist(string treeDirectory, ILogger logger)
    {
        var folders = Directory.EnumerateDirectories(treeDirectory)
            .Where(directory => string.Equals(Path.GetFileName(directory), "__redist", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var files = 0;
        var bytes = 0L;

        foreach (var folder in folders)
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                files++;
                bytes += file.Length;
            }

            Directory.Delete(folder, recursive: true);
        }

        if (files > 0)
            logger.LogInformation("Left out __redist: {Files} file(s), {Megabytes:N0} MB, covered by the Runtime Pack", files, bytes / 1_000_000d);

        return (files, bytes);
    }

    /// <summary>The report's name in the tree; one the game itself uses gets a suffix.</summary>
    internal static string ReportEntryName(string name, string treeDirectory)
    {
        var taken = Directory.EnumerateFileSystemEntries(treeDirectory)
            .Select(Path.GetFileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!taken.Contains(name))
            return name;

        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);

        for (var n = 2; ; n++)
            if (!taken.Contains($"{stem} ({n}){extension}"))
                return $"{stem} ({n}){extension}";
    }

    private static void ApplyOptions(Sdk.Game game, GogPackageOptions options)
    {
        if (options.GameId is { } id && id != Guid.Empty)
            game.Id = id;

        if (string.IsNullOrWhiteSpace(game.Title) && !string.IsNullOrWhiteSpace(options.FallbackTitle))
        {
            game.Title = options.FallbackTitle.Trim();
            game.SortTitle = GameManifestMapper.ToSortTitle(game.Title);

            if (string.IsNullOrWhiteSpace(game.DirectoryName))
                game.DirectoryName = InstallerNames.PlainName(null, game.Title);
        }

        var hasProductId = game.ExternalIds.Any(external =>
            string.Equals(external.Provider, GameManifestMapper.ExternalIdProvider, StringComparison.OrdinalIgnoreCase));

        if (!hasProductId && !string.IsNullOrWhiteSpace(options.FallbackProductId))
            game.ExternalIds.Add(new Sdk.GameExternalId
            {
                Provider = GameManifestMapper.ExternalIdProvider,
                ExternalId = options.FallbackProductId,
            });

        foreach (var redistributable in options.Redistributables)
            game.Redistributables.Add(new Sdk.Redistributable { Id = redistributable.Id, Name = redistributable.Name });

        ApplyAddon(game, options);
    }

    /// <summary>
    /// Makes the game an addon of <see cref="GogPackageOptions.BaseGameId"/> when it is one: its
    /// files go into the base game's folder, and it is started through the base game, so it has
    /// no actions of its own.
    /// </summary>
    internal static void ApplyAddon(Sdk.Game game, GogPackageOptions options)
    {
        if (options.Type == LANCommander.SDK.Enums.GameType.MainGame || options.BaseGameId is not { } baseGameId || baseGameId == Guid.Empty)
            return;

        game.Type = options.Type;
        game.BaseGameId = baseGameId;
        game.InstallTo = LANCommander.SDK.Enums.GameInstallLocation.BaseGameDirectory;
        game.Actions.Clear();
    }

    /// <summary>
    /// Reads GOG's own metadata, which describes the game and how to launch it.
    /// </summary>
    /// <remarks>
    /// It is usually a named file in the payload. A content-addressed installer stores it as a
    /// hash-named blob like everything else, so there it is only recognisable once the tree has
    /// been assembled - which is why the extracted tree is the second place to look.
    /// </remarks>
    private static async Task<GogGameInfo?> LoadGameInfoAsync(
        GogInstaller installer,
        string treeDirectory,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var scripts = await installer.LoadPayloadScriptsAsync(cancellationToken);

        var entry = scripts.PayloadScripts
            .FirstOrDefault(script => script.FileName.EndsWith(".info", StringComparison.OrdinalIgnoreCase));

        if (entry is not null)
            return Parse(entry.Content, entry.FileName, logger);

        var assembled = Directory
            .EnumerateFiles(treeDirectory, "goggame-*.info", SearchOption.AllDirectories)
            .FirstOrDefault();

        if (assembled is null)
        {
            logger.LogInformation(
                "Found no GOG metadata; play actions will come from the installer's shortcuts.");

            return null;
        }

        return Parse(await File.ReadAllBytesAsync(assembled, cancellationToken), Path.GetFileName(assembled), logger);
    }

    private static GogGameInfo? Parse(ReadOnlySpan<byte> content, string fileName, ILogger logger)
    {
        var info = GogGameInfo.Parse(content);

        if (info is null)
            logger.LogWarning("{FileName} is not valid JSON and was ignored.", fileName);

        return info;
    }

    /// <summary>
    /// Decodes the installer's compiled script, unless it has none or it is in a form the
    /// decompiler does not recognise.
    /// </summary>
    private static DecompiledScript? LoadScript(GogInstaller installer, ILogger logger)
    {
        if (!installer.Manifest.Scripts.HasCompiledCode)
        {
            logger.LogInformation("The installer carries no compiled script.");

            return null;
        }

        if (!installer.Manifest.Scripts.CompiledCodeIsRecognised)
        {
            logger.LogWarning(
                "The installer's script is in an unfamiliar form and was left out of the package.");

            return null;
        }

        return installer.DecompileScript();
    }

    private static IProgress<GameTreeProgress>? Relay(IProgress<GogPackageProgress>? progress, GogPackageStage stage)
        => progress is null
            ? null
            : new SynchronousProgress<GameTreeProgress>(update => progress.Report(new GogPackageProgress(stage, update)));
}
