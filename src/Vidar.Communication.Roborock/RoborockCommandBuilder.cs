using System.Text.Json;
using Vidar.Core.Wire;

namespace Vidar.Communication.Roborock;

public static class RoborockCommandBuilder
{
    private static readonly HashSet<string> Known = new()
    {
        "vacuum.start", "vacuum.stop", "vacuum.pause", "vacuum.dock",
        "vacuum.locate", "vacuum.resume", "vacuum.fanPower", "vacuum.cleanSegments", "vacuum.runScene",
    };

    public static string? Build(string capabilityKey, CapabilityValue value)
    {
        if (!Known.Contains(capabilityKey)) return null;
        // The value goes out in its natural JSON form (a number, true, an object of fields, ...).
        return JsonSerializer.Serialize(new { capability = capabilityKey, value });
    }
}
