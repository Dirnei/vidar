namespace Vidar.Core.Capabilities;

// Well-known semantic capability types. The set is open: any other lowercase, dot-namespaced
// string is legal and treated as generic, so a worker newer than the host can introduce a type.
public static class CapabilityTypes
{
    public const string Generic = "generic";

    public const string Switch = "switch";
    public const string Light = "light";
    public const string LightColor = "light.color";
    public const string LightWhite = "light.white";
    public const string LightColorTemperature = "light.color_temperature";
    public const string Level = "level";
    public const string CoverPosition = "cover.position";

    public const string Temperature = "temperature";
    public const string Humidity = "humidity";
    public const string Illuminance = "illuminance";
    public const string Pressure = "pressure";
    public const string Battery = "battery";
    public const string Power = "power";
    public const string Energy = "energy";

    public const string Motion = "motion";
    public const string Contact = "contact";
    public const string Presence = "presence";
    public const string Smoke = "smoke";
    public const string Tamper = "tamper";
    public const string Button = "button";

    public const string ClimateTargetTemperature = "climate.target_temperature";
    public const string ClimateMode = "climate.mode";
    public const string ClimateValve = "climate.valve";
    // True while the zone is calling for heat right now; not the same as having a target set.
    public const string ClimateHeating = "climate.heating";

    public const string Fan = "fan";
    public const string FanSpeed = "fan.speed";
    public const string FanMode = "fan.mode";
    public const string FanPrefix = "fan.";

    public const string Scene = "scene";

    public const string VacuumPrefix = "vacuum.";

    public const string MediaPrefix = "media.";
    public const string MediaPower = "media.power";
    public const string MediaPlayback = "media.playback";
    public const string MediaVolume = "media.volume";
    public const string MediaMute = "media.mute";
    public const string MediaTrack = "media.track";
    public const string MediaNowPlaying = "media.now_playing";
    public const string MediaSource = "media.source";
    public const string MediaApp = "media.app";
    // A remote-control key press (navigation, channel, transport).
    public const string MediaKey = "media.key";

    public const string CameraSnapshot = "camera.snapshot";
    public const string Update = "update";

    public const string EnergySolarPower = "energy.solar_power";
    public const string EnergyGridPower = "energy.grid_power";
    public const string EnergyConsumptionPower = "energy.consumption_power";
    public const string EnergyBatteryPower = "energy.battery_power";
    public const string EnergyBatteryLevel = "energy.battery_level";
    public const string EnergyAutarky = "energy.autarky";
    public const string EnergySelfConsumption = "energy.self_consumption";
    public const string EnergyPrefix = "energy.";

    public const string WeatherPrefix = "weather.";

    // A vehicle's charging values, whatever integration it comes from. The charging current
    // declares the Min and Max the vehicle accepts.
    public const string VehicleBatteryLevel = "vehicle.battery_level";
    public const string VehicleRange = "vehicle.range";
    public const string VehicleCharging = "vehicle.charging";
    public const string VehicleChargePower = "vehicle.charge_power";
    public const string VehicleChargeCurrent = "vehicle.charge_current";
    public const string VehicleChargeLimit = "vehicle.charge_limit";
    public const string VehiclePluggedIn = "vehicle.plugged_in";
    public const string VehicleAtHome = "vehicle.at_home";
    public const string VehicleLocked = "vehicle.locked";
    public const string VehicleInsideTemperature = "vehicle.inside_temperature";
    public const string VehiclePrefix = "vehicle.";

    // A calendar's values, whichever integration it comes from.
    public const string CalendarEventActive = "calendar.event_active";
    public const string CalendarNextEvent = "calendar.next_event";
    // The start of the next event as an ISO 8601 instant; empty when nothing is ahead.
    public const string CalendarNextStart = "calendar.next_start";
    public const string CalendarEventsToday = "calendar.events_today";
    public const string CalendarPrefix = "calendar.";
}
