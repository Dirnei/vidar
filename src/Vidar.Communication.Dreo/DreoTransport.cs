namespace Vidar.Communication.Dreo;

// With the dreo2mqtt sidecar the worker only reports Local (consuming the broker)
// or Offline (broker unreachable); the cloud connection lives entirely in the sidecar.
public enum DreoTransport { Local, Offline }

// Sent by DreoDeviceActor to its parent DreoBridgeActor whenever its own connection to the
// local MQTT broker changes, so the bridge (the actual PluginActorBase) can aggregate
// per-device broker connectivity into plugin-level health (ReportPluginHealthy/Unhealthy).
// This is the health-contract signal — distinct from the per-serial "application-status"
// (dreo/{serial}) publish that DreoDeviceActor already does for its own device tile.
// Public (not internal) so tests can exercise the bridge's aggregation directly.
public sealed record DreoDeviceTransportChanged(string Serial, DreoTransport Transport, string? Reason);
