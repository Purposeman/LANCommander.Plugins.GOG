using LANCommander.GOG;
using LANCommander.GOG.Gog;
using LANCommander.GOG.Packaging;
using LANCommander.Plugins.GOG.Api;
using LANCommander.Plugins.GOG.Storage;
using LANCommander.Plugins.GOG.Uploads;
using LANCommander.SDK.Enums;
using LANCommander.Server.Plugins;
using Microsoft.Extensions.Logging;

namespace LANCommander.Plugins.GOG.Jobs;

/// <summary>Runs one import from start to finish.</summary>
public interface IGogImportExecutor
{
    Task<GogImportOutcome> ExecuteAsync(GogImportJobSnapshot job, IGogImportReporter reporter, CancellationToken cancellationToken);
}

/// <summary>
/// Downloads a game's Windows installer from GOG, or takes one an administrator uploaded, turns it
/// into a package and imports it.
/// </summary>
/// <remarks>
/// Each import works in its own directory under the download, work and package directories,
/// which may all be the same one. The installer, the extracted game and the package exist at
/// once; the installer and the extracted game are deleted before the import starts, since the
/// server copies the archive again on its way in. A failed import keeps its downloaded files, so
/// retrying it resumes the download instead of starting over. An uploaded installer stays where it
/// was uploaded until the import succeeds.
/// </remarks>
public sealed class GogImportExecutor(
    GogApiClient api,
    GogDownloader downloader,
    GogSettingsStore settings,
    GogImportMapStore imports,
    GogUploadStore uploads,
    IPackageImporter importer,
    IRedistributableProvider redistributables,
    IGameProvider games,
    ILogger<GogImportExecutor> logger) : IGogImportExecutor
{
    public const string Author = "LANCommander.Plugins.GOG";

    public async Task<GogImportOutcome> ExecuteAsync(
        GogImportJobSnapshot job,
        IGogImportReporter reporter,
        CancellationToken cancellationToken)
    {
        var options = settings.Current;
        var name = job.Id.ToString("N");
        var work = Path.Combine(settings.WorkDirectory, name);
        var downloadWork = Path.Combine(settings.DownloadDirectory, name);
        var packageWork = Path.Combine(settings.PackageDirectory, name);
        var downloads = Path.Combine(downloadWork, "download");
        var tree = Path.Combine(work, "game");
        var package = Path.Combine(packageWork, "package.lcx");

        var succeeded = false;

        try
        {
            string installerPath;
            string? installerVersion = null;
            var productId = job.ProductId;
            var title = job.Title;

            if (job.UploadId is { } uploadId)
            {
                installerPath = uploads.FindInstaller(uploadId);
                (productId, title) = Identify(installerPath, job, reporter);
            }
            else
            {
                (installerPath, installerVersion) = await DownloadFromGogAsync(job, downloads, options.VerifyChecksums, reporter, cancellationToken);
            }

            // Extract and package
            reporter.Stage(GogImportStage.Extracting, "Extracting game files");

            DeleteDirectory(tree);

            var previous = string.IsNullOrEmpty(productId) ? null : imports.Get(productId);
            var runtimePack = options.RuntimePackId is { } packId && packId != Guid.Empty ? packId : (Guid?)null;
            var links = await RedistributablesAsync(
                runtimePack is { } pack ? [pack, .. options.Redistributables.Where(id => id != pack)] : options.Redistributables,
                reporter,
                cancellationToken);
            var runtimePackLinked = runtimePack is { } linked && links.Any(link => link.Id == linked);
            var stage = GogPackageStage.Extracting;

            var result = await GogPackageBuilder.BuildAsync(
                installerPath,
                tree,
                package,
                new GogPackageOptions
                {
                    VerifyChecksums = options.VerifyChecksums,
                    GameId = previous?.GameId,
                    FallbackTitle = title,
                    FallbackProductId = productId,
                    Author = Author,
                    Redistributables = links,
                    Language = job.Language,
                    Platform = options.Platform,
                    RuntimePackLinked = runtimePackLinked,
                    ReportFileName = options.ReportLocation == GogReportLocation.Notes ? null : GogPackageOptions.DefaultReportFileName,
                    ReportInNotes = options.ReportLocation != GogReportLocation.File,
                    Notes = options.ReportLocation == GogReportLocation.File ? await ExistingNotesAsync(previous?.GameId, cancellationToken) : null,
                },
                logger,
                new SynchronousProgress<GogPackageProgress>(update =>
                {
                    if (update.Stage != stage)
                    {
                        stage = update.Stage;
                        reporter.Stage(GogImportStage.Packaging, "Building package");
                    }

                    reporter.Progress(
                        update.Progress.BytesCompleted,
                        update.Progress.BytesTotal,
                        $"{update.Progress.FilesCompleted:N0} of {update.Progress.FilesTotal:N0} files");
                }),
                cancellationToken);

            foreach (var warning in result.Warnings)
                reporter.Warning(warning);

            // The installer and the tree are in the package now; free the space before the server
            // copies the archive out of it.
            if (!options.KeepWorkFiles)
            {
                DeleteDirectory(tree);
                DeleteDirectory(downloads);
            }

            // Import
            reporter.Stage(GogImportStage.Importing, "Importing into LANCommander");

            var gameId = (await importer.ImportFileAsync(package, job.StorageLocationId, ManifestType.Game, cancellationToken)).RecordId;

            // An uploaded installer that names no product cannot be matched to a later import.
            if (!string.IsNullOrEmpty(productId))
                imports.Record(new GogImportRecord
                {
                    ProductId = productId,
                    GameId = gameId,
                    Title = result.Game.Title,
                    Version = result.Game.Version,
                    InstallerVersion = installerVersion,
                    ImportedOn = DateTimeOffset.UtcNow,
                });

            // An upload is kept until the import succeeds, since unlike a download it cannot be
            // fetched again for a retry.
            if (job.UploadId is { } imported && !options.KeepWorkFiles)
                uploads.Discard(imported);

            // DLC as expansions of the game, once it is on the server
            var warnings = result.Warnings.ToList();

            if (options.ImportDlc && job.UploadId is null && !string.IsNullOrEmpty(productId))
                warnings.AddRange(await ImportDlcAsync(
                    job, gameId, result.Game.Title, work, downloadWork, packageWork, runtimePackLinked, reporter, cancellationToken));

            succeeded = true;

            return new GogImportOutcome(gameId, result.Game.Version, warnings);
        }
        catch (GogInstallerException exception)
        {
            // Every rejection the installer reader makes - an Inno 6 or RAR-wrapped build, a bzip2
            // or encrypted payload, a missing slice - already explains itself.
            throw new GogImportException($"The installer could not be read: {exception.Message}", exception);
        }
        catch (GogUploadException exception)
        {
            throw new GogImportException(exception.Message, exception);
        }
        finally
        {
            CleanUp([work, downloadWork, packageWork], downloads, keepDownloads: !succeeded && !cancellationToken.IsCancellationRequested, options.KeepWorkFiles);
        }
    }

    /// <summary>
    /// Imports the DLC the account owns for the game, each as an expansion that installs into the
    /// game's folder. One that fails is reported and the rest carry on; the game is in already.
    /// </summary>
    /// <returns>Warnings for the import list.</returns>
    private async Task<List<string>> ImportDlcAsync(
        GogImportJobSnapshot job,
        Guid gameId,
        string gameTitle,
        string work,
        string downloadWork,
        string packageWork,
        bool runtimePackLinked,
        IGogImportReporter reporter,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var options = settings.Current;

        GogProductDetails details;
        IReadOnlySet<string> owned;

        try
        {
            details = await api.GetProductDownloadsAsync(job.AccountId, job.ProductId, includeDlcs: true, cancellationToken);

            if (details.ExpandedDlcs is not { Count: > 0 })
                return warnings;

            owned = await api.GetOwnedProductIdsAsync(job.AccountId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not look up the DLC of {Title}", gameTitle);
            warnings.Add($"The game's DLC could not be looked up, so none was imported: {exception.Message}");
            return warnings;
        }

        foreach (var dlc in details.ExpandedDlcs)
        {
            var dlcId = dlc.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var title = string.IsNullOrWhiteSpace(dlc.Title) ? $"DLC {dlcId}" : dlc.Title.Trim();

            if (!owned.Contains(dlcId))
                continue;

            // Many DLC are goodies only, with nothing to install.
            if (SelectInstaller(dlc.Downloads?.Installers ?? [], job.Language) is not { } installer)
                continue;

            var previous = imports.Get(dlcId);
            var version = GogVersion.Clean(installer.Version);

            if (previous is { GameId: var known } && known != Guid.Empty && version is not null
                && string.Equals(previous.InstallerVersion, version, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("DLC {Title} {Version} is imported already", title, version);
                continue;
            }

            var downloads = Path.Combine(downloadWork, "dlc", dlcId);
            var tree = Path.Combine(work, "dlc", dlcId);
            var package = Path.Combine(packageWork, $"dlc-{dlcId}.lcx");

            try
            {
                reporter.Stage(GogImportStage.Downloading, $"Downloading DLC: {title}");

                var installerPath = await DownloadAsync(job, installer, downloads, options.VerifyChecksums, reporter, cancellationToken);

                reporter.Stage(GogImportStage.Packaging, $"Packaging DLC: {title}");
                DeleteDirectory(tree);

                var result = await GogPackageBuilder.BuildAsync(
                    installerPath,
                    tree,
                    package,
                    new GogPackageOptions
                    {
                        VerifyChecksums = options.VerifyChecksums,
                        GameId = previous?.GameId,
                        FallbackTitle = title,
                        FallbackProductId = dlcId,
                        Author = Author,
                        Language = job.Language,
                        Platform = options.Platform,
                        RuntimePackLinked = runtimePackLinked,
                        Type = GameType.Expansion,
                        BaseGameId = gameId,
                        // It installs into the game's folder, beside the game's own report.
                        ReportFileName = options.ReportLocation == GogReportLocation.Notes ? null : $"GOG-import (DLC {dlcId}).txt",
                        ReportInNotes = options.ReportLocation != GogReportLocation.File,
                        Notes = options.ReportLocation == GogReportLocation.File ? await ExistingNotesAsync(previous?.GameId, cancellationToken) : null,
                    },
                    logger,
                    progress: null,
                    cancellationToken);

                if (!options.KeepWorkFiles)
                {
                    DeleteDirectory(tree);
                    DeleteDirectory(downloads);
                }

                reporter.Stage(GogImportStage.Importing, $"Importing DLC: {title}");

                var dlcGameId = (await importer.ImportFileAsync(package, job.StorageLocationId, ManifestType.Game, cancellationToken)).RecordId;

                imports.Record(new GogImportRecord
                {
                    ProductId = dlcId,
                    GameId = dlcGameId,
                    Title = result.Game.Title,
                    Version = result.Game.Version,
                    InstallerVersion = version,
                    ImportedOn = DateTimeOffset.UtcNow,
                });

                warnings.AddRange(result.Warnings.Select(warning => $"{title}: {warning}"));
                logger.LogInformation("Imported DLC {Title} as an expansion of {Game}", title, gameTitle);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "DLC {Title} of {Game} was not imported", title, gameTitle);
                warnings.Add($"DLC {title} was not imported: {exception.Message}");
            }
        }

        return warnings;
    }

    /// <summary>
    /// Picks the Windows installer to import: the requested language, else English, else whatever
    /// there is.
    /// </summary>
    public static GogInstallerDownload? SelectInstaller(IEnumerable<GogInstallerDownload> installers, string language)
    {
        var windows = installers
            .Where(installer => string.Equals(installer.Os, "windows", StringComparison.OrdinalIgnoreCase))
            .Where(installer => installer.Files.Count > 0)
            .ToList();

        return windows.FirstOrDefault(installer => string.Equals(installer.Language, language, StringComparison.OrdinalIgnoreCase))
               ?? windows.FirstOrDefault(installer => string.Equals(installer.Language, "en", StringComparison.OrdinalIgnoreCase))
               ?? windows.FirstOrDefault();
    }

    /// <summary>Picks the installer GOG offers for the game and downloads it; returns it with GOG's version for it.</summary>
    private async Task<(string Path, string? Version)> DownloadFromGogAsync(
        GogImportJobSnapshot job,
        string directory,
        bool verify,
        IGogImportReporter reporter,
        CancellationToken cancellationToken)
    {
        // Resolve
        var details = await api.GetProductDownloadsAsync(job.AccountId, job.ProductId, cancellationToken);
        var installer = SelectInstaller(details.Downloads?.Installers ?? [], job.Language)
                        ?? throw new GogImportException(NoInstallerMessage(details));

        reporter.Installer(installer.Name ?? job.Title, GogVersion.Clean(installer.Version));

        if (!string.Equals(installer.Language, job.Language, StringComparison.OrdinalIgnoreCase))
            reporter.Warning(
                $"No {job.Language} installer is offered; imported the {installer.LanguageFull ?? installer.Language} one instead.");

        // Download
        reporter.Stage(GogImportStage.Downloading, "Downloading installer");

        return (await DownloadAsync(job, installer, directory, verify, reporter, cancellationToken), GogVersion.Clean(installer.Version));
    }

    /// <summary>
    /// Reads which game an uploaded installer holds, so the import can update a game imported from
    /// it before and the import list can show its name.
    /// </summary>
    private static (string ProductId, string Title) Identify(string installerPath, GogImportJobSnapshot job, IGogImportReporter reporter)
    {
        using var installer = GogInstaller.Open(installerPath);

        var manifest = installer.Manifest;
        var title = string.IsNullOrWhiteSpace(manifest.AppName) ? job.Title : manifest.AppName.Trim();

        reporter.Identified(manifest.ProductId, title);
        reporter.Installer(Path.GetFileName(installerPath), GogVersion.Clean(manifest.AppVersion));

        return (manifest.ProductId ?? string.Empty, title);
    }

    private async Task<string> DownloadAsync(
        GogImportJobSnapshot job,
        GogInstallerDownload installer,
        string directory,
        bool verify,
        IGogImportReporter reporter,
        CancellationToken cancellationToken)
    {
        var total = installer.Files.Sum(file => file.Size);
        var completed = 0L;
        var paths = new List<string>();

        for (var index = 0; index < installer.Files.Count; index++)
        {
            var file = installer.Files[index];
            var before = completed;
            var message = installer.Files.Count > 1
                ? $"Downloading file {index + 1} of {installer.Files.Count}"
                : "Downloading installer";

            if (string.IsNullOrEmpty(file.Downlink))
                throw new GogImportException($"GOG lists a file of {installer.Name} with nowhere to download it from.");

            var path = await downloader.DownloadAsync(
                ct => api.ResolveDownlinkAsync(job.AccountId, file.Downlink, ct),
                directory,
                file.Size,
                verify,
                new SynchronousProgress<long>(bytes => reporter.Progress(before + bytes, total, message)),
                cancellationToken);

            completed += file.Size > 0 ? file.Size : new FileInfo(path).Length;
            paths.Add(path);
        }

        return paths.FirstOrDefault(path => path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
               ?? throw new GogImportException(
                   $"{installer.Name ?? job.Title} downloaded no installer executable. GOG may be offering this game in a form the plugin cannot read.");
    }

    /// <summary>
    /// The notes of the game an update replaces. Importing writes every field of the game, so
    /// without them an update would empty the notes now that the report goes to a file.
    /// </summary>
    private async Task<string?> ExistingNotesAsync(Guid? gameId, CancellationToken cancellationToken)
    {
        if (gameId is not { } id || id == Guid.Empty)
            return null;

        try
        {
            return (await games.GetAsync(id, cancellationToken))?.Notes;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not read the notes of game {GameId}; the update leaves them empty", id);
            return null;
        }
    }

    /// <summary>
    /// Looks up the redistributables the settings ask for, dropping any removed from the server
    /// since they were chosen.
    /// </summary>
    private async Task<IReadOnlyList<GogRedistributableLink>> RedistributablesAsync(
        IReadOnlyList<Guid> ids,
        IGogImportReporter reporter,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return [];

        var available = await redistributables.GetAsync(cancellationToken);
        var links = available
            .Where(redistributable => ids.Contains(redistributable.Id))
            .Select(redistributable => new GogRedistributableLink(redistributable.Id, redistributable.Name))
            .ToList();

        if (links.Count < ids.Count)
            reporter.Warning(ids.Count - links.Count == 1
                ? "1 redistributable chosen in the settings is no longer on the server and was not linked."
                : $"{ids.Count - links.Count} redistributables chosen in the settings are no longer on the server and were not linked.");

        return links;
    }

    private static string NoInstallerMessage(GogProductDetails details)
    {
        var systems = (details.Downloads?.Installers ?? [])
            .Select(installer => installer.Os)
            .Where(os => !string.IsNullOrEmpty(os))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return systems.Count == 0
            ? "GOG offers no offline installer for this game."
            : $"GOG offers no Windows installer for this game, only {string.Join(" and ", systems)}.";
    }

    private void CleanUp(IEnumerable<string> directories, string downloads, bool keepDownloads, bool keepEverything)
    {
        if (keepEverything)
            return;

        foreach (var work in directories.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!keepDownloads)
                {
                    DeleteDirectory(work);

                    continue;
                }

                if (!Directory.Exists(work))
                    continue;

                foreach (var entry in Directory.EnumerateFileSystemEntries(work))
                {
                    if (string.Equals(Path.GetFullPath(entry), Path.GetFullPath(downloads), StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (Directory.Exists(entry))
                        Directory.Delete(entry, recursive: true);
                    else
                        File.Delete(entry);
                }

                // A directory that held no downloads has nothing left worth keeping.
                if (!Directory.EnumerateFileSystemEntries(work).Any())
                    Directory.Delete(work);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Could not clean up {Directory}: {Message}", work, exception.Message);
            }
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}

/// <summary>Reports on the calling thread, in order.</summary>
internal sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
