using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Vidar.Host.Api;

/// <summary>
/// UI assets the host has pulled from plugins, kept in memory by plugin, asset name and content
/// version. An entry never changes (a changed asset has another version), so it is served for as
/// long as the host runs — also while the plugin that delivered it is stopped.
/// </summary>
public sealed class PluginUiAssetCache
{
    private readonly ConcurrentDictionary<(string PluginId, string Asset, string Version), byte[]> _entries = new();

    public bool TryGet(string pluginId, string asset, string version, out byte[] content) =>
        _entries.TryGetValue((pluginId, asset, version), out content!);

    public void Set(string pluginId, string asset, string version, byte[] content) =>
        _entries[(pluginId, asset, version)] = content;

    /// <summary>The version token of an asset: the first 16 hex characters of its SHA-256.</summary>
    public static string VersionOf(byte[] content) =>
        Convert.ToHexString(SHA256.HashData(content))[..16].ToLowerInvariant();
}
