using Bunit;
using LANCommander.Plugins.GOG.Api;
using LANCommander.Plugins.GOG.Jobs;
using LANCommander.Plugins.GOG.Pages;
using LANCommander.Plugins.GOG.Storage;
using LANCommander.SDK.Enums;
using LANCommander.Server.Plugins;
using LANCommander.Server.UI.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LANCommander.Plugins.GOG.Tests;

public class LibraryPageTests : BunitContext
{
    private const string Library = """
        {
          "page": 1, "totalPages": 1, "totalProducts": 3,
          "products": [
            { "id": 1, "title": "Arena Blitz", "isGame": true, "worksOn": { "Windows": true, "Mac": false, "Linux": true } },
            { "id": 2, "title": "Cinder Keep", "isGame": true, "worksOn": { "Windows": true, "Mac": false, "Linux": false } },
            { "id": 3, "title": "Paper Moons", "isGame": true, "worksOn": { "Windows": false, "Mac": true, "Linux": true } }
          ]
        }
        """;

    private readonly TempDirectory _directory = new();
    private readonly GogImportMapStore _imported;
    private readonly FakeHttpHandler _handler;

    public LibraryPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddLANCommanderServerUI();

        var accounts = TestServices.Accounts(_directory.PluginPaths);

        TestServices.LinkedAccount(accounts);

        _handler = new FakeHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/account/getFilteredProducts" => FakeHttpHandler.Json(Library),
            "/products/1" => FakeHttpHandler.Json(Product(1, "1.4.2 (5501)", 4_400_000_000)),
            "/products/2" => FakeHttpHandler.Json(Product(2, "2.1.0", 8_400_000_000)),
            _ => FakeHttpHandler.NotFound(),
        });

        var api = TestServices.Api(accounts, _handler);
        var libraryCache = new GogLibraryCache();
        var catalog = new GogInstallerCatalog();

        _imported = new GogImportMapStore(_directory.PluginPaths);

        Services.AddSingleton(accounts);
        Services.AddSingleton(libraryCache);
        Services.AddSingleton(catalog);
        Services.AddSingleton(new GogLibraryService(api, accounts, libraryCache));
        Services.AddSingleton(new GogInstallerLookup(api, catalog));
        Services.AddSingleton(new GogImportJobService(_directory.PluginPaths, NullLogger<GogImportJobService>.Instance));
        Services.AddSingleton(_imported);
        Services.AddSingleton(new GogSettingsStore(_directory.PluginPaths));
        Services.AddSingleton<IStorageLocationProvider>(new NoStorageLocations());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
            _directory.Dispose();
    }

    [Fact]
    public void ImportedGamesWithANewerInstallerOnGogAreOfferedAsUpdates()
    {
        // The installer's own version is often written differently from GOG's (here "1.4.2.0");
        // the update check goes by GOG's version for the installer imported.
        _imported.Record(new GogImportRecord { ProductId = "1", GameId = Guid.NewGuid(), Title = "Arena Blitz", Version = "1.4.2", InstallerVersion = "1.4.2" });
        _imported.Record(new GogImportRecord { ProductId = "2", GameId = Guid.NewGuid(), Title = "Cinder Keep", Version = "2.0.3", InstallerVersion = "2.0.3" });

        var page = Render<LibraryPage>();

        page.WaitForAssertion(() =>
        {
            // GOG's build number is not part of the version, so Arena Blitz is up to date
            Assert.Contains("Imported", Row(page, "Arena Blitz"));
            Assert.Contains("1.4.2", Row(page, "Arena Blitz"));
            Assert.Contains("4.1 GB", Row(page, "Arena Blitz"));

            Assert.Contains("Update available", Row(page, "Cinder Keep"));
            Assert.Contains("2.0.3", Row(page, "Cinder Keep"));
            Assert.Contains("2.1.0", Row(page, "Cinder Keep"));

            Assert.Contains("No Windows installer", Row(page, "Paper Moons"));
        });

        // A game without a Windows installer is never asked about
        Assert.DoesNotContain(_handler.Requests, request => request.RequestUri!.AbsolutePath == "/products/3");

        page.FindAll("button.gog-seg").Single(button => button.TextContent.Contains("Updates")).Click();

        page.WaitForAssertion(() =>
        {
            Assert.Contains("Cinder Keep", page.Markup);
            Assert.DoesNotContain("Arena Blitz", page.Find("table").TextContent);
        });
    }

    private static string Row(IRenderedComponent<LibraryPage> page, string title)
        => page.FindAll("tr").Single(row => row.TextContent.Contains(title)).TextContent;

    [Fact]
    public void An_installer_version_written_differently_inside_the_installer_is_no_update()
    {
        // As GOG's installers have it: "1.4.2.0" inside, "1.4.2 (17798)" on offer
        _imported.Record(new GogImportRecord { ProductId = "1", GameId = Guid.NewGuid(), Title = "Arena Blitz", Version = "1.4.2.0", InstallerVersion = "1.4.2" });

        // Imported before GOG's version was kept, and not in the history: unknown, so no update
        _imported.Record(new GogImportRecord { ProductId = "2", GameId = Guid.NewGuid(), Title = "Cinder Keep", Version = "something else" });

        var page = Render<LibraryPage>();

        page.WaitForAssertion(() =>
        {
            Assert.Contains("Imported", Row(page, "Arena Blitz"));
            Assert.DoesNotContain("Update available", Row(page, "Arena Blitz"));
            Assert.Contains("Imported", Row(page, "Cinder Keep"));
            Assert.DoesNotContain("Update available", Row(page, "Cinder Keep"));
        });
    }

    private static string Product(int id, string version, long size) => $$"""
        {
          "id": {{id}},
          "downloads": {
            "installers": [
              { "id": "installer_windows_en", "os": "windows", "language": "en", "version": "{{version}}", "total_size": {{size}},
                "files": [ { "id": "en1installer0", "size": {{size}} } ] }
            ]
          }
        }
        """;

    private sealed class NoStorageLocations : IStorageLocationProvider
    {
        public Task<IReadOnlyList<StorageLocationInfo>> GetAsync(StorageLocationType type, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<StorageLocationInfo>>([]);
    }
}
