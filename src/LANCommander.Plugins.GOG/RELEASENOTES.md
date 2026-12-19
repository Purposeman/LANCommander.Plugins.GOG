### Kaktus fork 2.2.0.1

Built on GOG plugin 2.2.0 for LANCommander 2.2.1.

#### Installers With Several Languages
A GOG installer that carries several languages stores each language's files at the same path, and every one of them was extracted, so the game ended up in whichever language came last – often Russian. Now only the files for one language are kept, along with those every language shares:
- The installer language chosen when importing (the default in the settings for uploaded installers) is installed; when the installer does not carry it, English is.
- The import notes which language was installed and how many the installer offers, and warns when it is not the one asked for.
- Language conditions are read the way Inno Setup reads them (`en de`, `not ru`, `(en or de) and not fr`), for ordinary and content-addressed installers alike.

---

This release brings the GOG plugin up to date with LANCommander 2.2.0. Every page has been redesigned: the library now shows each game's installer version and size and flags games with a newer installer on GOG, and imports show their stages as they run. Installers you've already downloaded can now be uploaded and imported without a linked account. Imports can link your chosen redistributables to every game they add, and the install scripts they generate are a fraction of their old size. These notes cover everything since 1.0.1.

### Upgrading from 1.0.1

#### LANCommander 2.2.0 or Later
This version needs LANCommander 2.2.0 or later. 1.0.1 was built against an early 2.2.0 prerelease, and on later ones its pages failed to load with a `MissingMethodException` ([#1](https://github.com/LANCommander/LANCommander.Plugins.GOG/issues/1)).

#### Moving Your Linked Accounts and History
The plugin now keeps its state in a `Data` folder inside its own plugin folder. The server keeps that folder when it installs an update over the plugin, and deletes it when the plugin is uninstalled. 1.0.1 kept its state under the server's data directory in `PluginData/GOG`. That state isn't moved automatically, so after upgrading the plugin starts with no linked accounts, default settings and an empty import history.

### New Interface

The plugin's pages share a new header with the linked accounts and a tab for each page. The tabs show how many games you own, how many imports are waiting or running, and a warning when an account needs to sign in again.

#### Library
- Four figures across the top show games owned, imported, with updates on GOG, and importing.
- Filters narrow the list to games not yet imported, games with updates, imported games, or games importing now.
- Each game shows the version and download size of the Windows installer an import would use. A game whose installer on GOG is newer than the one imported is marked **Update available**, with both versions side by side.
- Each row has its own **Import**, **Update** or **Open game** button.
- Selecting games brings up a bar with the total download size, the installer language and the storage location, and notes which selected games will be updated in place.
- Accounts that need to sign in again are called out at the top of the page.

Versions and sizes are read from GOG in the background, four games at a time, starting with games you've already imported. They're kept for an hour, so with a large library the columns fill in over the first minute or so after the page opens.

#### Imports
Running imports get a card with a bar for each stage (looking up, downloading, extracting, packaging, importing), progress, download speed and time left. Queued imports are listed in the order they'll start, with the next one marked, next to how many import slots are in use. Finished imports move to a history table with the result, any warnings or error, when they finished and how long they took.

#### Accounts
Each linked account gets a card with its game count, when its library was last read, a **Refresh library** button and **Unlink**. Accounts that GOG no longer accepts are highlighted with the reason. Linking an account is laid out as three numbered steps, and the paste box tells you right away whether the address you pasted contains a sign-in code.

#### Settings
Settings are grouped into **Imports**, **Defaults in the library** and **Packages**, each with an explanation beside it.

### Upload Offline Installers
A new **Upload** page imports a GOG offline installer for Windows that you've already downloaded with no linked account needed. Drop in the setup `.exe` and `.bin` files that came with it. Once the `.exe` is uploaded, the page reads its metadata and prompts for any missing `.bin` file. **Import** unlocks once every part has been uploaded.

The game is identified from the installer itself, so a game previously imported from GOG is updated rather than added again. An uploaded installer is kept until its import succeeds, so a failed import can be retried without uploading it again. Uploads that nothing refers to any more are deleted a day later, the next time the server starts.

### Default Redistributables
**Settings → Packages → Redistributables** picks redistributables already on your server, such as DirectX or the Visual C++ runtimes, to link to every game an import adds or updates, so they're installed alongside it.

### Shorter Install Scripts
Install scripts no longer translate the installer's entire compiled script into PowerShell. That produced thousands of lines of wizard pages, progress bars and Galaxy notifications, most of which failed when run. The plugin now picks out only the changes the installer makes to the machine: registry and INI writes, and files and folders created, copied, moved or deleted. Each one becomes a line of plain PowerShell, and the script no longer needs a helper module embedded in it.

Deletions and moves are only kept when they stay inside the game's folder. Anything the plugin can't carry over safely, such as running a program, creating a shortcut or deleting registry data, is listed in a comment at the end of the script, and the import adds a warning so you know to review it.

### Cleaner Version Numbers
GOG adds its build number to installer versions, as in `2.0b (17798)`. That's now stripped, so games are imported as version `2.0b`. The same cleaned version is used to tell whether GOG has an update, so a new build of the same version isn't reported as an update.

### Changelog

**Library**
- Added: Installer version and download size for each game
- Added: **Update available** for imported games with a newer installer on GOG
- Added: Filters for not imported, updates, imported and importing
- Added: Summary figures for owned, imported, updates and importing
- Added: Per-game **Import**, **Update** and **Open game** buttons
- Added: Selection bar with download size, installer language and storage location
- Changed: Accounts that need to sign in again are shown as alerts with a link to sign in

**Imports**
- Added: Stage bar, download speed and time left for running imports
- Added: Queue order, and how many import slots are in use
- Changed: Finished imports move to a history table showing how long each took

**Accounts**
- Added: Game count, when the library was last read, and **Refresh library** for each account
- Added: Check for a sign-in code as you paste
- Changed: Linking is laid out as numbered steps

**Upload**
- Added: **Upload** page for importing installers you've already downloaded
- Added: Reads the uploaded installer and lists any `.bin` files still missing
- Added: Unused uploads are deleted after a day

**Packaging**
- Added: Default redistributables linked to every imported game
- Changed: Install scripts only carry over the changes the installer makes, in plain PowerShell
- Changed: Changes left out of the install script are listed at its end and reported as a warning
- Changed: GOG's build number is removed from imported versions

**Plugin**
- Changed: Requires LANCommander 2.2.0 or later
- Changed: Settings, accounts and history are kept in the plugin's own `Data` folder; see **Upgrading from 1.0.1** above
- Changed: New package icon
- Fixed: Plugin pages failing to load on LANCommander 2.2.0-rc.1 and later ([#1](https://github.com/LANCommander/LANCommander.Plugins.GOG/issues/1))
