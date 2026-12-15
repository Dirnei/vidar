using Vidar.Communication.Ecowitt;
using Vidar.Core.Capabilities;

namespace Vidar.Communication.Ecowitt.Tests;

public sealed class EcowittCapabilityModelTests
{
    private static Dictionary<string, CapabilityDescriptor> Caps() =>
        EcowittStateMapper.BuildCapabilities(EcowittStateMapper.ParsePayload(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "gw3001-sample.txt"))))
            .ToDictionary(c => c.Key);

    [Fact]
    public void Class_is_weather_station()
    {
        Assert.Equal(DeviceClasses.WeatherStation, EcowittStateMapper.DeviceClass);
    }

    [Theory]
    [InlineData("outdoorTemperature", "temperature")]
    [InlineData("indoorTemperature", "temperature")]
    [InlineData("outdoorHumidity", "humidity")]
    [InlineData("indoorHumidity", "humidity")]
    [InlineData("pressure", "pressure")]
    public void Plain_sensor_quantities_use_the_plain_sensor_types(string key, string type)
    {
        Assert.Equal(type, Caps()[key].Type);
    }

    [Fact]
    public void Everything_else_is_a_weather_type()
    {
        var plain = new HashSet<string> { "temperature", "humidity", "pressure" };

        var others = Caps().Values.Where(c => !plain.Contains(c.Type!)).ToList();

        Assert.NotEmpty(others);
        Assert.All(others, c => Assert.StartsWith("weather.", c.Type));
        Assert.Equal("weather.wind_speed", Caps()["windSpeed"].Type);
        Assert.Equal("weather.uv_index", Caps()["uvIndex"].Type);
    }

    [Fact]
    public void No_capability_is_left_generic_and_all_declare_their_kind()
    {
        Assert.All(Caps().Values, c => Assert.NotEqual(CapabilityTypes.Generic, c.Type));
        Assert.All(Caps().Values, c => Assert.NotNull(c.Kind));
        Assert.All(Caps().Values.Where(c => c.Unit != UnitType.YesNo), c => Assert.Equal(ValueKind.Numeric, c.Kind));
    }

    [Fact]
    public void Every_capability_is_kept_forever_and_recorded_on_every_change()
    {
        var caps = Caps().Values.ToList();
        caps.AddRange(EcowittStateMapper.BuildCapabilities(new Dictionary<string, string> { ["wh65batt"] = "0" }));

        Assert.NotEmpty(caps);
        Assert.All(caps, c =>
        {
            Assert.NotNull(c.History);
            Assert.True(c.History.KeepForever);
            Assert.True(c.History.Record);
            Assert.Null(c.History.Tolerance);
            Assert.Null(c.History.MinIntervalSeconds);
        });
    }

    [Fact]
    public void Battery_flag_is_a_boolean_weather_type()
    {
        var caps = EcowittStateMapper.BuildCapabilities(new Dictionary<string, string> { ["wh65batt"] = "0" });

        var battery = Assert.Single(caps);
        Assert.Equal("weather.battery_low", battery.Type);
        Assert.Equal(ValueKind.Boolean, battery.Kind);
    }
}
