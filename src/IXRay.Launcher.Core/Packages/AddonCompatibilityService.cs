using IXRay.Launcher.Core.Launching;

namespace IXRay.Launcher.Core.Packages;

internal static class AddonCompatibilityService
{
    internal static void Mount(ManagedFiles files, string addons, string runtimeAddons,
        IReadOnlyList<InstalledAddon>? activeAddons, CancellationToken token)
    {
        var shared = (activeAddons ?? []).Where(addon => addon.IsEnabled && addon.SharedPayload is not null)
            .ToDictionary(addon => addon.Directory, addon => addon.ContentDirectory, StringComparer.OrdinalIgnoreCase);
        if (shared.Count == 0)
        {
            DirectoryJunction.Create(runtimeAddons, addons);
            return;
        }

        Directory.CreateDirectory(runtimeAddons);
        foreach (var directory in Directory.EnumerateDirectories(addons))
        {
            token.ThrowIfCancellationRequested();
            var source = shared.GetValueOrDefault(directory) ?? directory;
            if (source != directory) files.RequireOwned(Path.Combine(source, ".check"));
            DirectoryJunction.Create(Path.Combine(runtimeAddons, Path.GetFileName(directory)), source);
        }
    }
}
