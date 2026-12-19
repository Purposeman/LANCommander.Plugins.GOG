using LANCommander.GOG.Manifest;
using Microsoft.Extensions.Logging;

namespace LANCommander.GOG.Packaging;

/// <summary>Where files installed outside the game's folder go, by the folder they are packed in.</summary>
/// <param name="Folder">The folder under <see cref="ExternalFiles.Root"/> that holds them in the archive.</param>
/// <param name="Constant">The Inno Setup constant they install under, such as <c>{sys}</c>.</param>
/// <param name="Target">
/// Where they go, written with Windows environment variables so that both PowerShell on Windows
/// and <c>cmd</c> in a Wine prefix can expand it.
/// </param>
/// <param name="MachineWide">True when writing there needs an administrator on Windows.</param>
public sealed record ExternalTarget(string Folder, string Constant, string Target, bool MachineWide);

/// <summary>What was carried from outside the game's folder, and what could not be.</summary>
/// <param name="Folders">The targets that have files in the archive.</param>
/// <param name="Files">How many files were carried.</param>
/// <param name="Bytes">Their size.</param>
/// <param name="Unsupported">Destinations with no place to go outside the installer, such as <c>{tmp}</c> or the Start menu.</param>
public sealed record ExternalFilesResult(
    IReadOnlyList<ExternalTarget> Folders,
    int Files,
    long Bytes,
    IReadOnlyList<string> Unsupported)
{
    /// <summary>Nothing outside the game's folder.</summary>
    public static ExternalFilesResult None { get; } = new([], 0, 0, []);
}

/// <summary>
/// Carries the files an installer places outside the game's folder — into ProgramData, the
/// user's documents, the system folder and the like — so that the install script can put them
/// where the installer would have.
/// </summary>
/// <remarks>
/// <para>
/// They are extracted into <see cref="Root"/> inside the game tree, one folder per destination.
/// The Windows install script copies them out; on Linux a small batch file copies them into the
/// game's prefix before it first starts. Files already at the destination are left alone, since a
/// system folder or a shared codec may well hold a newer copy.
/// </para>
/// <para>
/// GOG's installers are 32-bit, so to them <c>{sys}</c> is <c>SysWOW64</c> on 64-bit Windows.
/// A 64-bit library under <c>{sys}</c> can only have come from a 64-bit install, so each file
/// there is sorted by the machine its PE header names.
/// </para>
/// </remarks>
public static class ExternalFiles
{
    /// <summary>The folder in the game tree that holds them.</summary>
    public const string Root = ".gog-extra";

    /// <summary>The destinations carried, by Inno constant.</summary>
    public static readonly IReadOnlyList<ExternalTarget> Targets =
    [
        new("sys", "{sys}", "%WINDIR%\\SysWOW64", MachineWide: true),
        new("sys64", "{sys}", "%WINDIR%\\System32", MachineWide: true),
        new("win", "{win}", "%WINDIR%", MachineWide: true),
        new("fonts", "{fonts}", "%WINDIR%\\Fonts", MachineWide: true),
        new("sd", "{sd}", "%SystemDrive%", MachineWide: true),
        new("cf", "{cf}", "%CommonProgramFiles%", MachineWide: true),
        new("commonappdata", "{commonappdata}", "%ProgramData%", MachineWide: true),
        new("commondocs", "{commondocs}", "%PUBLIC%\\Documents", MachineWide: true),
        new("userappdata", "{userappdata}", "%APPDATA%", MachineWide: false),
        new("localappdata", "{localappdata}", "%LOCALAPPDATA%", MachineWide: false),
        new("userdocs", "{userdocs}", "%USERPROFILE%\\Documents", MachineWide: false),
        new("mydocs", "{mydocs}", "%USERPROFILE%\\Documents", MachineWide: false),
        new("usersavedgames", "{usersavedgames}", "%USERPROFILE%\\Saved Games", MachineWide: false),
    ];

