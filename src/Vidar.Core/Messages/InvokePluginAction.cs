using Vidar.Core.Wire;

namespace Vidar.Core.Messages;

/// <summary>
/// Host → plugin: run the manifest action <paramref name="ActionId"/> with the submitted input
/// values. The plugin answers the sender with a <see cref="PluginActionResult"/>. Values can be
/// secrets (access codes, passwords) and must never be logged.
/// </summary>
public sealed record InvokePluginAction(string ActionId, Dictionary<string, string> Values) : IVidarWire;

/// <summary>
/// A plugin's answer to an action. <paramref name="Details"/> are lines to list under the message
/// (one per found device, for example). <paramref name="Next"/> names a follow-up action of the
/// same plugin and the values to carry into it, so a multi-step flow needs no server-side state.
/// Build the collections with <c>new List&lt;T&gt; { ... }</c> / <c>new Dictionary&lt;,&gt; { ... }</c>.
/// </summary>
public sealed record PluginActionResult(
    PluginActionOutcome Outcome,
    string Message,
    List<string>? Details = null,
    PluginActionNext? Next = null) : IVidarWire;

public sealed record PluginActionNext(string ActionId, Dictionary<string, string> Values);

public enum PluginActionOutcome { Ok, Pending, Error }
