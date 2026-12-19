using System.Collections.Concurrent;
using LANCommander.GOG.Gog;
using LANCommander.Plugins.GOG.Jobs;

namespace LANCommander.Plugins.GOG.Api;

/// <summary>The Windows installer GOG offers for a game, as the library shows it.</summary>
/// <param name="Version">Its version, without GOG's build number.</param>
/// <param name="Size">Everything there is to download, in bytes.</param>
/// <param name="Language">The language it is in, as GOG codes it.</param>
public sealed record GogInstallerSummary(string? Version, long Size, string? Language);

/// <summary>
/// Keeps the installers GOG offers for each game, so the library can show versions and sizes
/// without asking GOG again every time it is opened.
/// </summary>
public sealed class GogInstallerCatalog(TimeProvider? time = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (DateTimeOffset ReadOn, IReadOnlyList<GogInstallerDownload> Installers)> _products = new();

    public bool TryGet(string productId, out IReadOnlyList<GogInstallerDownload> installers)
    {
        if (_products.TryGetValue(productId, out var cached) && _time.GetUtcNow() - cached.ReadOn < Lifetime)
        {
            installers = cached.Installers;

            return true;
        }

        installers = [];

        return false;
    }

    public void Set(string productId, IReadOnlyList<GogInstallerDownload> installers)
        => _products[productId] = (_time.GetUtcNow(), installers);

    public void Invalidate(string productId) => _products.TryRemove(productId, out _);

    /// <summary>
    /// The installer an import in <paramref name="language"/> would take, once the game's
    /// installers have been read. Null before then, and for a game with no Windows installer.
    /// </summary>
    public GogInstallerSummary? Find(string productId, string language)
    {
        if (!TryGet(productId, out var installers))
            return null;

        var installer = GogImportExecutor.SelectInstaller(installers, language);

        return installer is null
            ? null
            : new GogInstallerSummary(
                GogVersion.Clean(installer.Version),
                installer.TotalSize > 0 ? installer.TotalSize : installer.Files.Sum(file => file.Size),
                installer.Language);
    }
}

/// <summary>Reads the installers GOG offers for games, a few at a time.</summary>
public sealed class GogInstallerLookup(GogApiClient api, GogInstallerCatalog catalog)
{
    /// <summary>How many games' installers are asked for at once.</summary>
    public const int Concurrency = 4;

    /// <summary>
    /// Reads the installers of whichever <paramref name="games"/> are not already kept, in the
    /// order given. A game GOG cannot describe is skipped; it is asked for again next time.
    /// </summary>
    /// <param name="read">Called after each game is read. May be called on any thread.</param>
    public async Task ReadAsync(IEnumerable<GogOwnedProduct> games, Action read, CancellationToken cancellationToken)
    {
        var wanted = games
            .Where(game => game.Windows && !catalog.TryGet(game.ProductId, out _))
            .DistinctBy(game => game.ProductId)
            .ToList();

        await Parallel.ForEachAsync(
            wanted,
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = cancellationToken },
            async (game, token) =>
            {
                try
                {
                    var details = await api.GetProductDownloadsAsync(game.AccountId, game.ProductId, token);

                    // Only the Windows installers matter, and the rest can be large
                    catalog.Set(game.ProductId, (details.Downloads?.Installers ?? [])
                        .Where(installer => string.Equals(installer.Os, "windows", StringComparison.OrdinalIgnoreCase))
                        .ToList());

                    read();
                }
                catch (Exception exception) when (exception is GogAuthenticationException or GogApiException or HttpRequestException)
                {
                }
            });
    }
}
