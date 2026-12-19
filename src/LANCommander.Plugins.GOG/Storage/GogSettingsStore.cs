namespace LANCommander.Plugins.GOG.Storage;

/// <summary>Holds the plugin's settings and persists them.</summary>
public sealed class GogSettingsStore(GogPluginPaths paths)
{
    private readonly Lock _lock = new();
    private GogPluginSettings? _settings;

    public GogPluginSettings Current
    {
        get
        {
            lock (_lock)
                return _settings ??= JsonFile.Read(paths.Settings, GogJsonContext.Default.GogPluginSettings)
                                     ?? new GogPluginSettings();
        }
    }

    /// <summary>The scratch directory imports should use.</summary>
    public string WorkDirectory
        => string.IsNullOrWhiteSpace(Current.WorkDirectory) ? paths.DefaultWork : Current.WorkDirectory;

    /// <summary>The directory imports download installers to.</summary>
    public string DownloadDirectory
        => string.IsNullOrWhiteSpace(Current.DownloadDirectory) ? WorkDirectory : Current.DownloadDirectory;

    /// <summary>The directory imports write packages to.</summary>
    public string PackageDirectory
        => string.IsNullOrWhiteSpace(Current.PackageDirectory) ? WorkDirectory : Current.PackageDirectory;

    public void Save(GogPluginSettings settings)
    {
        var normalized = settings with
        {
            MaxConcurrentImports = Math.Clamp(settings.MaxConcurrentImports, 1, 8),
            DefaultLanguage = string.IsNullOrWhiteSpace(settings.DefaultLanguage) ? "en" : settings.DefaultLanguage.Trim(),
            WorkDirectory = NormalizeDirectory(settings.WorkDirectory),
            DownloadDirectory = NormalizeDirectory(settings.DownloadDirectory),
            PackageDirectory = NormalizeDirectory(settings.PackageDirectory),
            Redistributables = (settings.Redistributables ?? []).Where(id => id != Guid.Empty).Distinct().ToList(),
            RuntimePackId = settings.RuntimePackId == Guid.Empty ? null : settings.RuntimePackId,
            Platform = string.IsNullOrWhiteSpace(settings.Platform) ? GogPluginSettings.DefaultPlatform : settings.Platform.Trim(),
            ReportLocation = Enum.IsDefined(settings.ReportLocation) ? settings.ReportLocation : GogReportLocation.File,
        };

        lock (_lock)
        {
            JsonFile.Write(paths.Settings, normalized, GogJsonContext.Default.GogPluginSettings);

            _settings = normalized;
        }
    }

    private static string? NormalizeDirectory(string? path) => string.IsNullOrWhiteSpace(path) ? null : path.Trim();
}
