using System.Diagnostics.CodeAnalysis;
using Vidar.Core.Messages;

namespace Vidar.Core.Wire;

/// <summary>
/// The whole contract in one place: the versioned name of every message that crosses between a
/// plugin and the platform. Written out by hand on purpose. A name never follows from a class
/// name, so renaming or moving a record does not change the wire, and a message added without an
/// entry fails the contract tests instead of silently getting a derived name.
/// </summary>
public static class WireManifests
{
    private static readonly (string Manifest, Type Type)[] Table =
    [
        // Registration and plugin lifecycle
        ("RegisterPlugin.v1", typeof(RegisterPlugin)),
        ("PluginRegistered.v1", typeof(PluginRegistered)),
        ("PluginRejected.v1", typeof(PluginRejected)),
        ("UpdatePluginSettings.v1", typeof(UpdatePluginSettings)),
        ("IntegrationConfigChanged.v1", typeof(IntegrationConfigChanged)),
        ("RegisterDeviceForPolling.v1", typeof(RegisterDeviceForPolling)),
        ("RouteToPlugin.v1", typeof(RouteToPlugin)),
        ("ApplicationStatusUpdate.v1", typeof(ApplicationStatusUpdate)),
        ("PluginHealthChanged.v1", typeof(PluginHealthChanged)),

        // Devices: discovery, state, commands, health
        ("DeviceDiscovered.v1", typeof(DeviceDiscovered)),
        ("DeviceManifestSnapshot.v1", typeof(DeviceManifestSnapshot)),
        ("DeviceCommand.v1", typeof(DeviceCommand)),
        ("DeviceStateUpdate.v1", typeof(DeviceStateUpdate)),
        ("DeviceStateChanged.v1", typeof(DeviceStateChanged)),
        ("DeviceOffline.v1", typeof(DeviceOffline)),
        ("DeviceUnhealthy.v1", typeof(DeviceUnhealthy)),
        ("DeviceHealthy.v1", typeof(DeviceHealthy)),
        ("DeviceHealthChanged.v1", typeof(DeviceHealthChanged)),
        ("ThresholdEvent.v1", typeof(ThresholdEvent)),

        // Requests the platform relays to a plugin, and their answers
        ("InvokePluginAction.v1", typeof(InvokePluginAction)),
        ("PluginActionResult.v1", typeof(PluginActionResult)),
        ("CaptureSnapshot.v1", typeof(CaptureSnapshot)),
        ("SnapshotResult.v1", typeof(SnapshotResult)),
        ("DeviceResourceRequest.v1", typeof(DeviceResourceRequest)),
        ("DeviceResourceResult.v1", typeof(DeviceResourceResult)),
        ("GetUiAsset.v1", typeof(GetUiAsset)),
        ("UiAssetChunk.v1", typeof(UiAssetChunk)),

        // Webhooks and OAuth
        ("RegisterWebhookListener.v1", typeof(RegisterWebhookListener)),
        ("UnregisterWebhookListener.v1", typeof(UnregisterWebhookListener)),
        ("WebhookRegistryStarted.v1", typeof(WebhookRegistryStarted)),
        ("WebhookReceived.v1", typeof(WebhookReceived)),
        ("WebhookHandled.v1", typeof(WebhookHandled)),
        ("OAuthCallbackReceived.v1", typeof(OAuthCallbackReceived)),
    ];

    // Manifests of an earlier version that are still read: name → the shape it was written in and
    // the function that turns that shape into today's message. An entry stays for one protocol
    // version after its replacement and is then removed. Empty while every message is at v1.
    private static readonly Dictionary<string, (Type Type, Func<object, IVidarWire> Upcast)> Retired = new();

    // Messages in Vidar.Core.Messages that only ever travel inside the host process and are
    // therefore not part of the contract. Listed so a new message has to be put in one of the two.
    private static readonly HashSet<Type> HostLocal =
    [
        typeof(AddThresholdRule),
        typeof(UpdateThresholdRule),
        typeof(RemoveThresholdRule),
        typeof(GetAllThresholdRules),
        typeof(AllThresholdRulesResponse),
        typeof(ConfigureDiscoveredDevice),
        // A part of PluginActionResult, never sent on its own.
        typeof(PluginActionNext),
    ];

    private static readonly Dictionary<string, Type> ByManifest = Table.ToDictionary(e => e.Manifest, e => e.Type);
    private static readonly Dictionary<Type, string> ByType = Table.ToDictionary(e => e.Type, e => e.Manifest);

    /// <summary>Every current manifest with its message type.</summary>
    public static IReadOnlyList<(string Manifest, Type Type)> All => Table;

    public static bool TryGetManifest(Type type, [NotNullWhen(true)] out string? manifest) =>
        ByType.TryGetValue(type, out manifest);

    public static bool TryGetType(string manifest, [NotNullWhen(true)] out Type? type) =>
        ByManifest.TryGetValue(manifest, out type);

    internal static bool TryGetRetired(string manifest, out (Type Type, Func<object, IVidarWire> Upcast) retired) =>
        Retired.TryGetValue(manifest, out retired);

    /// <summary>
    /// Message classes in <c>Vidar.Core.Messages</c> that are neither wire messages nor declared
    /// host-local. Always empty in a correct build (the contract tests assert it); nodes log it at
    /// start so a message that would silently fall back to the default serializer is visible.
    /// </summary>
    public static IReadOnlyList<Type> UnclassifiedMessageTypes() =>
        typeof(WireManifests).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false, IsNested: false, IsPublic: true }
                && t.Namespace == typeof(RegisterPlugin).Namespace
                && !typeof(IVidarWire).IsAssignableFrom(t)
                && !HostLocal.Contains(t))
            .ToList();
}
