using Vidar.Core.Wire;
namespace Vidar.Core.Messages;

public sealed record RouteToPlugin(string PluginId, IVidarWire Message) : IVidarWire;
