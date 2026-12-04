using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Host.Actors;
using Vidar.Host.Api.Dto;
using Vidar.Host.Persistence;

namespace Vidar.Host.Api;

[ApiController]
[Route("api/applications")]
public sealed class ApplicationsController : ControllerBase
{
    private readonly IApplicationConfigRepository _repo;
    private readonly IPluginManifestRepository _manifests;
    private readonly IRequiredActor<ApplicationStatusActor> _statusActorProvider;
    private readonly IRequiredActor<PluginRegistry> _pluginRegistryProvider;
    private readonly ILogger<ApplicationsController> _logger;

    public ApplicationsController(
        IApplicationConfigRepository repo,
        IPluginManifestRepository manifests,
        IRequiredActor<ApplicationStatusActor> statusActorProvider,
        IRequiredActor<PluginRegistry> pluginRegistryProvider,
        ILogger<ApplicationsController> logger)
    {
        _repo = repo;
        _manifests = manifests;
        _statusActorProvider = statusActorProvider;
        _pluginRegistryProvider = pluginRegistryProvider;
        _logger = logger;
    }

    /// <summary>How long an action invocation waits for the plugin's answer.</summary>
    public TimeSpan ActionTimeout { get; set; } = TimeSpan.FromSeconds(20);

    // Applications are discovered dynamically. The host holds NO hardcoded list of plugins:
    // an application exists if a plugin has announced itself on the `application-status`
    // pubsub (tracked by ApplicationStatusActor), if it has a persisted config, or if it has
    // ever registered a manifest. Adding a new integration therefore requires no change here.
    // Presentation (display name, icon, description, settings fields, actions) comes from the
    // plugin's manifest, read from the store only — so a stopped plugin still renders with its
    // last-known manifest and there is a single source of truth.

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var configs = await _repo.GetAllAsync();
        var configMap = configs.ToDictionary(c => c.Id);

        // Per-device transport statuses are published as "plugin/serial" on the same topic;
        // application ids are bare slugs. Keep only application-level announcements.
        var statuses = (await GetStatusesAsync())
            .Where(kv => !kv.Key.Contains('/'))
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        var manifests = await _manifests.GetAllAsync();

        var ids = configMap.Keys.Union(statuses.Keys).Union(manifests.Keys);

        var results = ids
            .Select(id =>
            {
                configMap.TryGetValue(id, out var config);
                statuses.TryGetValue(id, out var status);
                manifests.TryGetValue(id, out var manifest);
                return BuildResponse(id, config, status, manifest);
            })
            .OrderBy(r => r.Manifest.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Ok(results);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id)
    {
        var config = await _repo.GetByIdAsync(id);

        var statusActor = await _statusActorProvider.GetAsync();
        var status = await statusActor.Ask<ApplicationStatusUpdate?>(
            new ApplicationStatusActor.GetStatus(id), TimeSpan.FromSeconds(3));

        var manifest = await _manifests.GetByIdAsync(id);

        // Unknown to the registry, the config store and the manifest store ⇒ this application
        // does not exist.
        if (config is null && status is null && manifest is null)
            return NotFound();

        return Ok(BuildResponse(id, config, status, manifest));
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateApplicationRequest request)
    {
        var existing = await _repo.GetByIdAsync(id);
        var config = existing ?? new ApplicationConfig
        {
            Id = id,
            // The display name comes from the plugin's manifest; persist the id as a stable fallback.
            Name = id,
            ApplicationType = ApplicationType.Provider,
        };

        config.Enabled = request.Enabled;
        config.Settings = SettingsSecrets.PreserveRedacted(request.Settings ?? new Dictionary<string, string>(), existing?.Settings);

        await _repo.UpsertAsync(config);

        var pluginRegistry = await _pluginRegistryProvider.GetAsync();
        var changed = new IntegrationConfigChanged(id, config.Enabled, config.Settings);
        pluginRegistry.Tell(new RouteToPlugin(id, changed));

        _logger.LogInformation("Updated application {Id}, enabled={Enabled}", id, config.Enabled);
        return NoContent();
    }

