using Vidar.Core.Wire;
namespace Vidar.Core.Messages;

/// <summary>Ask a communication plugin to return the latest camera frame for a device.</summary>
public sealed record CaptureSnapshot(string NativeId) : IVidarWire;

/// <summary>
/// The owning plugin's answer. No image (<paramref name="Jpeg"/> null or empty) means "not
/// available"; <paramref name="Reason"/> then says why, when the plugin knows.
/// </summary>
public sealed record SnapshotResult(byte[]? Jpeg, string? Reason = null) : IVidarWire;
