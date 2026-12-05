using Vidar.Core.Wire;
namespace Vidar.Core.Messages;

/// <summary>
/// Host → plugin: one chunk of the embedded UI asset <paramref name="Asset"/> starting at byte
/// <paramref name="Offset"/>. The plugin answers the sender with a <see cref="UiAssetChunk"/>.
/// An asset travels in chunks because it can be larger than one remoting frame.
/// </summary>
public sealed record GetUiAsset(string Asset, int Offset) : IVidarWire;

/// <summary>
/// A plugin's answer to <see cref="GetUiAsset"/>. <paramref name="TotalLength"/> is the size of the
/// whole asset and <paramref name="Version"/> its content token, both repeated on every chunk.
/// <paramref name="Found"/> is false for a name the plugin does not embed.
/// </summary>
public sealed record UiAssetChunk(string Asset, byte[] Data, int TotalLength, string Version, bool Found) : IVidarWire;
