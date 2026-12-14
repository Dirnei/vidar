using Vidar.Core.Capabilities;

namespace Vidar.Core.Tests.Capabilities;

public sealed class DeviceClassInferenceTests
{
    private static CapabilityDescriptor Cap(string key, UnitType unit) =>
        new() { Key = key, Label = key, Unit = unit };

    private static string Infer(params CapabilityDescriptor[] caps) => DeviceClassInference.Infer(caps);

    private static string InferWithFeatures(string features, params CapabilityDescriptor[] caps) =>
        DeviceClassInference.Infer(caps, new Dictionary<string, string> { ["features"] = features });

    private static readonly CapabilityDescriptor Switch = Cap("switch", UnitType.OnOff);
    private static readonly CapabilityDescriptor Light = Cap("light", UnitType.OnOff);
    private static readonly CapabilityDescriptor Cover = Cap("cover", UnitType.Percent);
    private static readonly CapabilityDescriptor Power = Cap("power", UnitType.Watts);
    private static readonly CapabilityDescriptor Energy = Cap("energy", UnitType.WattHours);
    private static readonly CapabilityDescriptor Temperature = Cap("temperature", UnitType.Celsius);
    private static readonly CapabilityDescriptor Humidity = Cap("humidity", UnitType.Percent);
    private static readonly CapabilityDescriptor Motion = Cap("motion", UnitType.Detected);

    // --- every branch of the former frontend deriveDeviceType ---

    [Fact] public void Camera() => Assert.Equal(DeviceClasses.Camera, Infer(Cap("camera", UnitType.Url), Cap("cameraState", UnitType.Text)));

    [Fact] public void Light_() => Assert.Equal(DeviceClasses.Light, Infer(Light, Power, Energy));

    [Fact] public void Cover_() => Assert.Equal(DeviceClasses.Cover, Infer(Cover, Power));

    [Fact] public void Switch_() => Assert.Equal(DeviceClasses.Switch, Infer(Switch, Power, Energy));

    [Fact] public void SwitchWithLight_IsALight() => Assert.Equal(DeviceClasses.Light, Infer(Switch, Light));

    [Fact] public void ContactSensor() => Assert.Equal(DeviceClasses.ContactSensor, Infer(Cap("contact", UnitType.OpenClosed), Cap("battery", UnitType.Percent)));

    [Fact] public void MotionSensor() => Assert.Equal(DeviceClasses.MotionSensor, Infer(Motion, Cap("illuminance", UnitType.Lux)));

    [Fact] public void MotionWithSwitch_IsASwitch() => Assert.Equal(DeviceClasses.Switch, Infer(Motion, Switch));

    [Fact] public void MotionWithLight_IsALight() => Assert.Equal(DeviceClasses.Light, Infer(Motion, Light));

    [Fact] public void Remote() => Assert.Equal(DeviceClasses.Remote, Infer(Cap("action", UnitType.Text), Cap("battery", UnitType.Percent)));

    [Fact] public void Presence() => Assert.Equal(DeviceClasses.Presence, Infer(Cap("presence", UnitType.Detected)));

    [Theory]
    [InlineData("switching", DeviceClasses.NetworkSwitch)]
    [InlineData("routing", DeviceClasses.NetworkRouter)]
    [InlineData("access_point", DeviceClasses.NetworkAccessPoint)]
    [InlineData("switching,access_point", DeviceClasses.NetworkSwitch)]
    public void NetworkDevices_FromUniFiFeaturesMetadata(string features, string expected)
    {
        Assert.Equal(expected, InferWithFeatures(features,
            Cap("uptime", UnitType.Number), Cap("cpuUtilization", UnitType.Percent)));
    }

    [Fact] public void PowerMeter_FromPower() => Assert.Equal(DeviceClasses.PowerMeter, Infer(Power));

    [Fact] public void PowerMeter_FromEnergy() => Assert.Equal(DeviceClasses.PowerMeter, Infer(Energy, Temperature));

    [Fact] public void Sensor_FromTemperature() => Assert.Equal(DeviceClasses.Sensor, Infer(Temperature));

