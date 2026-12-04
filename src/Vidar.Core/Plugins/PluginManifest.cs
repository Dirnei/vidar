namespace Vidar.Core.Plugins;

/// <summary>
/// How a plugin describes itself to the platform: identity, its settings schema and the actions
/// it offers. Sent with <see cref="Messages.RegisterPlugin"/>, persisted by the host as
/// last-known and returned by the applications API, so neither the host nor the frontend needs
/// built-in knowledge of any particular integration.
///
/// The collections are <see cref="List{T}"/> on purpose and must be built with
/// <c>new List&lt;T&gt; { ... }</c>, never a collection expression: the manifest crosses the
/// cluster through Newtonsoft with type names, and a collection expression can compile to a
/// compiler-generated type that only exists in the sending assembly.
/// </summary>
public sealed record PluginManifest(
    string DisplayName,
    string Icon,
    string Description,
    List<PluginField> Settings,
    List<PluginAction> Actions,
    // Per-device settings a user may change on the device page (e.g. a device's address). The
    // devices API accepts exactly these keys and re-registers the device with its plugin.
    List<PluginField>? DeviceSettings = null,
    // Present when the plugin signs in through the host's OAuth redirect flow.
    PluginOAuth? OAuth = null)
{
    /// <summary>The manifest of a plugin that declares nothing: its id as name, no fields, no actions.</summary>
    public static PluginManifest Default(string pluginId) =>
        new(pluginId, "", "", new List<PluginField>(), new List<PluginAction>());
}

/// <summary>
/// Declares that a plugin uses the OAuth redirect flow, with its default authorization endpoint
/// and scopes. The settings keys <c>oauthAuthorizeEndpoint</c> / <c>oauthScopes</c> override them.
/// </summary>
public sealed record PluginOAuth(string AuthorizeEndpoint, string Scopes);

public sealed record PluginField(
    string Key,
    string Label,
    PluginFieldType Type = PluginFieldType.Text,
    string? Placeholder = null,
    string? DefaultValue = null,
    string? Help = null,
    bool Secret = false,
    bool Required = false,
    // Choices of a Select field. Build with `new List<PluginFieldOption> { ... }`.
    List<PluginFieldOption>? Options = null)
{
    /// <summary>A password field is always secret; any other field may be flagged explicitly.</summary>
    public bool IsSecret => Secret || Type == PluginFieldType.Password;
}

// Members are appended, never reordered: the numeric value is what crosses the wire and is stored.
public enum PluginFieldType { Text, Password, Number, Boolean, Select }

public sealed record PluginFieldOption(string Value, string Label);

public sealed record PluginAction(
    string Id,
    string Label,
    PluginActionKind Kind,
    List<PluginField> Inputs,
    string? Description = null);

// Step: only reachable as the follow-up of another action (PluginActionResult.Next); never
// offered as a button of its own. Members are appended, never reordered.
public enum PluginActionKind { General, AddDevice, Step }
