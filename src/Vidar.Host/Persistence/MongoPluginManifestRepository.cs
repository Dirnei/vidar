using MongoDB.Driver;
using Vidar.Core.Plugins;

namespace Vidar.Host.Persistence;

/// <summary>Stored shape of a manifest: the plugin id as <c>_id</c> plus the manifest itself.</summary>
public sealed class PluginManifestDocument
{
    public string Id { get; set; } = "";
    public PluginManifest Manifest { get; set; } = PluginManifest.Default("");
}

public sealed class MongoPluginManifestRepository : IPluginManifestRepository
{
    private readonly IMongoCollection<PluginManifestDocument> _collection;

    public MongoPluginManifestRepository(IMongoDatabase database)
    {
        _collection = database.GetCollection<PluginManifestDocument>("plugin_manifests");
    }

    public async Task<Dictionary<string, PluginManifest>> GetAllAsync()
    {
        var docs = await _collection.Find(Builders<PluginManifestDocument>.Filter.Empty).ToListAsync();
        return docs.ToDictionary(d => d.Id, d => d.Manifest);
    }

    public async Task<PluginManifest?> GetByIdAsync(string pluginId)
    {
        var doc = await _collection.Find(Builders<PluginManifestDocument>.Filter.Eq(d => d.Id, pluginId))
            .FirstOrDefaultAsync();
        return doc?.Manifest;
    }

    public async Task UpsertAsync(string pluginId, PluginManifest manifest) =>
        await _collection.ReplaceOneAsync(
            Builders<PluginManifestDocument>.Filter.Eq(d => d.Id, pluginId),
            new PluginManifestDocument { Id = pluginId, Manifest = manifest },
            new ReplaceOptions { IsUpsert = true });
}
