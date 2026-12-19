using System.Management.Automation.Language;
using System.Text;
using LANCommander.GOG.Gog;
using LANCommander.GOG.Inno.Streams;
using LANCommander.GOG.Inno.Versioning;
using LANCommander.GOG.Manifest;
using LANCommander.GOG.Packaging;
using LANCommander.SDK.Enums;
using Ps = System.Management.Automation.PowerShell;

namespace LANCommander.GOG.Tests;

/// <summary>
/// The scripts that install a GOG game on both platforms, run in PowerShell with the fork's
/// Invoke-InPrefix stood in for.
/// </summary>
public class PlatformScriptTests : IDisposable
{
    private readonly string _install = Directory.CreateTempSubdirectory("gog-scripts-").FullName;

    public void Dispose() => Directory.Delete(_install, recursive: true);

    private static RegistryEntry Registry(
        RegistryRoot root, string key, string name, RegistryValueType type, string data,
        RegistryEntryOptions options = RegistryEntryOptions.None) =>
        new(root, key, name, type, data, 0, options, EntryConditions.None);

    private static readonly RegistryEntry[] Entries =
    [
        Registry(RegistryRoot.LocalMachine, @"SOFTWARE\GOG.com\Games\1207658930", "path", RegistryValueType.String, @"{app}"),
        Registry(RegistryRoot.LocalMachine, @"SOFTWARE\GOG.com\Games\1207658930", "exe", RegistryValueType.String, @"{app}\Pod.exe"),
        Registry(RegistryRoot.LocalMachine, @"SOFTWARE\GOG.com\Games\1207658930", "build", RegistryValueType.DWord, "599924"),
        Registry(RegistryRoot.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Drivers32", "vidc.iv50", RegistryValueType.String, "ir50_32.dll"),
        Registry(RegistryRoot.CurrentUser, @"Software\Ubi Soft\Pod", "Quote", RegistryValueType.String, "say \"hi\""),
        Registry(RegistryRoot.LocalMachine, @"SOFTWARE\Native64", "x", RegistryValueType.String, "y", RegistryEntryOptions.Bit64),
        Registry(RegistryRoot.CurrentUser, @"Software\Pod", "Expand", RegistryValueType.ExpandString, @"{app}\data"),
        Registry(RegistryRoot.CurrentUser, @"Software\Pod", "List", RegistryValueType.MultiString, "a\0b\0"),
        Registry(RegistryRoot.CurrentUser, @"Software\Pod", "", RegistryValueType.String, "default"),
    ];

    private static readonly ExternalFilesResult External = new(
        [ExternalFiles.Targets.First(t => t.Folder == "sys"), ExternalFiles.Targets.First(t => t.Folder == "commonappdata")],
        Files: 3,
        Bytes: 1000,
        Unsupported: ["{group}"]);

    [Fact]
    public void Linux_writes_the_registry_into_the_prefix_with_the_game_folder_as_wine_sees_it()
    {
        var script = LinuxScriptComposer.ComposeBeforeStart(Manifest(Entries), ScriptEffects.None, "setup.exe", ExternalFilesResult.None)!;

        Assert.Equal(RuntimePlatform.Linux, script.Platforms);
        Assert.Equal(ScriptType.BeforeStart, script.Type);
        AssertParses(script.Contents);

        var calls = Run(script.Contents);
        var reg = File.ReadAllText(Path.Combine(_install, LinuxScriptComposer.RegistryFileName), Encoding.Unicode);
        var folder = "Z:" + _install.Replace('/', '\\').Replace("\\", "\\\\");

        Assert.Equal([$"-RegFile {_install}/{LinuxScriptComposer.RegistryFileName} -Once"], calls);
        Assert.StartsWith("Windows Registry Editor Version 5.00", reg.TrimStart('\uFEFF'));

        // Both views for HKLM\SOFTWARE, the game folder swapped in, escaping right
        Assert.Contains(@"[HKEY_LOCAL_MACHINE\SOFTWARE\GOG.com\Games\1207658930]", reg);
        Assert.Contains(@"[HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\GOG.com\Games\1207658930]", reg);
        Assert.Contains($"\"path\"=\"{folder}\"", reg);
        Assert.Contains($"\"exe\"=\"{folder}\\\\Pod.exe\"", reg);
        Assert.Contains("\"build\"=dword:00092774", reg);
        Assert.Contains(@"[HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Windows NT\CurrentVersion\Drivers32]", reg);
        Assert.Contains("\"vidc.iv50\"=\"ir50_32.dll\"", reg);
        Assert.Contains("\"Quote\"=\"say \\\"hi\\\"\"", reg);
        Assert.Contains("@=\"default\"", reg);
        Assert.Contains("\"List\"=hex(7):61,00,00,00,62,00,00,00,00,00", reg);
        Assert.Contains("\"Expand\"=hex(2):5a,00", reg);

        // A 64-bit key stays out of WOW6432Node; HKCU has no second view
        Assert.Contains(@"[HKEY_LOCAL_MACHINE\SOFTWARE\Native64]", reg);
        Assert.DoesNotContain(@"Wow6432Node\Native64", reg);
        Assert.DoesNotContain(@"Wow6432Node\Ubi", reg);
    }

    [Fact]
    public void Linux_copies_files_from_outside_the_game_folder_into_the_prefix_once()
    {
        var script = LinuxScriptComposer.ComposeBeforeStart(Manifest([]), ScriptEffects.None, "setup.exe", External)!;
        Directory.CreateDirectory(Path.Combine(_install, ExternalFiles.Root));

        var calls = Run(script.Contents);

        Assert.Equal(
            [$"{_install}/{ExternalFiles.Root}/sys.bat -Once", $"{_install}/{ExternalFiles.Root}/commonappdata.bat -Once"],
            calls);

        var from = "Z:" + _install.Replace('/', '\\') + "\\" + ExternalFiles.Root;
        var sys = File.ReadAllText(Path.Combine(_install, ExternalFiles.Root, "sys.bat"));
        var data = File.ReadAllText(Path.Combine(_install, ExternalFiles.Root, "commonappdata.bat"));

        Assert.Equal(
            "@echo off\r\n" +
            $"if exist \"%WINDIR%\\SysWOW64\\\" (xcopy \"{from}\\sys\" \"%WINDIR%\\SysWOW64\" /E /I /D /Y /Q) " +
            $"else (xcopy \"{from}\\sys\" \"%WINDIR%\\System32\" /E /I /D /Y /Q)\r\n",
            sys);
        Assert.Equal($"@echo off\r\nxcopy \"{from}\\commonappdata\" \"%ProgramData%\" /E /I /D /Y /Q\r\n", data);
    }

    [Fact]
    public void Linux_install_makes_the_ini_changes_inside_the_game_folder()
    {
        var manifest = Manifest([]) with
        {
            IniEntries =
            [
                new IniEntry(@"{app}\Config\game.ini", "Video", "Width", "1024", EntryConditions.None),
                new IniEntry(@"{win}\win.ini", "Pod", "Path", "{app}", EntryConditions.None),
            ],
        };

        var script = LinuxScriptComposer.ComposeInstall(manifest, ScriptEffects.None, "setup.exe")!;

        Assert.Equal(RuntimePlatform.Linux, script.Platforms);
        Assert.False(script.RequiresAdmin);
        Assert.Contains("# Left out of this script:", script.Contents);
        AssertParses(script.Contents);

        Run(script.Contents);

        Assert.Equal(["[Video]", "Width=1024"], File.ReadAllLines(Path.Combine(_install, "Config", "game.ini")));
    }

    [Fact]
    public void Windows_install_never_empties_an_existing_key_and_writes_both_views()
    {
        var script = InstallScriptComposer.Compose(Manifest(Entries), ScriptEffects.None, "setup.exe", External)!;

        Assert.True(script.RequiresAdmin);
        AssertParses(script.Contents);

        // New-Item -Force on an existing key would empty it - Drivers32 above all
        Assert.Contains("if (-not (Test-Path -LiteralPath $key)) { $null = New-Item -Path $key -Force }", script.Contents);
        Assert.DoesNotContain("$null = New-Item -Path 'HKLM", script.Contents);
        Assert.Contains("Get-GogRegistryKeys -Path 'HKLM:\\SOFTWARE\\Native64' -View '64'", script.Contents);
        Assert.Contains("Copy-GogExternalFiles -From (Join-Path $InstallDirectory '.gog-extra/sys')", script.Contents);
        Assert.Contains("SysWOW64", script.Contents);

        // The default value is "(default)" to Set-ItemProperty, which refuses an empty name
        Assert.Contains("Set-ItemProperty -Path $key -Name '(default)' -Type String -Value 'default'", script.Contents);

        // The view logic itself, without a registry to write to
        var keys = Function(script.Contents, "Get-GogRegistryKeys")
            .Replace("if (-not (Test-Path -LiteralPath $key)) { $null = New-Item -Path $key -Force }", "");

        Assert.Equal(
            ["HKLM:\\SOFTWARE\\GOG.com", "HKLM:\\SOFTWARE\\WOW6432Node\\GOG.com"],
            Invoke(keys + "\nGet-GogRegistryKeys -Path 'HKLM:\\SOFTWARE\\GOG.com'"));
        Assert.Equal(["HKLM:\\SOFTWARE\\X"], Invoke(keys + "\nGet-GogRegistryKeys -Path 'HKLM:\\SOFTWARE\\X' -View '64'"));
        Assert.Equal(["HKLM:\\SOFTWARE\\WOW6432Node\\X"], Invoke(keys + "\nGet-GogRegistryKeys -Path 'HKLM:\\SOFTWARE\\X' -View '32'"));
        Assert.Equal(["HKLM:\\SOFTWARE\\WOW6432Node\\X"], Invoke(keys + "\nGet-GogRegistryKeys -Path 'HKLM:\\SOFTWARE\\WOW6432Node\\X'"));
        Assert.Equal(["HKCU:\\Software\\X"], Invoke(keys + "\nGet-GogRegistryKeys -Path 'HKCU:\\Software\\X'"));
    }

    [Fact]
    public void All_scripts_come_with_their_platforms()
    {
        var scripts = InstallScriptComposer.ComposeAll(Manifest(Entries), ScriptEffects.None, "setup.exe", External);

        Assert.Equal(
            [("Install (Windows)", RuntimePlatform.Windows), ("Before Start (Linux)", RuntimePlatform.Linux)],
            scripts.Select(script => (script.Name, script.Platforms)));
    }

    [Theory]
    [InlineData(@"game.exe", "{InstallDir}/game.exe")]
    [InlineData(@"bin\x64\game.exe", "{InstallDir}/bin/x64/game.exe")]
    [InlineData(@"{app}\bin\game.exe", "{InstallDir}/bin/game.exe")]
    [InlineData(@".\game.exe", "{InstallDir}/game.exe")]
    [InlineData(@"", "{InstallDir}")]
    public void Action_paths_work_on_both_platforms(string path, string expected) =>
        Assert.Equal(expected, GameManifestMapper.InGameFolder(path));

    [Fact]
    public void A_pe_header_tells_32_from_64_bit()
    {
        var path = Path.Combine(_install, "x.dll");

        File.WriteAllBytes(path, Pe(PeMachine.Amd64));
        Assert.Equal(PeMachine.Amd64, PeMachine.Read(path));

        File.WriteAllBytes(path, Pe(PeMachine.I386));
        Assert.Equal(PeMachine.I386, PeMachine.Read(path));

        File.WriteAllText(path, "not a library");
        Assert.Equal(0, PeMachine.Read(path));
    }

    private static byte[] Pe(ushort machine)
    {
        var bytes = new byte[0x100];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        "PE\0\0"u8.ToArray().CopyTo(bytes, 0x80);
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        return bytes;
    }

    /// <summary>Runs a script as the launcher would on Linux, returning the calls made to Invoke-InPrefix.</summary>
    private List<string> Run(string script)
    {
        using var shell = Ps.Create();

        shell.Runspace.SessionStateProxy.SetVariable("InstallDirectory", _install);
        shell.AddScript("""
            $global:prefixCalls = [System.Collections.Generic.List[string]]::new()
            function Invoke-InPrefix {
                param([Parameter(Position = 0)][string] $FilePath, [string] $RegFile, [string[]] $ArgumentList, [switch] $Once)
                $call = if ($RegFile) { "-RegFile $RegFile" } else { $FilePath }
                if ($ArgumentList) { $call += ' ' + ($ArgumentList -join ' ') }
                if ($Once) { $call += ' -Once' }
                $global:prefixCalls.Add($call)
                0
            }
            """).Invoke();
        shell.Commands.Clear();

        shell.AddScript(script).Invoke();
        Assert.True(shell.Streams.Error.Count == 0, string.Join("\n", shell.Streams.Error));
        shell.Commands.Clear();

        return shell.AddScript("$global:prefixCalls").Invoke().Select(call => call.ToString()).ToList();
    }

    private static List<string> Invoke(string script)
    {
        using var shell = Ps.Create();

        var result = shell.AddScript(script).Invoke().Select(item => item.ToString()).ToList();
        Assert.True(shell.Streams.Error.Count == 0, string.Join("\n", shell.Streams.Error));

        return result;
    }

    private static string Function(string script, string name)
    {
        var start = script.IndexOf($"function {name} {{", StringComparison.Ordinal);
        var end = script.IndexOf("\n}", start, StringComparison.Ordinal);

        return script[start..(end + 2)];
    }

    private static void AssertParses(string script)
    {
        Parser.ParseInput(script, out _, out var errors);

        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(error => $"line {error.Extent.StartLineNumber}: {error.Message}")));
    }

    private static InstallerManifest Manifest(IReadOnlyList<RegistryEntry> registry) => new()
    {
        InnoVersion = new InnoVersion(5, 5, 7, Unicode: true),
        AppName = "Pod Gold",
        AppVerName = "Pod Gold 1.0",
        AppVersion = "1.0",
        AppId = "1207658930",
        Publisher = "Ubisoft",
        Copyright = string.Empty,
        PublisherUrl = string.Empty,
        DefaultDirectoryName = @"{pf}\GOG Games\Pod Gold",
        DefaultGroupName = "Pod Gold",
        UninstallDisplayIcon = string.Empty,
        Compression = PayloadCompression.Lzma1,
        SlicesPerDisk = 1,
        Directories = [],
        Files = [],
        Shortcuts = [],
        IniEntries = [],
        RegistryEntries = registry,
        RunEntries = [],
        DeleteEntries = [],
        Languages = [],
        SetupTypes = [],
        Components = [],
        Tasks = [],
        Scripts = new InstallerScripts
        {
            CompiledCode = [],
            LicenseText = string.Empty,
            InfoBeforeText = string.Empty,
            InfoAfterText = string.Empty,
        },
        Gog = null,
    };
}
