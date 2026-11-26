using System.Diagnostics;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed record LaunchDiagnostics(string GamePath, string? EnginePath, string? BinariesPath,
    string? ExecutablePath, string? GamedataPath, string? FsConfigPath, IReadOnlyList<LocalizedText> Issues)
{
    public IReadOnlyList<LaunchAddonDiagnostic> Addons { get; init; } = [];
}

public sealed record LaunchAddonDiagnostic(string Name, string? SourcePath, string RuntimePath, LocalizedText Status, bool HasIssue);

public sealed class GameLaunchService(HttpClient http, string dataDirectory)
{
    public static LocalizedText? CheckLocalBuildConfiguration(GameProfile profile, LocalEngineBuild build)
    {
        try
        {
            var gameFiles = GetBuildGameFiles(profile, build);
            ProfileEnvironmentService.RequireBinaries(build.BinariesPath, profile.GameId);
            ProfileEnvironmentService.ResolveFsConfig(build.BinariesPath, gameFiles.FsConfigPath, localBuild: true, profile.GameId);
            var gamedata = ProfileEnvironmentService.ResolveGamedata(profile, build.BinariesPath, localBuild: true, gameFiles.GamedataPath);
            ProfileEnvironmentService.RequireGamedataDirectory(gamedata);
            return null;
        }
        catch (Exception exception) when (IsFileCheckFailure(exception))
        {
            return Describe(exception);
        }
    }

    private static bool IsFileCheckFailure(Exception exception)
        => exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    public LaunchDiagnostics Check(GameProfile profile, EngineRelease? release, LocalEngineBuild? localBuild,
        IReadOnlyList<PackageInfo>? packages = null)
    {
        var issues = new List<LocalizedText>();
        var environment = new ProfileEnvironmentService(dataDirectory);
        string? engineRoot = null;
        string? binaries = null;
        string? executable = null;
        string? gamedata = null;
        string? config = null;
        var addons = new List<LaunchAddonDiagnostic>();

        if (!ProfileEnvironmentService.SupportsGame(profile.GameId))
        {
            issues.Add(L("LaunchingThisGameIsNotSupportedYet"));
            return new(profile.GamePath, null, null, null, null, null, issues);
        }

        CheckFiles(() => ProfileEnvironmentService.ResolveGameArchives(environment.ResolveOriginalGame(profile)));
        CheckFiles(() => InspectAddons(Path.GetFullPath(environment.GetRuntimeDirectory(profile))));
        CheckFiles(() =>
        {
            localBuild = ResolveLocalBuild(profile, localBuild);
            if (localBuild is not null)
            {
                var gameFiles = GetBuildGameFiles(profile, localBuild);
                engineRoot = localBuild.BinariesPath;
                InspectEngineFiles(engineRoot, gameFiles);
                return;
            }

            var selected = RequireRelease(profile, release);
            var enginePackages = new EnginePackageService(http, dataDirectory);
            engineRoot = enginePackages.GetPackageDirectory(selected);
            if (enginePackages.IsPrepared(selected))
                InspectEngineFiles(engineRoot, null);
            else
                issues.Add(L("LaunchCheckDownloadEngine", selected.Tag));
        });

        return new(profile.GamePath, engineRoot, binaries, executable, gamedata, config, issues) { Addons = addons };

        void InspectAddons(string runtime)
        {
            var active = Path.Combine(Path.GetDirectoryName(runtime)!, "addons");
            var files = new ManagedFiles(dataDirectory);
            files.RequireOwned(Path.Combine(active, ".check"));
            if (!Directory.Exists(active)) return;

            var service = new AddonService(http, dataDirectory);
            foreach (var directory in Directory.EnumerateDirectories(active).Order(StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(directory);
                var runtimePath = Path.Combine(runtime, "ixr_addons", name);
                string? sourcePath = null;
                try
                {
                    files.RequireOwned(Path.Combine(directory, ".check"));
                    var addon = service.ReadInstalledAddon(directory, enabled: true);
                    sourcePath = Path.GetFullPath(addon?.ContentDirectory ?? directory);
                    if (addon is not null && packages?.FirstOrDefault(package =>
                            package.Id.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase))?.Name is { Length: > 0 } title)
                        name = title;

                    if (!Directory.Exists(sourcePath))
                    {
                        addons.Add(new(name, sourcePath, runtimePath, L("LaunchAddonSourceMissing"), true));
                        continue;
                    }

                    var components = AddonPayload.ReadComponents(sourcePath).ToArray();
                    var matching = components.Count(component => component.Metadata.SupportsGame(profile.GameId));
                    var status = components.Length == 0 ? L("LaunchAddonMarkerMissing")
                        : matching == 0 ? L("LaunchAddonOtherGame", components.Length)
                        : L("LaunchAddonMarkerFound", components.Length, matching);
                    addons.Add(new(name, sourcePath, runtimePath, status, matching == 0));
                }
                catch (Exception exception) when (IsFileCheckFailure(exception))
                {
                    addons.Add(new(name, sourcePath, runtimePath, Describe(exception), true));
                }
            }
        }

        void InspectEngineFiles(string enginePath, LocalEngineGameFiles? gameFiles)
        {
            CheckFiles(() =>
            {
                binaries = ProfileEnvironmentService.RequireBinaries(enginePath, profile.GameId);
                executable = Path.Combine(binaries, LocalBuildImportService.ExecutableName(binaries, profile.GameId));
            });

            CheckFiles(() =>
            {
                config = ProfileEnvironmentService.ResolveFsConfig(enginePath, gameFiles?.FsConfigPath, gameFiles is not null, profile.GameId);
                if (config is null)
                    issues.Add(L("BuildMissingFsgame"));
                else
                    ProfileEnvironmentService.BuildFsConfigLines(File.ReadAllLines(config));
            });

            CheckFiles(() =>
            {
                gamedata = ProfileEnvironmentService.ResolveGamedata(profile, enginePath, gameFiles is not null, gameFiles?.GamedataPath);
                ProfileEnvironmentService.RequireGamedataDirectory(gamedata);
            });
        }

        void CheckFiles(Action check)
        {
            try { check(); }
            catch (Exception exception) when (IsFileCheckFailure(exception))
            {
                issues.Add(Describe(exception));
            }
        }
    }

