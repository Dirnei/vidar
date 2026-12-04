using Vidar.Core.Capabilities;
using Vidar.Core.Model;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Persistence;

public sealed class CapabilityModelMigrationTests
{
    private static CapabilityDescriptor Cap(string key, UnitType unit, bool commandable = false) =>
        new() { Key = key, Label = key, Unit = unit, Commandable = commandable };

    private static DeviceConfiguration Device(string nativeId, params CapabilityDescriptor[] caps) => new()
    {
        Id = Guid.NewGuid(), Name = nativeId, CommunicationType = "shelly", NativeId = nativeId,
        Capabilities = caps.ToList(),
    };

    private static DiscoveredDevice Discovered(string nativeId, Dictionary<string, string>? metadata,
        params CapabilityDescriptor[] caps) => new()
    {
        Id = Guid.NewGuid(), CommunicationType = "unifi", NativeId = nativeId,
        Capabilities = caps.ToList(), Metadata = metadata ?? new(), DiscoveredAt = DateTime.UtcNow,
    };

    [Fact]
    public async Task StoredRelay_GetsTypesShapesAndClass_WithoutReOnboarding()
    {
        var relay = Device("relay", Cap("switch", UnitType.OnOff, true), Cap("power", UnitType.Watts), Cap("energy", UnitType.WattHours));
        var devices = new InMemoryDeviceRepository(relay);

        await DataMigration.UpgradeCapabilityModelAsync(devices, new InMemoryDiscoveredDeviceRepository());

        var stored = (await devices.GetByIdAsync(relay.Id))!;
        Assert.Equal(new[] { "switch", "power", "energy" }, stored.Capabilities.Select(c => c.Type));
        Assert.Equal(new ValueKind?[] { ValueKind.Boolean, ValueKind.Numeric, ValueKind.Numeric },
            stored.Capabilities.Select(c => c.Kind));
        Assert.Equal(DeviceClasses.Switch, stored.DeviceClass);
        Assert.Equal(relay.Id, stored.Id);
    }

    [Fact]
    public async Task StoredLight_BecomesComposite_AndUnknownKeysBecomeGeneric()
    {
        var light = Device("dimmer", Cap("light", UnitType.OnOff, true), Cap("someVendorKey", UnitType.Number));
        var devices = new InMemoryDeviceRepository(light);

        await DataMigration.UpgradeCapabilityModelAsync(devices, new InMemoryDiscoveredDeviceRepository());

        var caps = (await devices.GetByIdAsync(light.Id))!.Capabilities;
        Assert.Equal(ValueKind.Composite, caps[0].Kind);
        Assert.Equal(new[] { "on", "brightness" }, caps[0].Fields!.Select(f => f.Key));
        Assert.Equal(CapabilityTypes.Generic, caps[1].Type);
        Assert.Equal(ValueKind.Numeric, caps[1].Kind);
        Assert.Equal(DeviceClasses.Light, light.DeviceClass);
    }

    [Fact]
    public async Task DiscoveredDevices_AreUpgraded_UsingTheirMetadataForTheClass()
    {
        var ap = Discovered("ap", new() { ["features"] = "access_point" }, Cap("uptime", UnitType.Number));
        var discovered = new InMemoryDiscoveredDeviceRepository(ap);

        await DataMigration.UpgradeCapabilityModelAsync(new InMemoryDeviceRepository(), discovered);

        var stored = (await discovered.GetByIdAsync(ap.Id))!;
        Assert.Equal(DeviceClasses.NetworkAccessPoint, stored.DeviceClass);
        Assert.Equal(CapabilityTypes.Generic, stored.Capabilities[0].Type);
    }

    [Fact]
    public async Task ConfiguredDevice_UsesItsSettingsForTheClass()
    {
        var sw = Device("usw", Cap("uptime", UnitType.Number));
        sw.Settings["features"] = "switching";

        await DataMigration.UpgradeCapabilityModelAsync(new InMemoryDeviceRepository(sw), new InMemoryDiscoveredDeviceRepository());

        Assert.Equal(DeviceClasses.NetworkSwitch, sw.DeviceClass);
    }

    [Fact]
    public async Task DeclaredValues_AreNotOverwritten()
    {
        var declared = new CapabilityDescriptor
        {
            Key = "power", Label = "Power", Unit = UnitType.OnOff, Commandable = true,
            Type = CapabilityTypes.MediaPower, Kind = ValueKind.Boolean,
        };
        var tv = Device("tv", declared);
        tv.DeviceClass = DeviceClasses.Tv;
        var devices = new InMemoryDeviceRepository(tv);

        var written = await DataMigration.UpgradeCapabilityModelAsync(devices, new InMemoryDiscoveredDeviceRepository());

        Assert.Equal(0, written);
        Assert.Equal(0, devices.Writes);
        Assert.Same(declared, tv.Capabilities[0]);
        Assert.Equal(DeviceClasses.Tv, tv.DeviceClass);
    }

    [Fact]
    public async Task SecondRun_WritesNothing()
    {
        var devices = new InMemoryDeviceRepository(
            Device("relay", Cap("switch", UnitType.OnOff, true), Cap("power", UnitType.Watts)),
            Device("light", Cap("light", UnitType.OnOff, true)),
            Device("mystery", Cap("whatever", UnitType.Text)),
            Device("empty"));
        var discovered = new InMemoryDiscoveredDeviceRepository(
            Discovered("ap", new() { ["features"] = "access_point" }, Cap("uptime", UnitType.Number)),
            Discovered("vac", null, Cap("vacuum.state", UnitType.Text), Cap("vacuum.dock", UnitType.Action, true)));

        var first = await DataMigration.UpgradeCapabilityModelAsync(devices, discovered);

        Assert.Equal(6, first);
        Assert.Equal(4, devices.Writes);
        Assert.Equal(2, discovered.Writes);

        var second = await DataMigration.UpgradeCapabilityModelAsync(devices, discovered);

        Assert.Equal(0, second);
        Assert.Equal(4, devices.Writes);
        Assert.Equal(2, discovered.Writes);
    }
}
