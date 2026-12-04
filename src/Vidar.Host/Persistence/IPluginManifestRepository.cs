using Vidar.Core.Plugins;

namespace Vidar.Host.Persistence;

// Last-known manifest per plugin. Written by PluginRegistryActor on registration and read by the
// applications API, so a stopped plugin still renders with its name, fields and actions.
public interface IPluginManifestRepository
{
    Task<Dictionary<string, PluginManifest>> GetAllAsync();
    Task<PluginManifest?> GetByIdAsync(string pluginId);
    Task UpsertAsync(string pluginId, PluginManifest manifest);
}