    /// <summary>
    /// Extracts the files <paramref name="installer"/> installs outside <c>{app}</c> into
    /// <see cref="Root"/> under <paramref name="treeDirectory"/>.
    /// </summary>
    /// <param name="language">The installer language chosen; files for others are left out.</param>
    public static async Task<ExternalFilesResult> ExtractAsync(
        GogInstaller installer,
        string treeDirectory,
        bool verify,
        LanguageEntry? language,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        // A content-addressed installer stages everything under {tmp}; what it places outside
        // {app} cannot be told apart, and none has been seen to.
        if (installer.Manifest.UsesContentAddressedPayload)
            return ExternalFilesResult.None;

        var candidates = installer.Files
            .Where(entry => entry.HasContent && !entry.IsApplicationFile && !entry.IsTemporary)
            .Where(entry => InstallerLanguages.Applies(entry.Conditions.Languages, language))
            .ToList();

        if (candidates.Count == 0)
            return ExternalFilesResult.None;

        var unsupported = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var used = new List<ExternalTarget>();
        var files = 0;
        var bytes = 0L;

        foreach (var group in candidates.GroupBy(entry => entry.DestinationRoot, StringComparer.OrdinalIgnoreCase))
        {
            var target = Targets.FirstOrDefault(target => target.Constant.Equals(group.Key, StringComparison.OrdinalIgnoreCase));

            if (target is null)
            {
                unsupported.Add(group.Key);
                continue;
            }

            var directory = Path.Combine(treeDirectory, Root, target.Folder);
            var wanted = group.ToHashSet();

            var result = await installer.ExtractAllAsync(
                directory,
                new ExtractionOptions
                {
                    ApplicationFilesOnly = false,
                    VerifyChecksums = verify,
                    Overwrite = true,
                    PreserveTimestamps = true,
                    Filter = wanted.Contains,
                },
                progress: null,
                cancellationToken);

            files += result.FilesWritten;
            bytes += result.BytesWritten;

            if (result.FilesWritten > 0)
                used.Add(target);

            logger.LogInformation("Carried {Count} file(s) installed under {Constant}", result.FilesWritten, target.Constant);
        }

        // 64-bit libraries under {sys} belong in System32, not SysWOW64.
        var sys = Path.Combine(treeDirectory, Root, "sys");

        if (Directory.Exists(sys))
        {
            var moved = 0;

            foreach (var file in Directory.EnumerateFiles(sys, "*", SearchOption.AllDirectories).ToList())
            {
                if (PeMachine.Read(file) != PeMachine.Amd64 && PeMachine.Read(file) != PeMachine.Arm64)
                    continue;

                var destination = Path.Combine(treeDirectory, Root, "sys64", Path.GetRelativePath(sys, file));

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(file, destination, overwrite: true);
                moved++;
            }

            if (moved > 0)
            {
                used.Add(Targets.First(target => target.Folder == "sys64"));

                if (!Directory.EnumerateFiles(sys, "*", SearchOption.AllDirectories).Any())
                {
                    Directory.Delete(sys, recursive: true);
                    used.RemoveAll(target => target.Folder == "sys");
                }
            }
        }

        foreach (var constant in unsupported)
            logger.LogInformation("Left out files installed under {Constant}, which has no place outside the installer", constant);

        return new ExternalFilesResult(used, files, bytes, [.. unsupported]);
    }
}

/// <summary>Reads which machine a Windows executable or library is built for.</summary>
public static class PeMachine
{
    /// <summary>x86, 32-bit.</summary>
    public const ushort I386 = 0x014C;

    /// <summary>x64.</summary>
    public const ushort Amd64 = 0x8664;

    /// <summary>ARM64.</summary>
    public const ushort Arm64 = 0xAA64;

    /// <summary>The machine field of the file's PE header, or 0 when it is not a PE file.</summary>
    public static ushort Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);

            if (stream.Length < 0x40 || reader.ReadUInt16() != 0x5A4D) // MZ
                return 0;

            stream.Position = 0x3C;
            var offset = reader.ReadInt32();

            if (offset <= 0 || offset > stream.Length - 6)
                return 0;

            stream.Position = offset;

            return reader.ReadUInt32() == 0x00004550 ? reader.ReadUInt16() : (ushort)0; // PE\0\0
        }
        catch (IOException)
        {
            return 0;
        }
    }
}
