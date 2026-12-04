using Akka.Actor;
using Vidar.Core.Plugins;

namespace Vidar.Core.Messages;

// Manifest is nullable so a worker built before manifests existed still registers; the host then
// keeps whatever manifest it last persisted for that plugin.
public sealed record RegisterPlugin(string PluginId, IActorRef PluginActor, PluginManifest? Manifest = null);

public sealed record PluginRegistered(
    string PluginId,
    bool Enabled,
    Dictionary<string, string> Settings,
    List<RegisterDeviceForPolling> Registrations);