    // The one generic way to run any plugin action (add a device by address, rescan, …). The host
    // validates the invocation against the stored manifest and relays it; it holds no knowledge of
    // what an action does. Input values are never logged: they can be secrets.
    [HttpPost("{id}/actions/{actionId}")]
    public async Task<IActionResult> InvokeAction(string id, string actionId, [FromBody] InvokeActionRequest? request)
    {
        var manifest = await _manifests.GetByIdAsync(id);
        if (manifest is null)
            return NotFound(new { error = $"Unknown application '{id}'" });

        var action = manifest.Actions.FirstOrDefault(a => a.Id == actionId);
        if (action is null)
            return NotFound(new { error = $"Unknown action '{actionId}'" });

        // Keep only the inputs the action declares, trimmed.
        var submitted = request?.Values ?? new Dictionary<string, string>();
        var values = new Dictionary<string, string>();
        foreach (var input in action.Inputs)
        {
            var value = submitted.TryGetValue(input.Key, out var raw) ? raw?.Trim() ?? "" : "";
            if (value.Length == 0)
            {
                if (input.Required)
                    return BadRequest(new { error = $"{input.Label} is required", field = input.Key });
                continue;
            }
            values[input.Key] = value;
        }

        _logger.LogInformation("Invoking action {ActionId} of application {Id}", actionId, id);

        var pluginRegistry = await _pluginRegistryProvider.GetAsync();
        PluginActionResult result;
        try
        {
            result = await pluginRegistry.Ask<PluginActionResult>(
                new RouteToPlugin(id, new InvokePluginAction(actionId, values)), ActionTimeout);
        }
        catch (AskTimeoutException)
        {
            _logger.LogWarning("Action {ActionId} of application {Id} timed out", actionId, id);
            result = new PluginActionResult(PluginActionOutcome.Error,
                "The integration did not answer in time. If you were adding a device, it may still appear in the discovered list.");
        }

        return Ok(ActionResultResponse.From(result));
    }

    private async Task<Dictionary<string, ApplicationStatusUpdate>> GetStatusesAsync()
    {
        var statusActor = await _statusActorProvider.GetAsync();
        var response = await statusActor.Ask<ApplicationStatusActor.AllStatusesResponse>(
            new ApplicationStatusActor.GetAllStatuses(), TimeSpan.FromSeconds(3));
        return response.Statuses;
    }

    private static ApplicationResponse BuildResponse(
        string id, ApplicationConfig? config, ApplicationStatusUpdate? status, PluginManifest? stored)
    {
        var manifest = stored ?? PluginManifest.Default(id);
        var secretKeys = manifest.Settings.Where(f => f.IsSecret).Select(f => f.Key).ToHashSet();
        return new(
            Id: id,
            Name: config?.Name ?? id,
            // The plugin's live announcement is authoritative for its kind; fall back to a
            // persisted config, then to provider. The host never classifies plugins itself.
            Type: (status?.Type ?? config?.ApplicationType ?? ApplicationType.Provider) == ApplicationType.Consumer
                ? "consumer"
                : "provider",
            Enabled: config?.Enabled ?? false,
            Status: status?.Status ?? "unconfigured",
            DeviceCount: status?.DeviceCount ?? 0,
            Settings: SettingsSecrets.Redact(config?.Settings ?? new Dictionary<string, string>(), secretKeys),
            ErrorMessage: status?.ErrorMessage,
            Manifest: ManifestResponse.From(manifest));
    }
}

public sealed class InvokeActionRequest
{
    public Dictionary<string, string>? Values { get; set; }
}

public sealed class UpdateApplicationRequest
{
    public bool Enabled { get; set; }
    public Dictionary<string, string>? Settings { get; set; }
}
