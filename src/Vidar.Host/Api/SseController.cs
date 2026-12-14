using System.Text.Json;
using System.Threading.Channels;
using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Messages;
using Vidar.Host.Actors;

namespace Vidar.Host.Api;

[ApiController]
[Route("api/sse")]
public sealed class SseController : ControllerBase
{
    private readonly IRequiredActor<SseManagerActor> _sseManager;

    public SseController(IRequiredActor<SseManagerActor> sseManager)
    {
        _sseManager = sseManager;
    }

    [HttpGet("state")]
    public async Task StreamState(CancellationToken cancellationToken)
    {
        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.Connection = "keep-alive";

        var channel = Channel.CreateBounded<object>(100);
        var manager = _sseManager.ActorRef;
        manager.Tell(new RegisterSseClient(channel));

        try
        {
            await foreach (var msg in channel.Reader.ReadAllAsync(cancellationToken))
            {
                var (eventName, data) = msg switch
                {
                    DeviceStateChanged s => ("deviceStateChanged", JsonSerializer.Serialize(new
                    {
                        deviceId = s.DeviceId,
                        capability = s.CapabilityKey,
                        value = s.Value.ToObject(),
                        timestamp = s.Timestamp
                    })),
                    PluginHealthChanged p => ("pluginHealthChanged", JsonSerializer.Serialize(new
                    {
                        pluginId = p.PluginId,
                        status = p.Status,
                        reason = p.Reason
                    })),
                    DeviceHealthChanged d => ("deviceHealthChanged", JsonSerializer.Serialize(new
                    {
                        deviceId = d.DeviceId,
                        online = d.Online,
                        reason = d.Reason
                    })),
                    // Carries no figures: the client reloads the summary when it hears this.
                    EnergySummaryChanged e => ("energy-summary-changed", JsonSerializer.Serialize(new
                    {
                        timestamp = e.Timestamp
                    })),
                    _ => (null, null)
                };
                if (eventName is null) continue;
                await Response.WriteAsync($"event: {eventName}\ndata: {data}\n\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }
        }
        finally
        {
            manager.Tell(new UnregisterSseClient(channel));
        }
    }
}