    private LocalEngineBuild? ResolveLocalBuild(GameProfile profile, LocalEngineBuild? localBuild)
        => profile.ActionsEngine is { } build ? CachedActionsEngine.Resolve(build, dataDirectory) : localBuild;

    private static LocalEngineGameFiles GetBuildGameFiles(GameProfile profile, LocalEngineBuild build)
        => build.GetGameFiles(profile.GameId)
            ?? throw L("TheLocalBuildIsForADifferentGame").AsException(message => new InvalidDataException(message));

    private static EngineRelease RequireRelease(GameProfile profile, EngineRelease? release)
        => release is not null && release.GameId == profile.GameId ? release
            : throw L("CompatibleEngineReleaseMissing").AsException(message => new InvalidDataException(message));
    public async Task<GameSession> StartAsync(GameProfile profile, EngineRelease? release, LocalEngineBuild? localBuild,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default,
        IReadOnlyList<PackageInfo>? packages = null, ProfileSaveFile? save = null,
        IReadOnlyList<AddonCompatibilityPatch>? compatibilityPatches = null,
        Func<SaveAddonMismatch, CancellationToken, Task<bool>>? confirmSaveAddons = null)
    {
        if (!ProfileEnvironmentService.SupportsGame(profile.GameId)) throw L("LaunchingThisGameIsNotSupportedYet").AsException(message => new InvalidDataException(message));
        var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var profileDirectory = new ProfileEnvironmentService(dataDirectory).GetProfileDirectory(profile);
        var log = Path.Combine(profileDirectory, "launch.log");
        void Log(string message) => File.AppendAllText(log, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        try
        {
            Log($"Preparing profile {profile.Id}; original game {profile.GamePath}");
            localBuild = ResolveLocalBuild(profile, localBuild);
            if (profile.ActionsEngine is { } build)
                Log($"GitHub Actions #{build.RunNumber}; commit {build.Commit}");
            var engineScope = ProfileEngineScope.ForEngine(profile, release, localBuild);
            var saves = engineScope is null ? null : new ProfileSaves(dataDirectory, engineScope);
            var addonService = new AddonService(http, dataDirectory);
            var installed = addonService.GetInstalled(profile);
            string? saveArgument = null;
            if (save is not null)
            {
                if (saves is null) throw L("SaveOutsideSelectedEngine").AsException(message => new IOException(message));
                saveArgument = saves.GetStartArgument(profile, save);
                if (saves.CompareAddons(profile, save, installed, packages) is { } mismatch)
                {
                    if (confirmSaveAddons is null)
                        throw L("SaveAddonConfirmationRequired").AsException(message => new IOException(message));
                    if (!await confirmSaveAddons(mismatch, cancellationToken))
                        throw new OperationCanceledException(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            var activeAddons = addonService.ValidateForLaunch(profile, localBuild?.Version ?? release?.Version ?? "", packages, installed);
            string engineRoot;
            LocalEngineGameFiles? gameFiles = null;
            if (localBuild is not null)
            {
                gameFiles = GetBuildGameFiles(profile, localBuild);
                engineRoot = localBuild.BinariesPath;
                Log($"Local engine {localBuild.Name} {localBuild.Version}; binaries {engineRoot}; gamedata {gameFiles.GamedataPath}; LTX {gameFiles.FsConfigPath}");
            }
            else
            {
                var selected = RequireRelease(profile, release);
                Log($"Release {selected.Tag}; {selected.DownloadUrl}");
                engineRoot = await new EnginePackageService(http, dataDirectory).PrepareAsync(selected, progress, cancellationToken);
            }
            var patches = await new AddonCompatibilityService(http, dataDirectory)
                .PrepareAsync(profile, compatibilityPatches ?? [], progress, cancellationToken);
            foreach (var patch in patches) Log($"Compatibility patch: {patch.Name}");
            var runtime = await new ProfileEnvironmentService(dataDirectory).PrepareAsync(profile, engineRoot, patches,
                localBuild is not null, gameFiles?.FsConfigPath, progress, cancellationToken, gameFiles?.GamedataPath,
                activeAddons: activeAddons, engineScope: engineScope);
            cancellationToken.ThrowIfCancellationRequested();
            var binaries = Path.Combine(runtime, "bin");
            var executable = Path.Combine(binaries, LocalBuildImportService.ExecutableName(binaries, profile.GameId));
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = runtime,
                UseShellExecute = true
            };
            if (saveArgument is not null && save is not null)
            {
                startInfo.ArgumentList.Add("-start");
                startInfo.ArgumentList.Add(saveArgument);
                Log($"Loading save {save.Name}");
            }

            Action? recordSaveAddons = null;
            if (saves is not null)
            {
                try { recordSaveAddons = saves.CaptureAddonHistory(profile, activeAddons, packages); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Log($"Could not capture save add-on history: {error.Message}");
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            Log($"Starting {executable}; working directory {runtime}");
            progress?.Report(new(L("LaunchingGame"), 100));
            var process = Process.Start(startInfo) ?? throw L("WindowsDidNotReturnAGameProcess").AsException(message => new IOException(message));
            try
            {
                lease.MarkStarted(process);
                Log($"Started process {process.Id}");
                var logDirectory = new ProfileLogs(dataDirectory).GetEngineDirectory(profile, engineScope);
                return new GameSession(process, runtime, logDirectory, lease, recordSaveAddons);
            }
            catch
            {
                // A game whose identity could not be recorded must not outlive an untracked launch.
                if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
                process.Dispose();
                throw;
            }
        }
        catch (Exception exception)
        {
            try { Log(exception.ToString()); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            lease.Dispose();
            throw;
        }
    }
}
