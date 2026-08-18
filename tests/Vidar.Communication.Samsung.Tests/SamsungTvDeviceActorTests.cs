using Akka.Actor;
using Akka.TestKit.Xunit2;
using Vidar.Communication.Samsung;
using Vidar.Core.Messages;

namespace Vidar.Communication.Samsung.Tests;

public class SamsungTvDeviceActorTests : TestKit
{
    // TEST-NET-1 (RFC 5737) — unroutable, so ConnectAsync fails fast and just schedules a reconnect.
    static SamsungConfig Cfg() => new("192.0.2.10", "dev1", "AA:BB:CC:DD:EE:FF", "tok", "UE55", "Living Room TV");

    [Fact]
    public void Constructs_and_ignores_unknown_command_without_throwing()
    {
        var actor = Sys.ActorOf(SamsungTvDeviceActor.Props(Cfg(), Guid.NewGuid()));
        actor.Tell(new DeviceCommand(Guid.NewGuid(), "samsung", "dev1", "nonsense", 0));
        ExpectNoMsg(TimeSpan.FromMilliseconds(300)); // no crash, no reply
    }

    [Fact]
    public void Power_on_command_does_not_throw_when_disconnected()
    {
        var actor = Sys.ActorOf(SamsungTvDeviceActor.Props(Cfg(), Guid.NewGuid()));
        actor.Tell(new DeviceCommand(Guid.NewGuid(), "samsung", "dev1", "power", true)); // triggers WoL
        ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void Does_not_announce_capabilities_for_a_tv_it_never_reached()
    {
        // The announcement carries frameTv, and a TV that never answered reports false. Announcing
        // that would republish a Frame's capabilities without art_mode and take the toggle away.
        var probe = CreateTestProbe();
        Sys.ActorOf(Props.Create(() => new ParentForwarder(probe.Ref,
            SamsungTvDeviceActor.Props(Cfg(), Guid.NewGuid(), TimeSpan.FromMilliseconds(100)))));

        // Several announce windows pass; the host at 192.0.2.10 is unroutable, so nothing is known.
        probe.ExpectNoMsg(TimeSpan.FromMilliseconds(600));
    }

    // Relays everything the child sends its parent to a probe.
    private sealed class ParentForwarder : ReceiveActor
    {
        public ParentForwarder(IActorRef probe, Props childProps)
        {
            Context.ActorOf(childProps, "tv");
            ReceiveAny(m => probe.Tell(m));
        }
    }
}
