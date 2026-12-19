namespace LANCommander.Plugins.GOG.Storage;

/// <summary>Settings an administrator can change from the plugin's settings page.</summary>
public sealed record GogPluginSettings
{
    /// <summary>
    /// Scratch space for extracted trees, and for downloads and packages when they have no
    /// directory of their own. Empty means the default.
    /// </summary>
    public string? WorkDirectory { get; init; }

    /// <summary>Where installers are downloaded to. Empty means the work directory.</summary>
    public string? DownloadDirectory { get; init; }

    /// <summary>Where packages are written before they are imported. Empty means the work directory.</summary>
    public string? PackageDirectory { get; init; }

    /// <summary>How many imports run at once. Takes effect when the server restarts.</summary>
    public int MaxConcurrentImports { get; init; } = 1;

    /// <summary>Installer language offered first when queueing an import.</summary>
    public string DefaultLanguage { get; init; } = "en";

    /// <summary>Archive storage location offered first when queueing an import.</summary>
    public Guid? DefaultStorageLocationId { get; init; }

    /// <summary>Check downloads and extracted files against the checksums GOG publishes.</summary>
    public bool VerifyChecksums { get; init; } = true;

    /// <summary>Leave each import's scratch directory in place afterwards, for troubleshooting.</summary>
    public bool KeepWorkFiles { get; init; }

    /// <summary>Ids of the server's redistributables every imported game is linked to.</summary>
    public IReadOnlyList<Guid> Redistributables { get; init; } = [];

    /// <summary>
    /// The redistributable that installs DirectX, Visual C++ and the like on Windows. It is linked
    /// to every imported game, and GOG's own runtime installers under <c>__redist</c> are left out.
    /// </summary>
    public Guid? RuntimePackId { get; init; }

    /// <summary>
    /// Import the DLC an account owns for a game along with it, each as an expansion of the game.
    /// </summary>
    public bool ImportDlc { get; init; } = true;

    /// <summary>The platform imported games are for, matched by name on the server.</summary>
    public string Platform { get; init; } = DefaultPlatform;

    /// <summary>What LANCommander's metadata calls Windows.</summary>
    public const string DefaultPlatform = "PC (Microsoft Windows)";

    /// <summary>Where the import report goes: a file in the game's folder (default), the game's notes, or both.</summary>
    public GogReportLocation ReportLocation { get; init; } = GogReportLocation.File;
}

/// <summary>Where an import's report goes.</summary>
public enum GogReportLocation
{
    /// <summary>A text file at the root of the game's folder; the game's notes are left as they are.</summary>
    File,

    /// <summary>The game's notes.</summary>
    Notes,

    /// <summary>Both.</summary>
    Both,
}