    [Fact] public void Sensor_FromHumidity() => Assert.Equal(DeviceClasses.Sensor, Infer(Humidity, Cap("battery", UnitType.Percent)));

    // --- extensions ---

    [Fact]
    public void Climate() => Assert.Equal(DeviceClasses.Climate,
        Infer(Temperature, Cap("target_temp", UnitType.Celsius), Cap("climate_mode", UnitType.Number), Cap("valve", UnitType.Percent)));

    [Fact]
    public void Vacuum() => Assert.Equal(DeviceClasses.Vacuum,
        Infer(Cap("vacuum.state", UnitType.Text), Cap("vacuum.battery", UnitType.Percent), Cap("vacuum.start", UnitType.Action)));

    [Fact]
    public void Fan_EvenWithALight() => Assert.Equal(DeviceClasses.Fan,
        Infer(Cap("fan", UnitType.OnOff), Cap("fan_speed", UnitType.Number), Cap("mode", UnitType.Number), Light));

    [Fact]
    public void Fan_FromSpeedAlone() => Assert.Equal(DeviceClasses.Fan,
        Infer(Cap("power", UnitType.OnOff), Cap("fan_speed", UnitType.Number), Temperature));

    [Fact]
    public void MediaPlayer_FromLegacyKeys() => Assert.Equal(DeviceClasses.MediaPlayer,
        Infer(Cap("power", UnitType.OnOff), Cap("volume", UnitType.Percent), Cap("mute", UnitType.OnOff)));

    [Fact]
    public void MediaPlayer_FromDeclaredType() => Assert.Equal(DeviceClasses.MediaPlayer,
        Infer(new CapabilityDescriptor { Key = "x", Label = "X", Unit = UnitType.Text, Type = "media.something_new" }));

    [Fact]
    public void EnergySystem() => Assert.Equal(DeviceClasses.EnergySystem,
        Infer(Cap("solarProduction", UnitType.Watts), Cap("gridPower", UnitType.Watts), Cap("batteryCharge", UnitType.Percent)));

    [Fact]
    public void WeatherStation() => Assert.Equal(DeviceClasses.WeatherStation,
        Infer(Cap("outdoorTemperature", UnitType.Celsius), Cap("windSpeed", UnitType.KilometersPerHour), Cap("rainRate", UnitType.Millimeters)));

    [Fact]
    public void Vehicle_FromDeclaredTypes() => Assert.Equal(DeviceClasses.Vehicle,
        Infer(
            new CapabilityDescriptor { Key = "charging", Label = "Charging", Unit = UnitType.OnOff, Commandable = true, Type = CapabilityTypes.VehicleCharging },
            new CapabilityDescriptor { Key = "charge_amps", Label = "Charging current", Unit = UnitType.Number, Commandable = true, Min = 5, Max = 48, Type = CapabilityTypes.VehicleChargeCurrent },
            new CapabilityDescriptor { Key = "sentry", Label = "Sentry", Unit = UnitType.OnOff, Commandable = true, Type = CapabilityTypes.Switch }));

    [Fact] public void Unknown_WhenNothingMatches() => Assert.Equal(DeviceClasses.Unknown, Infer(Cap("mystery", UnitType.Number)));

    [Fact] public void Unknown_WhenEmpty() => Assert.Equal(DeviceClasses.Unknown, Infer());

    [Fact]
    public void Unknown_ForNetworkKeysWithoutFeatures() =>
        Assert.Equal(DeviceClasses.Unknown, Infer(Cap("uptime", UnitType.Number)));

    [Fact]
    public void DeclaredTypes_AreUsed_NotTheKeys()
    {
        // Same key `power`, two meanings: the type decides.
        var tvPower = new CapabilityDescriptor { Key = "power", Label = "Power", Unit = UnitType.OnOff, Type = CapabilityTypes.MediaPower };
        Assert.Equal(DeviceClasses.MediaPlayer, Infer(tvPower));
        Assert.Equal(DeviceClasses.PowerMeter, Infer(Power));
        Assert.Equal(DeviceClasses.Switch, Infer(Cap("power", UnitType.OnOff)));
    }
}
