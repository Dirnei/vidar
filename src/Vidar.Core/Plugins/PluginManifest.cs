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
    List<PluginAction> Actions)
{
    /// <summary>The manifest of a plugin that declares nothing: its id as name, no fields, no actions.</summary>
    public static PluginManifest Default(string pluginId) =>
        new(pluginId, "", "", new List<PluginField>(), new List<PluginAction>());
}

public sealed record PluginField(
    string Key,
    string Label,
    PluginFieldType Type = PluginFieldType.Text,
    string? Placeholder = null,
    string? DefaultValue = null,
    string? Help = null,
    bool Secret = false,
    bool Required = false)
{
    /// <summary>A password field is always secret; any other field may be flagged explicitly.</summary>
    public bool IsSecret => Secret || Type == PluginFieldType.Password;
}

public enum PluginFieldType { Text, Password, Number, Boolean }

public sealed record PluginAction(
    string Id,
    string Label,
    PluginActionKind Kind,
    List<PluginField> Inputs,
    string? Description = null);

public enum PluginActionKind { General, AddDevice }
