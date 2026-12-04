using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Host.Persistence;

namespace Vidar.Host.Api;

// Serves the UI modules (device cards) plugins ship with their workers. The host holds none of
// them in its own build: it pulls a declared asset from the plugin over the cluster, chunk by
// chunk, keeps it in memory and serves it under an address that contains the asset's content
// version, so a browser may keep it forever.
[ApiController]
[Route("api/applications")]
public sealed class PluginUiAssetController : ControllerBase
{
    /// <summary>Largest asset the host accepts from a plugin.</summary>
    public const int MaxAssetBytes = 2 * 1024 * 1024;

    private readonly IPluginManifestRepository _manifests;
    private readonly IRequiredActor<PluginRegistry> _pluginRegistryProvider;
    private readonly PluginUiAssetCache _cache;
    private readonly ILogger<PluginUiAssetController> _logger;

    public PluginUiAssetController(
        IPluginManifestRepository manifests,
        IRequiredActor<PluginRegistry> pluginRegistryProvider,
        PluginUiAssetCache cache,
        ILogger<PluginUiAssetController> logger)
    {
        _manifests = manifests;
        _pluginRegistryProvider = pluginRegistryProvider;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>How long one chunk request waits for the plugin's answer.</summary>
    public TimeSpan ChunkTimeout { get; set; } = TimeSpan.FromSeconds(10);

    [HttpGet("{id}/ui/{version}/{asset}")]
    public async Task<IActionResult> GetAsset(string id, string version, string asset)
    {
        // Only what the manifest declares is ever asked for: an arbitrary name never reaches the plugin.
        var manifest = await _manifests.GetByIdAsync(id);
        if (manifest?.Ui is null || manifest.Ui.Cards.All(c => c.Asset != asset))
            return NotFound();

        if (_cache.TryGet(id, asset, version, out var cached))
            return Script(cached);

        var registry = await _pluginRegistryProvider.GetAsync();
        byte[] content;
        try
        {
            var fetched = await FetchAsync(registry, id, asset);
            if (fetched is null)
                return StatusCode(503, "The integration's UI asset is not available");
            content = fetched;
        }
        catch (AskTimeoutException)
        {
            _logger.LogWarning("UI asset {Asset} of application {Id} timed out", asset, id);
            return StatusCode(503, "The integration did not answer in time");
        }

        // Keep what the plugin delivered under the version it really has, then answer for the
        // version that was asked: another one is a stale address from before an upgrade.
        var actual = PluginUiAssetCache.VersionOf(content);
        _cache.Set(id, asset, actual, content);
        if (!string.Equals(actual, version, StringComparison.Ordinal))
            return NotFound();

        return Script(content);
    }

    // Pulls the whole asset. Null when the plugin does not have it, is not there, delivers
    // something inconsistent, or offers more than the host accepts.
    private async Task<byte[]?> FetchAsync(IActorRef registry, string id, string asset)
    {
        byte[]? buffer = null;
        string? version = null;
        var offset = 0;
        while (buffer is null || offset < buffer.Length)
        {
            var chunk = await registry.Ask<UiAssetChunk>(
                new RouteToPlugin(id, new GetUiAsset(asset, offset)), ChunkTimeout);
            if (!chunk.Found) return null;

            if (chunk.TotalLength > MaxAssetBytes)
            {
                _logger.LogWarning(
                    "UI asset {Asset} of application {Id} is {Length} bytes, over the limit of {Max}; refused",
                    asset, id, chunk.TotalLength, MaxAssetBytes);
                return null;
            }

            buffer ??= new byte[chunk.TotalLength];
            version ??= chunk.Version;

            // The asset changed between two chunks (plugin restarted with another build), or the
            // plugin sent nothing / too much: give up rather than assemble a mixture.
            if (chunk.TotalLength != buffer.Length || chunk.Version != version
                || (chunk.Data.Length == 0 && buffer.Length > 0)
                || offset + chunk.Data.Length > buffer.Length)
            {
                _logger.LogWarning("UI asset {Asset} of application {Id} was delivered inconsistently", asset, id);
                return null;
            }

            Buffer.BlockCopy(chunk.Data, 0, buffer, offset, chunk.Data.Length);
            offset += chunk.Data.Length;
        }
        return buffer;
    }

    private FileContentResult Script(byte[] content)
    {
        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return File(content, "text/javascript");
    }
}
