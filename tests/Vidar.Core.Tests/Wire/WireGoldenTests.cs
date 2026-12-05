using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Akka.Actor;
using Akka.Configuration;
using Akka.Serialization;
using Akka.TestKit.Xunit2;
using Vidar.Core.Wire;

namespace Vidar.Core.Tests.Wire;

/// <summary>
/// The recorded contract: one sample per manifest in <c>Wire/Golden/&lt;manifest&gt;.json</c>. Each is
/// read by the real serializer and written again; the result must be the sample. A renamed,
/// removed or retyped member breaks this, and so does a new member the sample does not show yet.
/// Then either add the member with a default and to the sample, or add a new manifest version
/// (docs/plugin-wire-contract.md). An actor reference is written as <c>$actor</c> in a sample.
/// </summary>
public sealed class WireGoldenTests : TestKit
{
    private const string ActorPlaceholder = "$actor";
    private static readonly string GoldenDirectory = Path.Combine(AppContext.BaseDirectory, "Wire", "Golden");

    public WireGoldenTests()
        : base(ConfigurationFactory.ParseString(VidarWireSerializer.Hocon), "WireGoldenTests") { }

    public static TheoryData<string> Manifests
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var (manifest, _) in WireManifests.All) data.Add(manifest);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Manifests))]
    public void GoldenSample_IsReadAndWrittenBackUnchanged(string manifest)
    {
        var path = Path.Combine(GoldenDirectory, manifest + ".json");
        Assert.True(File.Exists(path),
            $"{manifest} has no golden sample: add tests/Vidar.Core.Tests/Wire/Golden/{manifest}.json");

        var actor = Sys.ActorOf(Props.Empty, "golden-ref");
        var golden = File.ReadAllText(path)
            .Replace(ActorPlaceholder, Akka.Serialization.Serialization.SerializedActorPath(actor));

        var message = Sys.Serialization.Deserialize(Encoding.UTF8.GetBytes(golden), VidarWireSerializer.SerializerId, manifest);
        Assert.True(WireManifests.TryGetType(manifest, out var type));
        Assert.IsType(type, message);

        var serializer = Assert.IsType<VidarWireSerializer>(Sys.Serialization.FindSerializerFor(message));
        Assert.Equal(manifest, serializer.Manifest(message));
        var written = Encoding.UTF8.GetString(serializer.ToBinary(message));

        var expected = JsonNode.Parse(golden);
        var actual = JsonNode.Parse(written);
        Assert.True(JsonNode.DeepEquals(expected, actual),
            $"The serialized shape of {manifest} no longer matches its golden sample.\n" +
            $"--- sample\n{Pretty(expected)}\n--- written back\n{Pretty(actual)}");
    }

    [Fact]
    public void EveryGoldenFile_BelongsToAManifest()
    {
        var orphans = Directory.GetFiles(GoldenDirectory, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !WireManifests.TryGetType(name!, out _))
            .ToList();
        Assert.True(orphans.Count == 0, "Golden samples without a manifest: " + string.Join(", ", orphans));
    }

    private static string Pretty(JsonNode? node) =>
        node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "null";
}
