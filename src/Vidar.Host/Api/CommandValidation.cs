using System.Text.Json;
using Vidar.Core.Capabilities;
using Vidar.Core.Model;

namespace Vidar.Host.Api;

public enum CommandValidationMode
{
    // A command that fails validation is rejected with 400 and never reaches the plugin.
    Enforce,
    // A failing command is logged and forwarded unchanged (escape hatch / live audit).
    Warn,
}

/// <summary>
/// How command validation behaves, read once at startup from <c>VIDAR_COMMAND_VALIDATION</c>
/// (<c>enforce</c>, the default, or <c>warn</c>) and injected into the command controllers.
/// </summary>
public sealed class CommandValidationOptions
{
    public const string EnvironmentVariable = "VIDAR_COMMAND_VALIDATION";

    public CommandValidationOptions(CommandValidationMode mode) => Mode = mode;

    public CommandValidationMode Mode { get; }
    public bool Enforce => Mode == CommandValidationMode.Enforce;

    public static CommandValidationOptions Parse(string? raw) =>
        new(string.Equals(raw?.Trim(), "warn", StringComparison.OrdinalIgnoreCase)
            ? CommandValidationMode.Warn
            : CommandValidationMode.Enforce);

    public static CommandValidationOptions FromEnvironment() =>
        Parse(Environment.GetEnvironmentVariable(EnvironmentVariable));
}

/// <summary>Body of the 400 returned for a rejected command.</summary>
public sealed record CommandRejectedResponse(string Code, string Message, string CapabilityKey);

public static class CommandValue
{
    /// <summary>
    /// Turns a request-body value into something that survives Akka serialization and that
    /// <see cref="CommandValidator"/> understands: a primitive (<c>double</c>,
    /// <c>bool</c>, <c>string</c>), null, or - for a JSON object - a
    /// <c>Dictionary&lt;string, object&gt;</c> of converted values.
    /// </summary>
    public static object? FromJson(object? value)
    {
        if (value is not JsonElement el) return value;
        switch (el.ValueKind)
        {
            case JsonValueKind.Number:
                // Always a double, exactly as before this converter existed (the old ternary
                // `TryGetInt64 ? long : double` had the natural type double). Every plugin's
                // command builder is written against that, so integers must not turn into longs.
                return el.GetDouble();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.String:
                return el.GetString();
            case JsonValueKind.Object:
                var dict = new Dictionary<string, object>();
                foreach (var prop in el.EnumerateObject())
                    dict[prop.Name] = FromJson(prop.Value)!;
                return dict;
            case JsonValueKind.Array:
                return el.EnumerateArray().Select(e => FromJson(e)!).ToList();
            default:
                return null;
        }
    }
}

public static class DeviceClassResolver
{
    /// <summary>The device class the API reports: the stored one, else inferred, never null.</summary>
    public static string Resolve(DeviceConfiguration device) =>
        string.IsNullOrWhiteSpace(device.DeviceClass)
            ? DeviceClassInference.Infer(device.Capabilities, device.Settings)
            : device.DeviceClass;

    public static string Resolve(DiscoveredDevice device) =>
        string.IsNullOrWhiteSpace(device.DeviceClass)
            ? DeviceClassInference.Infer(device.Capabilities, device.Metadata)
            : device.DeviceClass;
}
