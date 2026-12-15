using System.Text.Json;
using Akka.Actor;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Vidar.Core.Model;
using Vidar.Host.Actors;
using Vidar.Host.Api;
using Vidar.Host.Energy;
using Vidar.Host.Persistence;
using Vidar.Host.Tests.Energy;
using Vidar.Host.Tests.Persistence;

namespace Vidar.Host.Tests.Api;

public sealed class EnergyControllerTests : TestKit
{
    // What the API hands to clients: camelCase, as ASP.NET Core serializes a controller's result.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly TimeZoneInfo Plus2 =
        TimeZoneInfo.CreateCustomTimeZone("test+2", TimeSpan.FromHours(2), "test+2", "test+2");

    private readonly InMemoryDeviceRepository _deviceRepo = new();
    private readonly IHistoryRepository _historyRepo = Substitute.For<IHistoryRepository>();
    private readonly IRequiredActor<EnergyAdvisorActor> _advisor = Substitute.For<IRequiredActor<EnergyAdvisorActor>>();
    // 14:00 local on 15 June 2026.
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero), Plus2);

    private EnergyController Controller() =>
        new(_advisor, _deviceRepo, _historyRepo, _time, NullLogger<EnergyController>.Instance);

    private void AdvisorAnswers(EnergySummary summary)
    {
        var responder = Sys.ActorOf(Props.Create(() => new Responder(summary)));
        _advisor.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(responder));
    }

    private static JsonElement Json(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        return JsonSerializer.SerializeToElement(ok.Value, Web);
    }

    private static DateTime Utc(int hour, int minute, int day = 15) =>
        new(2026, 6, day, hour, minute, 0, DateTimeKind.Utc);

    private static StateHistoryEntry Entry(Guid deviceId, string capability, object value, DateTime at) =>
        new() { DeviceId = deviceId, Capability = capability, Value = value, Timestamp = at };

    [Fact]
    public async Task Summary_HasTheAgreedShape()
    {
        var systemId = Guid.NewGuid();
        var carId = Guid.NewGuid();
        AdvisorAnswers(new EnergySummary(
            true, systemId, 5800, 1200, 1200, 4300, 78, -300, 4600, 4300, 300, 0, 0, 6, true, MainSources.Solar,
            [new ChargingAdvice(carId, "Model 3", AdviceKinds.PlugIn, 6, false)]));

        var json = Json(await Controller().GetSummary());

        Assert.True(json.GetProperty("available").GetBoolean());
        Assert.Equal(systemId, json.GetProperty("energySystemId").GetGuid());
        Assert.Equal(5800, json.GetProperty("solarW").GetInt32());
        Assert.Equal(1200, json.GetProperty("houseW").GetInt32());
        Assert.Equal(1200, json.GetProperty("consumptionW").GetInt32());
        Assert.Equal(4300, json.GetProperty("batteryW").GetInt32());
        Assert.Equal(78, json.GetProperty("batteryLevel").GetInt32());
        Assert.Equal(-300, json.GetProperty("gridW").GetInt32());
        Assert.Equal(4600, json.GetProperty("spareW").GetInt32());
        Assert.Equal(4300, json.GetProperty("toBatteryW").GetInt32());
        Assert.Equal(300, json.GetProperty("toGridW").GetInt32());
        Assert.Equal(0, json.GetProperty("fromGridW").GetInt32());
        Assert.Equal(0, json.GetProperty("fromBatteryW").GetInt32());
        Assert.Equal(6, json.GetProperty("spareAmps").GetInt32());
        Assert.True(json.GetProperty("enough").GetBoolean());
        Assert.Equal("solar", json.GetProperty("mainSource").GetString());

        var advice = Assert.Single(json.GetProperty("advice").EnumerateArray());
        Assert.Equal(carId, advice.GetProperty("deviceId").GetGuid());
        Assert.Equal("Model 3", advice.GetProperty("name").GetString());
        Assert.Equal("plug_in", advice.GetProperty("kind").GetString());
        Assert.Equal(6, advice.GetProperty("amps").GetInt32());
        Assert.False(advice.GetProperty("urgent").GetBoolean());
    }

    [Fact]
    public async Task Summary_StopAdvice_HasNoCurrent()
    {
        AdvisorAnswers(new EnergySummary(
            true, Guid.NewGuid(), 400, 2800, 2800, -600, 20, 1800, 0, 0, 0, 1800, 600, 0, false, MainSources.Grid,
            [new ChargingAdvice(Guid.NewGuid(), "Model 3", AdviceKinds.Stop, null, false)]));

        var json = Json(await Controller().GetSummary());

        var advice = Assert.Single(json.GetProperty("advice").EnumerateArray());
        Assert.Equal("stop", advice.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, advice.GetProperty("amps").ValueKind);
        Assert.Equal("grid", json.GetProperty("mainSource").GetString());
        Assert.Equal(1800, json.GetProperty("gridW").GetInt32());
    }

    [Fact]
    public async Task Summary_WithoutEnergySystem_IsUnavailableWithNoAdvice()
    {
        AdvisorAnswers(EnergySummary.Unavailable);

        var json = Json(await Controller().GetSummary());

        Assert.False(json.GetProperty("available").GetBoolean());
        Assert.Empty(json.GetProperty("advice").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("spareW").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("mainSource").ValueKind);
    }

    [Fact]
    public async Task Summary_AdvisorDoesNotAnswer_503()
    {
        _advisor.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IActorRef>(new TimeoutException()));

        var result = await Controller().GetSummary();

        Assert.Equal(503, Assert.IsType<StatusCodeResult>(result).StatusCode);
    }

    [Fact]
    public async Task Today_ReadsTheDayOfTheEnergySystemByCapabilityType_FromLocalMidnight()
    {
        var system = EnergyFakes.EnergySystem();
        await _deviceRepo.CreateAsync(system);
        await _deviceRepo.CreateAsync(EnergyFakes.Vehicle("Model 3"));
        _historyRepo.GetStateSeriesAsync(system.Id, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>())
            .Returns([
                // 00:05 and 00:10 local; stored numbers come in whatever numeric type they were written in.
                Entry(system.Id, "pv", 0, Utc(22, 5, day: 14)),
                Entry(system.Id, "home", 400, Utc(22, 5, day: 14)),
                Entry(system.Id, "home", 420L, Utc(22, 10, day: 14)),
                // 12:00 to 12:15 local.
                Entry(system.Id, "pv", 4000.0, Utc(10, 1)),
                Entry(system.Id, "pv", 6000.0, Utc(10, 9)),
                Entry(system.Id, "home", 1500.0, Utc(10, 3)),
                // Not one of the two capabilities, and not a number: neither is part of the curve.
                Entry(system.Id, "bat", 9999.0, Utc(10, 3)),
                Entry(system.Id, "pv", "n/a", Utc(10, 4)),
            ]);

        var json = Json(await Controller().GetToday());

        await _historyRepo.Received(1).GetStateSeriesAsync(
            system.Id,
            Arg.Is<IReadOnlyCollection<string>>(keys => keys.Count == 2 && keys.Contains("pv") && keys.Contains("home")),
            Utc(22, 0, day: 14),
            Utc(12, 0));

        Assert.Equal(15, json.GetProperty("intervalMinutes").GetInt32());
        Assert.Equal(new DateTimeOffset(2026, 6, 14, 22, 0, 0, TimeSpan.Zero), json.GetProperty("start").GetDateTimeOffset());
        // The value the day starts with is looked for before midnight, for both capabilities.
        await _historyRepo.Received(1).GetLastStateBeforeAsync(system.Id, "pv", Utc(22, 0, day: 14), Arg.Any<DateTime>());
        await _historyRepo.Received(1).GetLastStateBeforeAsync(system.Id, "home", Utc(22, 0, day: 14), Arg.Any<DateTime>());

        // 4 kW from 12:01 to 12:09, then 6 kW until now (14:00).
        Assert.Equal(11.63, json.GetProperty("producedKwh").GetDouble());

        var points = json.GetProperty("points").EnumerateArray().ToList();
        Assert.Equal(57, points.Count);

        Assert.Equal(new DateTimeOffset(2026, 6, 14, 22, 0, 0, TimeSpan.Zero), points[0].GetProperty("t").GetDateTimeOffset());
        Assert.Equal(0, points[0].GetProperty("solarW").GetInt32());
        Assert.Equal(410, points[0].GetProperty("consumptionW").GetInt32());

        // Nothing recorded between 00:15 and 00:30: the values did not change.
        Assert.Equal(0, points[1].GetProperty("solarW").GetInt32());
        Assert.Equal(420, points[1].GetProperty("consumptionW").GetInt32());

        Assert.Equal(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero), points[48].GetProperty("t").GetDateTimeOffset());
        // 12:00 to 12:15, weighted by time: 0 W for one minute, 4 kW for eight, 6 kW for six;
        // 420 W for three minutes, 1.5 kW for twelve.
        Assert.Equal(4533, points[48].GetProperty("solarW").GetInt32());
        Assert.Equal(1284, points[48].GetProperty("consumptionW").GetInt32());
    }

    [Fact]
    public async Task Today_StartsWithTheLastValueRecordedBeforeMidnight()
    {
        var system = EnergyFakes.EnergySystem();
        await _deviceRepo.CreateAsync(system);
        _historyRepo.GetStateSeriesAsync(system.Id, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>())
            .Returns([]);
        // Solar went to 0 W at 21:30 local yesterday and has not changed since.
        _historyRepo.GetLastStateBeforeAsync(system.Id, "pv", Utc(22, 0, day: 14), Arg.Any<DateTime>())
            .Returns(Entry(system.Id, "pv", 0, Utc(19, 30, day: 14)));

        var points = Json(await Controller().GetToday()).GetProperty("points").EnumerateArray().ToList();

        Assert.All(points, p => Assert.Equal(0, p.GetProperty("solarW").GetInt32()));
        Assert.All(points, p => Assert.Equal(JsonValueKind.Null, p.GetProperty("consumptionW").ValueKind));
    }

    [Fact]
    public async Task Today_WithoutEnergySystem_IsADayOfGaps()
    {
        await _deviceRepo.CreateAsync(EnergyFakes.Vehicle("Model 3"));

        var json = Json(await Controller().GetToday());

        Assert.Equal(0, json.GetProperty("producedKwh").GetDouble());
        var points = json.GetProperty("points").EnumerateArray().ToList();
        Assert.Equal(57, points.Count);
        Assert.All(points, p => Assert.Equal(JsonValueKind.Null, p.GetProperty("solarW").ValueKind));
        await _historyRepo.DidNotReceiveWithAnyArgs().GetStateSeriesAsync(default, default!, default, default);
    }

    private sealed class Responder : ReceiveActor
    {
        public Responder(EnergySummary summary) => Receive<GetEnergySummary>(_ => Sender.Tell(summary));
    }
}
