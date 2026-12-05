using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Host.Persistence;

namespace Vidar.Host.Api;

// Named resources of a device that do not fit capability state or commands: an image per item,
// a list that is not stored, an upload. The plugin that owns the device serves them; the host
// relays the request and the answer and does not know what any resource is.
[ApiController]
[Route("api/devices")]
public sealed class DeviceResourceController : ControllerBase
{
    /// <summary>Largest request body relayed to a plugin. It travels as base64 (4/3 of its size)
    /// inside one remoting frame of 4 MB.</summary>
    public const int MaxBodyBytes = 2 * 1024 * 1024;

    private readonly IDeviceRepository _deviceRepo;
    private readonly IRequiredActor<PluginRegistry> _pluginRegistryProvider;

    public DeviceResourceController(IDeviceRepository deviceRepo, IRequiredActor<PluginRegistry> pluginRegistryProvider)
    {
        _deviceRepo = deviceRepo;
        _pluginRegistryProvider = pluginRegistryProvider;
    }

    /// <summary>How long a resource request waits for the plugin's answer.</summary>
    public TimeSpan ResourceTimeout { get; set; } = TimeSpan.FromSeconds(60);

    [HttpGet("{id:guid}/resources/{**path}")]
    public Task<IActionResult> Get(Guid id, string path) => Relay(id, "GET", path, null, null);

    [HttpDelete("{id:guid}/resources/{**path}")]
    public Task<IActionResult> Delete(Guid id, string path) => Relay(id, "DELETE", path, null, null);

    [HttpPost("{id:guid}/resources/{**path}")]
    [RequestSizeLimit(MaxBodyBytes + 1024)]
    public async Task<IActionResult> Post(Guid id, string path)
    {
        var body = await ReadBodyAsync(Request.Body, MaxBodyBytes, HttpContext.RequestAborted);
        if (body is null)
            return StatusCode(413, $"The body is larger than {MaxBodyBytes / (1024 * 1024)} MB");
        return await Relay(id, "POST", path, body, Request.ContentType);
    }

    /// <summary>The whole stream, or null as soon as it turns out longer than <paramref name="limit"/>.</summary>
    public static async Task<byte[]?> ReadBodyAsync(Stream stream, int limit, CancellationToken ct = default)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    public async Task<IActionResult> Relay(Guid id, string method, string? path, byte[]? body, string? contentType)
    {
        if (string.IsNullOrWhiteSpace(path)) return NotFound();
        var device = await _deviceRepo.GetByIdAsync(id);
        if (device == null) return NotFound();

        var registry = await _pluginRegistryProvider.GetAsync();
        DeviceResourceResult result;
        try
        {
            result = await registry.Ask<DeviceResourceResult>(
                new RouteToPlugin(device.CommunicationType,
                    new DeviceResourceRequest(device.NativeId, method, path, body, contentType)),
                ResourceTimeout);
        }
        catch (AskTimeoutException) { return StatusCode(504, "The integration did not answer in time"); }

        // A plugin names an HTTP status; anything that is none becomes a gateway error.
        var status = result.Status is >= 200 and <= 599 ? result.Status : 502;

        Response.Headers.CacheControl = result.MaxAgeSeconds > 0 && status == 200
            ? $"private, max-age={result.MaxAgeSeconds}"
            : "no-store";

        if (result.Body is { Length: > 0 })
            return new DeviceResourceContent(status, result.Body,
                string.IsNullOrWhiteSpace(result.ContentType) ? "application/octet-stream" : result.ContentType);

        return status == 204 || (status < 300 && string.IsNullOrEmpty(result.Message))
            ? StatusCode(status)
            : StatusCode(status, result.Message ?? "");
    }
}

/// <summary>A plugin's content with the plugin's status. A file result would always answer 200.</summary>
public sealed class DeviceResourceContent(int status, byte[] body, string contentType) : IActionResult
{
    public int Status { get; } = status;
    public byte[] Body { get; } = body;
    public string ContentType { get; } = contentType;

    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        response.StatusCode = Status;
        response.ContentType = ContentType;
        response.ContentLength = Body.Length;
        await response.Body.WriteAsync(Body, context.HttpContext.RequestAborted);
    }
}
