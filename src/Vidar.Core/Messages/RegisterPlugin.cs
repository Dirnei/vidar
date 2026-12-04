using Akka.Actor;
using Vidar.Core.Plugins;

namespace Vidar.Core.Messages;

// Manifest is nullable so a worker built before manifests existed still registers; the host then
// keeps whatever manifest it last persisted for that plugin.
// ManifestOnly marks a running plugin re-announcing its manifest: the host stores it and does not
// answer with PluginRegistered (which would re-register every device).
public sealed record RegisterPlugin(string PluginId, IActorRef PluginActor, PluginManifest? Manifest = null,
    bool ManifestOnly = false);

/// <summary>
/// Plugin → host: store a patch to the plugin's own settings (tokens, device lists, …). The host
/// removes <paramref name="Remove"/>, applies <paramref name="Set"/>, applies
/// <paramref name="Enabled"/> when given, and answers the plugin with
/// <see cref="IntegrationConfigChanged"/> carrying the result. Values are never logged.
/// </summary>
public sealed record UpdatePluginSettings(
    string PluginId,
    Dictionary<string, string> Set,
    List<string>? Remove = null,
    bool? Enabled = null);

public sealed record PluginRegistered(
    string PluginId,
    bool Enabled,
    Dictionary<string, string> Settings,
    List<RegisterDeviceForPolling> Registrations);
