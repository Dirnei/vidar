namespace Vidar.Communication.Samsung;

// Per-TV connection settings, recovered from RegisterDeviceForPolling.Settings (persisted on the
// DeviceConfiguration) so a restart reconnects without re-pairing. Token is the per-device secret.
public sealed record SamsungConfig(
    string Host,
    string DeviceId,   // NativeId = the TV's REST device.id
    string Mac,        // for Wake-on-LAN power-on
    string Token,      // pairing token captured from the on-TV "Allow" prompt
    string Model,
    string Name,
    bool FrameTv = false, // The Frame: art mode must be consulted to read power (SamsungArtMode)
    string ExtraApps = ""); // user-added "Name=appId" pairs, see SamsungAppCatalog.ParseExtra
