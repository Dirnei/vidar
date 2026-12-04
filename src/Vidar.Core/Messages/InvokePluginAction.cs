namespace Vidar.Core.Messages;

/// <summary>
/// Host → plugin: run the manifest action <paramref name="ActionId"/> with the submitted input
/// values. The plugin answers the sender with a <see cref="PluginActionResult"/>. Values can be
/// secrets (access codes, passwords) and must never be logged.
/// </summary>
public sealed record InvokePluginAction(string ActionId, Dictionary<string, string> Values);

public sealed record PluginActionResult(PluginActionOutcome Outcome, string Message);

public enum PluginActionOutcome { Ok, Pending, Error }
