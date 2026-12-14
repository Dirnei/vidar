using Vidar.Core.Capabilities;
using Vidar.Core.Model;
using Vidar.Host.Energy;

namespace Vidar.Host.Tests.Energy;

public sealed class EnergyDeviceReaderTests
{
    [Fact]
    public void EnergySystem_IsFoundByClassAndReadByType()
    {
        var system = EnergyFakes.EnergySystem();
        var state = EnergyFakes.EnergyState(solar: 5800, consumption: 1200, battery: 4300, grid: -300, level: 78);

        Assert.True(EnergyDeviceReader.IsEnergySystem(system));
        Assert.False(EnergyDeviceReader.IsVehicle(system));
        Assert.Equal(new EnergyFlows(5800, 1200, 4300, -300, 78), EnergyDeviceReader.ReadFlows(system, state));
    }

    [Fact]
    public void EnergySystem_WithoutSolarAndConsumption_IsNotOne()
    {
        var meter = new DeviceConfiguration
        {
            Id = Guid.NewGuid(), Name = "Meter", CommunicationType = "x", NativeId = "m", DeviceClass = DeviceClasses.EnergySystem,
            Capabilities = [new CapabilityDescriptor { Key = "grid", Label = "Grid", Unit = UnitType.Watts, Type = CapabilityTypes.EnergyGridPower }],
        };

        Assert.False(EnergyDeviceReader.IsEnergySystem(meter));
    }

    [Fact]
    public void Flows_AreUnknownUntilSolarAndConsumptionAreReported()
    {
        var system = EnergyFakes.EnergySystem();

        Assert.Null(EnergyDeviceReader.ReadFlows(system, new Dictionary<string, object?> { ["pv"] = 100 }));
    }

    [Fact]
    public void Vehicle_IsFoundByClassAndReadByType_WhateverItsKeys()
    {
        var car = EnergyFakes.Vehicle("Model 3");
        var state = EnergyFakes.VehicleState(atHome: true, pluggedIn: true, charging: true, powerKw: 5.52, amps: 8, level: 41, limit: 80);

        Assert.True(EnergyDeviceReader.IsVehicle(car));
        var snapshot = EnergyDeviceReader.ReadVehicle(car, state);

        // The car reports kilowatts; everything in the host is in watts.
        Assert.Equal(new VehicleSnapshot(car.Id, "Model 3", true, true, true, 5520, 8, 41, 80), snapshot);
    }

    [Fact]
    public void Vehicle_ValuesNotReportedOrNotProvided_AreUnknown()
    {
        var car = EnergyFakes.Vehicle("Model 3");

        var snapshot = EnergyDeviceReader.ReadVehicle(car, new Dictionary<string, object?>());

        Assert.Equal(new VehicleSnapshot(car.Id, "Model 3", null, null, null, null, null, null, null), snapshot);
    }

    [Theory]
    [InlineData(5, 5.0)]
    [InlineData(5L, 5.0)]
    [InlineData(5.5, 5.5)]
    [InlineData("5.5", 5.5)]
    public void StoredNumbers_AreReadInAnyNumericType(object stored, double expected)
    {
        Assert.True(EnergyDeviceReader.TryNumber(stored, out var number));
        Assert.Equal(expected, number);
    }

    [Fact]
    public void StoredValues_ThatAreNoNumber_AreNotRead()
    {
        Assert.False(EnergyDeviceReader.TryNumber(null, out _));
        Assert.False(EnergyDeviceReader.TryNumber("n/a", out _));
        Assert.False(EnergyDeviceReader.TryNumber(double.NaN, out _));
    }
}
