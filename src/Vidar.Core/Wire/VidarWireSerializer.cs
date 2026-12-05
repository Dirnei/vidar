using System.Runtime.Serialization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Akka.Actor;
using Akka.Serialization;

namespace Vidar.Core.Wire;

/// <summary>
/// Serializes every <see cref="IVidarWire"/> message as plain JSON under its manifest from
/// <see cref="WireManifests"/>. Nothing in the payload names a CLR type, enums travel by name,
/// collections by content and unknown members are ignored, so the format does not follow the
/// source layout. Bound on every Vidar node through <see cref="Hocon"/>.
/// </summary>
public sealed class VidarWireSerializer : SerializerWithStringManifest
{
    public const int SerializerId = 4201;

    /// <summary>Binds this serializer to <see cref="IVidarWire"/>. Part of every Vidar node's configuration.</summary>
    public const string Hocon = @"
akka.actor {
  serializers {
    vidar-wire = ""Vidar.Core.Wire.VidarWireSerializer, Vidar.Core""
  }
  serialization-bindings {
    ""Vidar.Core.Wire.IVidarWire, Vidar.Core"" = vidar-wire
  }
  serialization-identifiers {
    ""Vidar.Core.Wire.VidarWireSerializer, Vidar.Core"" = 4201
  }
}";

    private readonly JsonSerializerOptions _options;

    public VidarWireSerializer(ExtendedActorSystem system) : base(system)
    {
        _options = CreateOptions(system);
    }

    public override int Identifier => SerializerId;

    public override string Manifest(object o) => ManifestOf(o.GetType());

    public override byte[] ToBinary(object obj) =>
        JsonSerializer.SerializeToUtf8Bytes(obj, obj.GetType(), _options);

    public override object FromBinary(byte[] bytes, string manifest) =>
        Read(manifest, type => JsonSerializer.Deserialize(bytes, type, _options));

    private static string ManifestOf(Type type) =>
        WireManifests.TryGetManifest(type, out var manifest)
            ? manifest
            : throw new SerializationException(
                $"{type.FullName} is marked as a wire message but has no manifest in WireManifests " +
                $"(plugin protocol {WireProtocol.Version}).");

    private static IVidarWire Read(string manifest, Func<Type, object?> deserialize)
    {
        if (WireManifests.TryGetType(manifest, out var type))
            return (IVidarWire)(deserialize(type) ?? throw Empty(manifest));
        if (WireManifests.TryGetRetired(manifest, out var retired))
            return retired.Upcast(deserialize(retired.Type) ?? throw Empty(manifest));
        throw new SerializationException(
            $"Unknown wire message '{manifest}': this node speaks plugin protocol {WireProtocol.Version} " +
            "and does not know that name. The sender was built against a different contract; " +
            "rebuild all containers together.");
    }

    private static SerializationException Empty(string manifest) =>
        new($"Wire message '{manifest}' has an empty payload (plugin protocol {WireProtocol.Version}).");

    private static JsonSerializerOptions CreateOptions(ExtendedActorSystem system)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            // Computed members (CapabilityDescriptor.ValueKind, PluginField.IsSecret) are not data.
            IgnoreReadOnlyProperties = true,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.Converters.Add(new CapabilityValueJsonConverter());
        options.Converters.Add(new ActorRefConverter(system));
        options.Converters.Add(new NestedWireConverter());
        return options;
    }

    // An actor reference travels as its full path and is resolved by the receiving system.
    private sealed class ActorRefConverter(ExtendedActorSystem system) : JsonConverter<IActorRef>
    {
        public override IActorRef? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var path = reader.GetString();
            return string.IsNullOrEmpty(path) ? ActorRefs.Nobody : system.Provider.ResolveActorRef(path);
        }

        public override void Write(Utf8JsonWriter writer, IActorRef value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Akka.Serialization.Serialization.SerializedActorPath(value));
    }

    // A member typed as IVidarWire (RouteToPlugin.Message) can hold any wire message, so it is
    // written with its manifest: { "manifest": ..., "payload": ... }. A member of a concrete type
    // (PluginRegistered.Registrations) never comes through here and is written inline.
    private sealed class NestedWireConverter : JsonConverter<IVidarWire>
    {
        public override IVidarWire? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("manifest", out var manifest)
                || manifest.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("payload", out var payload))
                throw new JsonException("A nested wire message must be { \"manifest\": ..., \"payload\": ... }.");
            return VidarWireSerializer.Read(manifest.GetString()!, type => payload.Deserialize(type, options));
        }

        public override void Write(Utf8JsonWriter writer, IVidarWire value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("manifest", ManifestOf(value.GetType()));
            writer.WritePropertyName("payload");
            JsonSerializer.Serialize(writer, value, value.GetType(), options);
            writer.WriteEndObject();
        }
    }
}
