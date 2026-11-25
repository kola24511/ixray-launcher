using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

internal sealed record PreparedAddonPatch(string Name, IReadOnlyDictionary<string, string> Replacements);

internal sealed class AddonCompatibilityService(HttpClient http, string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);

    public async Task<IReadOnlyList<PreparedAddonPatch>> PrepareAsync(GameProfile profile, IReadOnlyList<AddonCompatibilityPatch> rules,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var candidates = rules.Where(rule => rule.GameId.Equals(profile.GameId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length == 0) return [];

        var active = new AddonService(http, dataDirectory).GetInstalled(profile).Where(addon => addon.IsEnabled).ToArray();
        var prepared = new List<PreparedAddonPatch>();
        var cache = new AddonCacheService(http, dataDirectory);
        foreach (var rule in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requirements = rule.Requires.Select(requirement => active.FirstOrDefault(addon =>
                addon.PackageId.Equals(requirement.PackageId, StringComparison.OrdinalIgnoreCase)
                && addon.Version == requirement.Version)).OfType<InstalledAddon>().ToArray();
            if (requirements.Length != rule.Requires.Count) continue;

            progress?.Report(new(L("PreparingCompatibilityPatch") + rule.Name));
            var id = "ixray-launcher-patch-" + AddonNames.Hash(rule.Id.ToLowerInvariant());
            var package = new PackageInfo { Id = id, Name = rule.Name, FolderName = id };
            var version = new PackageVersion { Version = rule.Source.Sha256 };
            var platform = new PackagePlatform { GameId = profile.GameId, Sources = [rule.Source] };
            var payload = await cache.PrepareAsync(package, version, platform, progress, cancellationToken);
            prepared.Add(new(rule.Name, GetReplacements(payload.Directory, requirements, profile.GameId, rule.Name)));
        }
        return prepared;
    }

    private IReadOnlyDictionary<string, string> GetReplacements(string payload, InstalledAddon[] requirements, string gameId, string name)
    {
        if (AddonPayload.GetMarkerRoots(payload) is not [""])
            throw (L("InvalidCompatibilityPatchContents") + name).AsException(message => new IOException(message));

        var components = requirements.SelectMany(addon => GetComponents(addon.ContentDirectory, gameId)).ToArray();
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(payload, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(payload, file);
            if (relative.Equals("addon.init", StringComparison.OrdinalIgnoreCase)) continue;

            var originals = components.Select(component => Path.Combine(component, relative)).Where(File.Exists).ToArray();
            if (originals.Length == 0)
                throw L("CompatibilityPatchTargetMissing", name, relative).AsException(message => new IOException(message));
            foreach (var original in originals)
            {
                files.RequireOwned(original);
                replacements[original] = file;
            }
        }
        if (replacements.Count == 0) throw (L("InvalidCompatibilityPatchContents") + name).AsException(message => new IOException(message));
        return replacements;
    }

    private static IEnumerable<string> GetComponents(string directory, string gameId)
    {
        foreach (var root in AddonPayload.GetMarkerRoots(directory))
        {
            var component = Path.Combine(directory, root);
            using var reader = File.OpenText(Path.Combine(component, "addon.init"));
            var metadata = AddonImportMetadata.Read(reader);
            if (metadata.Platforms.Count == 0 || metadata.Platforms.Contains(gameId, StringComparer.Ordinal))
                yield return component;
        }
    }

    internal static async Task MountAsync(ManagedFiles files, string addons, string runtimeAddons,
        IReadOnlyList<PreparedAddonPatch> patches, IProgress<LaunchProgress>? progress, CancellationToken token,
        IReadOnlyList<InstalledAddon>? activeAddons = null)
    {
        var shared = (activeAddons ?? []).Where(addon => addon.IsEnabled && addon.SharedPayload is not null)
            .ToDictionary(addon => addon.Directory, addon => addon.ContentDirectory, StringComparer.OrdinalIgnoreCase);
        if (patches.Count == 0 && shared.Count == 0)
        {
            DirectoryJunction.Create(runtimeAddons, addons);
            return;
        }

        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var patch in patches)
        {
            progress?.Report(new(L("ApplyingCompatibilityPatch") + patch.Name));
            foreach (var (original, source) in patch.Replacements)
                if (!replacements.TryAdd(original, source))
                    throw (L("CompatibilityPatchesReplaceTheSameFile") + Path.GetFileName(original)).AsException(message => new IOException(message));
        }

        await MountDirectoryAsync(addons, runtimeAddons);

        async Task MountDirectoryAsync(string from, string to)
        {
            token.ThrowIfCancellationRequested();
            // Only the directories containing overridden files need to be materialized.
            Directory.CreateDirectory(to);
            foreach (var directory in Directory.EnumerateDirectories(from))
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(to, Path.GetFileName(directory));
                var source = shared.GetValueOrDefault(directory) ?? directory;
                if (source != directory) files.RequireOwned(Path.Combine(source, ".check"));
                if (replacements.Keys.Any(original => ManagedFiles.IsWithin(original, source)))
                    await MountDirectoryAsync(source, target);
                else
                    DirectoryJunction.Create(target, source);
            }
            foreach (var original in Directory.EnumerateFiles(from))
            {
                var source = replacements.GetValueOrDefault(original) ?? original;
                await files.CopyFileAsync(source, Path.Combine(to, Path.GetFileName(original)), token);
            }
        }
    }
}

