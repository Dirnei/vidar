using Vidar.Host.Energy;

namespace Vidar.Host.Tests.Energy;

public sealed class HoldsTests
{
    private static readonly TimeSpan Hold = TimeSpan.FromMinutes(5);
    private static readonly DateTimeOffset T0 = new(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(double minutes) => T0.AddMinutes(minutes);

    [Fact]
    public void Flag_TurnsOnOnlyAfterTheWholeHold()
    {
        var flag = new HeldFlag(Hold);

        Assert.False(flag.Update(true, At(0)));
        Assert.False(flag.Update(true, At(4.9)));
        Assert.True(flag.Update(true, At(5)));
    }

    [Fact]
    public void Flag_ShortSunnySpell_NeverTurnsOn()
    {
        var flag = new HeldFlag(Hold);

        Assert.False(flag.Update(true, At(0)));
        Assert.False(flag.Update(true, At(3)));
        Assert.False(flag.Update(false, At(3.1)));
        // The earlier three minutes do not count towards the next spell.
        Assert.False(flag.Update(true, At(4)));
        Assert.False(flag.Update(true, At(8.9)));
        Assert.True(flag.Update(true, At(9)));
    }

    [Fact]
    public void Flag_PassingCloud_StaysOn()
    {
        var flag = new HeldFlag(Hold);
        flag.Update(true, At(0));
        Assert.True(flag.Update(true, At(10)));

        Assert.True(flag.Update(false, At(10)));
        Assert.True(flag.Update(false, At(12)));
        Assert.True(flag.Update(true, At(12)));
        // The two minutes below are forgotten: another four minutes below do not turn it off.
        Assert.True(flag.Update(false, At(13)));
        Assert.True(flag.Update(false, At(17)));
    }

    [Fact]
    public void Flag_TurnsOffAfterTheWholeHoldBelow()
    {
        var flag = new HeldFlag(Hold);
        flag.Update(true, At(0));
        flag.Update(true, At(5));

        Assert.True(flag.Update(false, At(6)));
        Assert.True(flag.Update(false, At(10.9)));
        Assert.False(flag.Update(false, At(11)));
    }

    [Fact]
    public void Advice_AppearsOnlyAfterTheWholeHold()
    {
        var hold = new AdviceHold(Hold);
        var reduce = new AdviceCandidate(AdviceKinds.Reduce, 8);

        Assert.Null(hold.Update(reduce, At(0)));
        Assert.Null(hold.Update(reduce, At(3)));
        Assert.Equal(reduce, hold.Update(reduce, At(5)));
    }

    [Fact]
    public void Advice_IsWithdrawnAtOnce_AndStartsOver()
    {
        var hold = new AdviceHold(Hold);
        var plugIn = new AdviceCandidate(AdviceKinds.PlugIn, 6);
        hold.Update(plugIn, At(0));
        Assert.NotNull(hold.Update(plugIn, At(5)));

        Assert.Null(hold.Update(null, At(5.5)));
        Assert.Null(hold.Update(plugIn, At(6)));
        Assert.Null(hold.Update(plugIn, At(10.5)));
        Assert.NotNull(hold.Update(plugIn, At(11)));
    }

    [Fact]
    public void Advice_AnotherKind_StartsItsOwnHold()
    {
        var hold = new AdviceHold(Hold);
        var stop = new AdviceCandidate(AdviceKinds.Stop, null);
        hold.Update(new AdviceCandidate(AdviceKinds.Reduce, 8), At(0));
        Assert.NotNull(hold.Update(new AdviceCandidate(AdviceKinds.Reduce, 8), At(5)));

        Assert.Null(hold.Update(stop, At(6)));
        Assert.Null(hold.Update(stop, At(10)));
        Assert.Equal(stop, hold.Update(stop, At(11)));
    }

    [Fact]
    public void Advice_NamesTheLowestCurrentOfTheLastHoldPeriod()
    {
        var hold = new AdviceHold(Hold);
        hold.Update(new AdviceCandidate(AdviceKinds.Raise, 12), At(0));
        hold.Update(new AdviceCandidate(AdviceKinds.Raise, 10), At(2));
        hold.Update(new AdviceCandidate(AdviceKinds.Raise, 13), At(4));

        // 10 A was the least the spare power was enough for throughout.
        Assert.Equal(10, hold.Update(new AdviceCandidate(AdviceKinds.Raise, 13), At(5))!.Amps);
        // 10 A was still in force when the window opened at minute 3.
        Assert.Equal(10, hold.Update(new AdviceCandidate(AdviceKinds.Raise, 13), At(8))!.Amps);
        // From minute 4 on it was 13 A.
        Assert.Equal(13, hold.Update(new AdviceCandidate(AdviceKinds.Raise, 13), At(9.5))!.Amps);
    }

    [Fact]
    public void Advice_KeepsTheUrgentMarkOfThePresentCandidate()
    {
        var hold = new AdviceHold(Hold);
        hold.Update(new AdviceCandidate(AdviceKinds.PlugIn, 6), At(0));

        var held = hold.Update(new AdviceCandidate(AdviceKinds.PlugIn, 6, Urgent: true), At(5));

        Assert.True(held!.Urgent);
    }
}
