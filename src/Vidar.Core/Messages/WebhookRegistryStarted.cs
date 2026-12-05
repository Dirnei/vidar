using Vidar.Core.Wire;

namespace Vidar.Core.Messages;

/// <summary>
/// Published via DistributedPubSub when the webhook registry singleton starts.
/// Bridges subscribe and re-register their routes in response.
/// </summary>
public sealed class WebhookRegistryStarted : IVidarWire
{
    public static readonly WebhookRegistryStarted Instance = new();

    // Public so the wire serializer can build one on the receiving node; it carries no data and
    // receivers only match on its type.
    public WebhookRegistryStarted() { }
}
