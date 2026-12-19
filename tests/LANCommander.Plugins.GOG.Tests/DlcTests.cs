using LANCommander.GOG.Packaging;
using LANCommander.SDK.Enums;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Plugins.GOG.Tests;

public class DlcTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Reads_a_games_dlc_and_which_of_them_the_account_owns()
    {
        var handler = new FakeHttpHandler(request => request.RequestUri!.AbsoluteUri switch
        {
            var uri when uri.StartsWith("https://api.gog.com/products/1207658930?expand=downloads,expanded_dlcs") => FakeHttpHandler.Json("""
                { "id": 1207658930, "title": "Baldur's Gate",
                  "downloads": { "installers": [] },
                  "expanded_dlcs": [
                    { "id": 1, "title": "Owned DLC", "downloads": { "installers": [
                        { "id": "x", "os": "windows", "language": "en", "version": "1.2", "total_size": 10,
                          "files": [ { "id": "f", "size": 10, "downlink": "https://example/dl" } ] } ] } },
                    { "id": 2, "title": "Not owned", "downloads": { "installers": [] } } ] }
                """),
            "https://embed.gog.com/user/data/games" => FakeHttpHandler.Json("""{ "owned": [1207658930, 1] }"""),
            _ => FakeHttpHandler.NotFound(),
        });

        var accounts = TestServices.Accounts(_directory.PluginPaths);
        var account = TestServices.LinkedAccount(accounts);
        var api = TestServices.Api(accounts, handler);

        var details = await api.GetProductDownloadsAsync(account.Id, "1207658930", includeDlcs: true);
        var owned = await api.GetOwnedProductIdsAsync(account.Id);

        Assert.Equal(["Owned DLC", "Not owned"], details.ExpandedDlcs!.Select(dlc => dlc.Title));
        Assert.Contains("1", owned);
        Assert.DoesNotContain("2", owned);
        Assert.NotNull(LANCommander.Plugins.GOG.Jobs.GogImportExecutor.SelectInstaller(details.ExpandedDlcs[0].Downloads!.Installers, "de"));
    }

    [Fact]
    public void A_dlc_becomes_an_expansion_that_installs_into_the_game_folder()
    {
        var baseGame = Guid.NewGuid();
        var game = new Sdk.Game { Title = "Siege of Dragonspear" };
        game.Actions.Add(new Sdk.Action { Name = "Play", Path = "{InstallDir}/Baldur.exe" });

        GogPackageBuilder.ApplyAddon(game, new GogPackageOptions { Type = GameType.Expansion, BaseGameId = baseGame });

        Assert.Equal(GameType.Expansion, game.Type);
        Assert.Equal(baseGame, game.BaseGameId);
        Assert.Equal(GameInstallLocation.BaseGameDirectory, game.InstallTo);
        Assert.Empty(game.Actions);
    }

    [Fact]
    public void A_game_stays_a_game()
    {
        var game = new Sdk.Game { Title = "Baldur's Gate", Type = GameType.MainGame };
        game.Actions.Add(new Sdk.Action { Name = "Play", Path = "{InstallDir}/Baldur.exe" });

        GogPackageBuilder.ApplyAddon(game, new GogPackageOptions());

        Assert.Equal(GameType.MainGame, game.Type);
        Assert.Single(game.Actions);
    }
}
