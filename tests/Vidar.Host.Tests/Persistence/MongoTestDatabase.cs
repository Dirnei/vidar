using MongoDB.Bson;
using MongoDB.Driver;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Persistence;

/// <summary>
/// A database of its own on a real MongoDB, dropped when the test is done. The server is the one
/// in VIDAR_TEST_MONGO, by default the development stack's (localhost:5281).
/// </summary>
public sealed class MongoTestDatabase : IDisposable
{
    public static readonly string ConnectionString =
        Environment.GetEnvironmentVariable("VIDAR_TEST_MONGO") ?? "mongodb://localhost:5281";

    private static readonly Lazy<bool> Reachable = new(() =>
    {
        try
        {
            var settings = MongoClientSettings.FromConnectionString(ConnectionString);
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(2);
            new MongoClient(settings).GetDatabase("admin").RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            return true;
        }
        catch
        {
            return false;
        }
    });

    public static bool IsReachable => Reachable.Value;

    private readonly MongoClient _client;
    private readonly string _name = "vidar_test_" + Guid.NewGuid().ToString("N");

    public MongoTestDatabase()
    {
        BsonClassMapRegistration.Register();
        _client = new MongoClient(ConnectionString);
        Database = _client.GetDatabase(_name);
    }

    public IMongoDatabase Database { get; }

    public void Dispose() => _client.DropDatabase(_name);
}

/// <summary>A test that needs a MongoDB; skipped when none answers.</summary>
public sealed class MongoFactAttribute : FactAttribute
{
    public MongoFactAttribute()
    {
        if (!MongoTestDatabase.IsReachable)
            Skip = $"No MongoDB at {MongoTestDatabase.ConnectionString} (set VIDAR_TEST_MONGO)";
    }
}
