using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Host.Persistence;

namespace Vidar.Host.Api;

// A still image of any camera-capable device. The image is always produced by the plugin that
// owns the device: the host only relays the request and never contacts a camera itself, nor does
// it decide by plugin which devices have one.
[ApiController]
[Route("api/devices")]
public sealed class SnapshotController : ControllerBase
{
    private readonly IDeviceRepository _deviceRepo;
    private readonly IRequiredActor<PluginRegistry> _pluginRegistryProvider;

    public SnapshotController(IDeviceRepository deviceRepo, IRequiredActor<PluginRegistry> pluginRegistryProvider)
    {
        _deviceRepo = deviceRepo;
        _pluginRegistryProvider = pluginRegistryProvider;
    }

    /// <summary>How long a snapshot request waits for the plugin's answer.</summary>
    public TimeSpan SnapshotTimeout { get; set; } = TimeSpan.FromSeconds(20);

    [HttpGet("{id:guid}/snapshot")]
    public async Task<IActionResult> GetSnapshot(Guid id)
    {
        var device = await _deviceRepo.GetByIdAsync(id);
        if (device == null) return NotFound();

        var registry = await _pluginRegistryProvider.GetAsync();
        SnapshotResult result;
        try
        {
            result = await registry.Ask<SnapshotResult>(
                new RouteToPlugin(device.CommunicationType, new CaptureSnapshot(device.NativeId)),
                SnapshotTimeout);
        }
        catch (AskTimeoutException) { return StatusCode(504, "Snapshot timed out"); }

        if (result.Jpeg is null || result.Jpeg.Length == 0)
            return StatusCode(503, string.IsNullOrWhiteSpace(result.Reason) ? "No snapshot available" : result.Reason);
        return File(result.Jpeg, "image/jpeg");
    }
}
