using System.Threading.Channels;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Vidar.Core.Messages;

namespace Vidar.Host.Actors;

public sealed record RegisterSseClient(Channel<object> Channel);
public sealed record UnregisterSseClient(Channel<object> Channel);

public sealed class SseManagerActor : ReceiveActor
{
    private readonly HashSet<Channel<object>> _clients = new();

    public static Props Props() => Akka.Actor.Props.Create(() => new SseManagerActor());

    public SseManagerActor()
    {
        Receive<DeviceStateChanged>(Broadcast);
        Receive<PluginHealthChanged>(Broadcast);
        Receive<DeviceHealthChanged>(Broadcast);
        Receive<EnergySummaryChanged>(Broadcast);
        Receive<RegisterSseClient>(msg => _clients.Add(msg.Channel));
        Receive<UnregisterSseClient>(msg => { _clients.Remove(msg.Channel); msg.Channel.Writer.TryComplete(); });
    }

    private void Broadcast(object msg)
    {
        foreach (var client in _clients) client.Writer.TryWrite(msg);
    }

    protected override void PreStart()
    {
        var mediator = DistributedPubSub.Get(Context.System).Mediator;
        mediator.Tell(new Subscribe("device-state-changes", Self));
        mediator.Tell(new Subscribe("plugin-health-changes", Self));
        mediator.Tell(new Subscribe("device-health-changes", Self));
        mediator.Tell(new Subscribe(EnergyAdvisorActor.ChangesTopic, Self));
    }
}
