using Vidar.Core.Capabilities;

namespace Vidar.Communication.Dreo;

public sealed record DreoCapability(
    string Key, string Label, string Unit, bool Commandable, double? Min = null, double? Max = null,
    IReadOnlyList<CapabilityOption>? Options = null,
    // Semantic type and, for a composite capability, its fields (see CapabilityDescriptor).
    string? Type = null, List<CapabilityField>? Fields = null);

public sealed record DreoModelProfile(string Model, IReadOnlyList<DreoCapability> Capabilities);
