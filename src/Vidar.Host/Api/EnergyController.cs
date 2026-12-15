using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Capabilities;
using Vidar.Host.Actors;
using Vidar.Host.Energy;
using Vidar.Host.Persistence;

namespace Vidar.Host.Api;

[ApiController]
[Route("api/energy")]
public sealed class EnergyController : ControllerBase
{
    private readonly IRequiredActor<EnergyAdvisorActor> _advisor;
    private readonly IDeviceRepository _deviceRepo;
    private readonly IHistoryRepository _historyRepo;
    private readonly TimeProvider _time;
    private readonly ILogger<EnergyController> _logger;

    public EnergyController(
        IRequiredActor<EnergyAdvisorActor> advisor,
        IDeviceRepository deviceRepo,
        IHistoryRepository historyRepo,
        TimeProvider time,
        ILogger<EnergyController> logger)
    {
        _advisor = advisor;
        _deviceRepo = deviceRepo;
        _historyRepo = historyRepo;
        _time = time;
        _logger = logger;
    }

    // How far before midnight the value the day starts with is looked for.
    private static readonly TimeSpan CarryOverLookBack = TimeSpan.FromDays(3);

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary()
    {
        try
        {
            var advisor = await _advisor.GetAsync();
            var summary = await advisor.Ask<EnergySummary>(GetEnergySummary.Instance, TimeSpan.FromSeconds(3));
            return Ok(summary);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The energy advisor did not answer");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    // Today's curve is read from the recorded history, so it is there whether or not the energy
    // system is reachable right now.
    [HttpGet("today")]
    public async Task<IActionResult> GetToday()
    {
        var now = _time.GetUtcNow();
        var zone = _time.LocalTimeZone;

        var system = (await _deviceRepo.GetAllAsync())
            .Where(EnergyDeviceReader.IsEnergySystem)
            .OrderBy(d => d.Id)
            .FirstOrDefault();
        if (system is null)
            return Ok(EnergyCurve.Build(now, zone, [], []));

        var solar = EnergyDeviceReader.Capability(system, CapabilityTypes.EnergySolarPower)!;
        var consumption = EnergyDeviceReader.Capability(system, CapabilityTypes.EnergyConsumptionPower)!;

        var start = EnergyCurve.LocalMidnight(now, zone);
        var entries = await _historyRepo.GetStateSeriesAsync(
            system.Id, [solar.Key, consumption.Key], start.UtcDateTime, now.UtcDateTime);
        // The history holds changes: what was in effect at midnight is the last value recorded
        // before it. Looked for no further back than a few days, so the search stays short.
        foreach (var key in new[] { solar.Key, consumption.Key }.Distinct())
        {
            var before = await _historyRepo.GetLastStateBeforeAsync(
                system.Id, key, start.UtcDateTime, start.UtcDateTime - CarryOverLookBack);
            if (before is not null) entries.Add(before);
        }

        IEnumerable<(DateTimeOffset At, double Watts)> Series(CapabilityDescriptor capability)
        {
            var factor = EnergyDeviceReader.WattsFactor(capability);
            foreach (var entry in entries)
            {
                if (entry.Capability != capability.Key) continue;
                if (!EnergyDeviceReader.TryNumber(entry.Value, out var value)) continue;
                // History timestamps are UTC, whatever kind the driver hands back.
                yield return (new DateTimeOffset(DateTime.SpecifyKind(entry.Timestamp, DateTimeKind.Utc)), value * factor);
            }
        }

        return Ok(EnergyCurve.Build(now, zone, Series(solar), Series(consumption)));
    }
}
