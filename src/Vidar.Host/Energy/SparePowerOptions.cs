namespace Vidar.Host.Energy;

/// <summary>
/// The fixed charging rule. One place for its numbers; deliberately not a setting.
/// </summary>
public sealed record SparePowerOptions
{
    public int Phases { get; init; } = 3;
    public double Volts { get; init; } = 230;
    // What the wallbox accepts.
    public int MinAmps { get; init; } = 5;
    public int MaxAmps { get; init; } = 16;
    // How long a condition must hold before "enough" or a piece of advice appears, and how long
    // "enough" survives below the minimum.
    public TimeSpan Hold { get; init; } = TimeSpan.FromMinutes(5);
    // House battery level from which "plug in" is urgent: the surplus is about to go to the grid.
    public double UrgentBatteryLevel { get; init; } = 90;
    // A charging car is left alone while the spare current is within this many amperes of its own.
    public int ToleranceAmps { get; init; } = 1;

    public double WattsPerAmp => Phases * Volts;
}
