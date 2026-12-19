using System.Text;
using LANCommander.GOG.Manifest;
using LANCommander.SDK.Enums;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.GOG.Packaging;

/// <summary>
/// A plain-text account of what an import did, kept with the game: by default as a file at the
/// root of its folder, so that it outlasts the import list.
/// </summary>
public static class ImportReport
{
    /// <summary>Writes the report.</summary>
    public static string Write(
        InstallerManifest manifest,
        string installerFileName,
        Sdk.Game game,
        GameTreeResult tree,
        ExternalFilesResult external,
        (int Files, long Bytes) redist,
        IReadOnlyList<ComposedScript> scripts,
        GogPackageOptions options)
    {
        var text = new StringBuilder();

        text.AppendLine($"Imported from GOG by the LANCommander GOG plugin on {DateTime.UtcNow:yyyy-MM-dd}.")
            .AppendLine($"Installer: {installerFileName} (Inno Setup {manifest.InnoVersion}), version {Fallback(game.Version)}" +
                        (game.ExternalIds.FirstOrDefault(id => id.Provider == GameManifestMapper.ExternalIdProvider) is { } product
                            ? $", product {product.ExternalId}."
                            : "."));

        if (tree.LanguageNote is { } language)
            text.AppendLine($"Language: {language}");
        else if (manifest.Languages.Count == 1)
            text.AppendLine($"Language: {InstallerLanguages.Describe(manifest.Languages[0])}, the installer's only one.");

        text.AppendLine($"Files: {tree.FilesWritten:N0} ({Size(tree.BytesWritten)}). {tree.VerificationNote}");

        if (tree.SkippedCount > 0)
            text.AppendLine($"Not extracted: {tree.SkippedCount:N0} installer entries (other languages, the installer's own helpers, dependencies).");

        text.AppendLine($"Platform: {string.Join(", ", game.Platforms.Select(platform => platform.Name))}.");

        foreach (var action in game.Actions.OrderBy(action => action.SortOrder))
            text.AppendLine($"{(action.Type == ActionType.Primary ? "Starts" : "Also")}: {action.Name} – {action.Path}" +
                            (string.IsNullOrWhiteSpace(action.Arguments) ? "" : $" {action.Arguments}") +
                            (action.WorkingDirectory is { Length: > 0 } directory && directory != "{InstallDir}" ? $" in {directory}" : ""));

        var registry = manifest.RegistryEntries.Count(entry => !entry.IsDeletion && entry.ValueType != RegistryValueType.None);

        if (registry > 0)
            text.AppendLine($"Registry: {registry} value(s) from the installer, written on Windows by the install script and on Linux into the prefix before the first start. " +
                            "Keys under HKLM\\SOFTWARE go to both registry views, as GOG's installers are 32-bit.");

        if (external.Files > 0)
            text.AppendLine($"Outside the game's folder: {external.Files:N0} file(s) ({Size(external.Bytes)}) under " +
                            $"{string.Join(", ", external.Folders.Select(folder => folder.Constant).Distinct())}, carried in {ExternalFiles.Root} " +
                            "and copied there on install (Windows) or into the prefix before the first start (Linux); files already there are kept.");

        if (scripts.Count > 0)
        {
            text.AppendLine("Scripts:");

            foreach (var script in scripts)
                text.AppendLine($"  {script.Name ?? script.Type.ToString()}{(script.RequiresAdmin ? ", as administrator" : "")}");
        }

        if (redist.Files > 0)
            text.AppendLine($"Left out: __redist, {redist.Files:N0} file(s) ({Size(redist.Bytes)}), GOG's runtime installers, which the Runtime Pack covers.");
        else if (!options.RuntimePackLinked)
            text.AppendLine("No Runtime Pack was linked; anything under __redist stays in the game's folder and is not run.");

        if (external.Unsupported.Count > 0)
            text.AppendLine($"Left out: files under {string.Join(", ", external.Unsupported)}, which have nowhere to go outside the installer.");

        var runs = manifest.RunEntries.Where(run => run.Stage == RunStage.Install).ToList();

        if (runs.Count > 0)
        {
            text.AppendLine("Not run (the installer runs these after copying; a Runtime Pack or the game's own first start usually covers them):");

            foreach (var run in runs)
                text.AppendLine($"  {run.CommandLine}");
        }

        if (game.Redistributables.Count > 0)
            text.AppendLine($"Redistributables: {string.Join(", ", game.Redistributables.Select(redistributable => redistributable.Name))}.");

        var warnings = scripts.SelectMany(script => script.Warnings).Distinct().ToList();

        if (warnings.Count > 0)
        {
            text.AppendLine("Worth a look:");

            foreach (var warning in warnings)
                text.AppendLine($"  {warning}");
        }

        return text.ToString().TrimEnd();
    }

    private static string Fallback(string? value) => string.IsNullOrWhiteSpace(value) ? "unknown" : value;

    private static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;

        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{size:N0} {units[unit]}" : $"{size:N1} {units[unit]}";
    }
}
