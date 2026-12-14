namespace Vidar.Host.Energy;

/// <summary>
/// The system clock with the house's time zone as its local zone. "Today" is a local day, and a
/// container usually runs in UTC, so the zone can be named explicitly.
/// </summary>
public sealed class HouseTime(TimeZoneInfo zone) : TimeProvider
{
    public override TimeZoneInfo LocalTimeZone => zone;

    /// <summary>VIDAR_TIMEZONE = an IANA zone id such as Europe/Vienna; without it (or with one
    /// the system does not know) the zone of the machine.</summary>
    public static TimeProvider FromEnvironment()
    {
        var id = Environment.GetEnvironmentVariable("VIDAR_TIMEZONE");
        if (string.IsNullOrWhiteSpace(id)) return System;
        try
        {
            return new HouseTime(TimeZoneInfo.FindSystemTimeZoneById(id.Trim()));
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return System;
        }
    }
}
