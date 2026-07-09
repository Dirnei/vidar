namespace Vidar.Core.Messages;

/// <summary>
/// Ask the Samsung worker to probe a Tizen TV at <paramref name="Host"/>: read its identity from
/// REST /api/v2/, open a pairing WebSocket so the TV shows its "Allow" prompt, capture the pairing
/// token the user grants, and publish it as a discovered device. Mirrors
/// <see cref="DiscoverBambuDevice"/> — a local, add-by-IP discovery with the host holding no
/// vendor-specific logic.
/// </summary>
public sealed record DiscoverSamsungDevice(string Host);
