using Akka.Actor;
using Akka.Hosting;
using Vidar.Core.Messages;
using Vidar.Host.Actors;

namespace Vidar.Host.Api;

/// <summary>
/// Fetches the application-level plugin statuses the read-time device-health join needs.
/// Shared by every controller that returns a <see cref="Dto.DeviceResponse"/>, so the join is
/// identical no matter which endpoint the UI reads a device from.
/// </summary>
public static class PluginStatusLookup
{
    public static async Task<Dictionary<string, ApplicationStatusUpdate>> FetchAsync(
        IRequiredActor<ApplicationStatusActor> statusActorProvider, ILogger logger)
    {
        try
        {
            var statusActor = await statusActorProvider.GetAsync();
            var response = await statusActor.Ask<ApplicationStatusActor.AllStatusesResponse>(
                new ApplicationStatusActor.GetAllStatuses(), TimeSpan.FromSeconds(3));
            // Per-device transport statuses ("plugin/serial") ride the same topic; the join
            // uses application-level announcements only.
            return response.Statuses
                .Where(kv => !kv.Key.Contains('/'))
                .ToDictionary(kv => kv.Key, kv => kv.Value);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to fetch plugin statuses; devices render without plugin-health join");
            return new Dictionary<string, ApplicationStatusUpdate>();
        }
    }
}
