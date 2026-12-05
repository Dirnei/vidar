using System.Text.Json;
using Vidar.Core.Wire;
using Xunit;

namespace Vidar.Communication.Dreo.Tests;

// Commands arrive as typed wire values: a whole number is a number, whatever width it was boxed as.
public class DreoCommandValueTests
{
    public static TheoryData<object> Zero => new() { 0, 0L, 0d, 0f };

    [Theory]
    [MemberData(nameof(Zero))]
    public void FanSpeedZero_OfAnyWidth_IsSentAsZero(object boxed)
    {
        var payload = DreoCommandBuilder.Build("fan_speed", CapabilityValue.From(boxed));

        Assert.Equal(0, JsonDocument.Parse(payload!).RootElement.GetProperty("windlevel").GetInt32());
    }

    [Fact]
    public void FanSpeedZero_ReadFromTheWireJson_IsSentAsZero()
    {
        var value = JsonSerializer.Deserialize<CapabilityValue>("0")!;

        var payload = DreoCommandBuilder.Build("fan_speed", value);

        Assert.Equal(0, JsonDocument.Parse(payload!).RootElement.GetProperty("windlevel").GetInt32());
    }

    [Fact]
    public void LightFields_ReadFromTheWireJson_AreApplied()
    {
        var value = JsonSerializer.Deserialize<CapabilityValue>("{\"on\":true,\"brightness\":30}")!;

        var root = JsonDocument.Parse(DreoCommandBuilder.Build("light", value)!).RootElement;

        Assert.True(root.GetProperty("lighton").GetBoolean());
        Assert.Equal(30, root.GetProperty("brightness").GetInt32());
    }
}
