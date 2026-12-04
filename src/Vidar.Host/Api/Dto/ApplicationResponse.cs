using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Host.Api.Dto;

public sealed record ApplicationResponse(
    string Id,
    string Name,
    string Type,
    bool Enabled,
    string Status,
    int DeviceCount,
    Dictionary<string, string> Settings,
    string? ErrorMessage,
    ManifestResponse Manifest);

// API shape of a plugin manifest. Enums are spelled as the stable lowercase words the spec uses
// (`text`/`password`/`number`/`boolean`, `general`/`add-device`) instead of C# member names, so a
// rename in Vidar.Core cannot silently change the wire contract with the frontend.
public sealed record ManifestResponse(
    string DisplayName,
    string Icon,
    string Description,
    List<ManifestFieldResponse> Settings,
    List<ManifestActionResponse> Actions)
{
    public static ManifestResponse From(PluginManifest manifest) => new(
        manifest.DisplayName,
        manifest.Icon,
        manifest.Description,
        manifest.Settings.Select(ManifestFieldResponse.From).ToList(),
        manifest.Actions.Select(ManifestActionResponse.From).ToList());
}

public sealed record ManifestFieldResponse(
    string Key,
    string Label,
    string Type,
    string? Placeholder,
    string? DefaultValue,
    string? Help,
    bool Secret,
    bool Required)
{
    public static ManifestFieldResponse From(PluginField field) => new(
        field.Key,
        field.Label,
        field.Type switch
        {
            PluginFieldType.Password => "password",
            PluginFieldType.Number => "number",
            PluginFieldType.Boolean => "boolean",
            _ => "text",
        },
        field.Placeholder,
        field.DefaultValue,
        field.Help,
        field.IsSecret,
        field.Required);
}

public sealed record ManifestActionResponse(
    string Id,
    string Label,
    string Kind,
    string? Description,
    List<ManifestFieldResponse> Inputs)
{
    public static ManifestActionResponse From(PluginAction action) => new(
        action.Id,
        action.Label,
        action.Kind == PluginActionKind.AddDevice ? "add-device" : "general",
        action.Description,
        action.Inputs.Select(ManifestFieldResponse.From).ToList());
}

public sealed record ActionResultResponse(string Outcome, string Message)
{
    public static ActionResultResponse From(PluginActionResult result) => new(
        result.Outcome switch
        {
            PluginActionOutcome.Ok => "ok",
            PluginActionOutcome.Pending => "pending",
            _ => "error",
        },
        result.Message);
}
