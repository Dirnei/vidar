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
    ManifestResponse Manifest,
    string? Detail = null);

// API shape of a plugin manifest. Enums are spelled as the stable lowercase words the spec uses
// (`text`/`password`/`number`/`boolean`/`select`, `general`/`add-device`/`step`) instead of C# member names, so a
// rename in Vidar.Core cannot silently change the wire contract with the frontend.
public sealed record ManifestResponse(
    string DisplayName,
    string Icon,
    string Description,
    List<ManifestFieldResponse> Settings,
    List<ManifestActionResponse> Actions,
    List<ManifestFieldResponse> DeviceSettings,
    // Named explicitly: the default camel-casing of "OAuth" is "oAuth", which the frontend
    // (reading `manifest.oauth`) would never see.
    [property: System.Text.Json.Serialization.JsonPropertyName("oauth")] ManifestOAuthResponse? OAuth,
    // Always present; an integration without cards has an empty list.
    [property: System.Text.Json.Serialization.JsonPropertyName("ui")] ManifestUiResponse Ui)
{
    // The application id is part of the address each UI card is served under.
    public static ManifestResponse From(PluginManifest manifest, string applicationId) => new(
        manifest.DisplayName,
        manifest.Icon,
        manifest.Description,
        manifest.Settings.Select(ManifestFieldResponse.From).ToList(),
        manifest.Actions.Select(ManifestActionResponse.From).ToList(),
        (manifest.DeviceSettings ?? new List<PluginField>()).Select(ManifestFieldResponse.From).ToList(),
        manifest.OAuth is null ? null : new ManifestOAuthResponse(manifest.OAuth.AuthorizeEndpoint, manifest.OAuth.Scopes),
        ManifestUiResponse.From(manifest.Ui, applicationId));
}

public sealed record ManifestUiResponse(List<ManifestUiCardResponse> Cards)
{
    // A card without a version cannot be addressed (the version is part of its address) and is
    // left out; the plugin base class stamps one on every card whose asset it embeds.
    public static ManifestUiResponse From(PluginUi? ui, string applicationId) => new(
        (ui?.Cards ?? new List<PluginUiCard>())
            .Where(c => !string.IsNullOrEmpty(c.Version))
            .Select(c => new ManifestUiCardResponse(
                c.Asset,
                $"/api/applications/{Uri.EscapeDataString(applicationId)}/ui/{Uri.EscapeDataString(c.Version!)}/{Uri.EscapeDataString(c.Asset)}",
                c.DeviceClass,
                c.CapabilityTypes?.ToList(),
                c.CoversAll,
                c.Covers?.ToList()))
            .ToList());
}

// `Url` is ready to import: it contains the asset's content version, so it changes with the asset.
public sealed record ManifestUiCardResponse(
    string Asset,
    string Url,
    string? DeviceClass,
    List<string>? CapabilityTypes,
    bool CoversAll,
    List<string>? Covers);

public sealed record ManifestOAuthResponse(string AuthorizeEndpoint, string Scopes);

public sealed record ManifestFieldOptionResponse(string Value, string Label);

public sealed record ManifestFieldResponse(
    string Key,
    string Label,
    string Type,
    string? Placeholder,
    string? DefaultValue,
    string? Help,
    bool Secret,
    bool Required,
    List<ManifestFieldOptionResponse>? Options)
{
    public static ManifestFieldResponse From(PluginField field) => new(
        field.Key,
        field.Label,
        field.Type switch
        {
            PluginFieldType.Password => "password",
            PluginFieldType.Number => "number",
            PluginFieldType.Boolean => "boolean",
            PluginFieldType.Select => "select",
            _ => "text",
        },
        field.Placeholder,
        field.DefaultValue,
        field.Help,
        field.IsSecret,
        field.Required,
        field.Options?.Select(o => new ManifestFieldOptionResponse(o.Value, o.Label)).ToList());
}

public sealed record ManifestActionResponse(
    string Id,
    string Label,
    string Kind,
    string? Description,
    List<ManifestFieldResponse> Inputs,
    string? Item = null)
{
    public static ManifestActionResponse From(PluginAction action) => new(
        action.Id,
        action.Label,
        action.Kind switch
        {
            PluginActionKind.AddDevice => "add-device",
            PluginActionKind.Step => "step",
            _ => "general",
        },
        action.Description,
        action.Inputs.Select(ManifestFieldResponse.From).ToList(),
        action.Item);
}

public sealed record ActionNextResponse(string ActionId, Dictionary<string, string> Values);

public sealed record ActionResultResponse(
    string Outcome, string Message, List<string>? Details = null, ActionNextResponse? Next = null)
{
    public static ActionResultResponse From(PluginActionResult result) => new(
        result.Outcome switch
        {
            PluginActionOutcome.Ok => "ok",
            PluginActionOutcome.Pending => "pending",
            _ => "error",
        },
        result.Message,
        result.Details is { Count: > 0 } ? result.Details.ToList() : null,
        result.Next is null ? null : new ActionNextResponse(result.Next.ActionId, new Dictionary<string, string>(result.Next.Values)));
}
