namespace Vidar.Core.Wire;

public static class WireProtocol
{
    /// <summary>
    /// The version of the contract between plugins and the platform. A plugin states it when it
    /// registers; the platform only accepts its own. Raise it together with any new manifest
    /// version (docs/plugin-wire-contract.md).
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// TEST ONLY. When set to an integer, a plugin announces that protocol version instead of
    /// <see cref="Version"/>, to see the platform refuse it. Never set it in a real deployment.
    /// </summary>
    public const string TestVersionEnvironmentVariable = "VIDAR_TEST_PROTOCOL_VERSION";

    /// <summary>The version a plugin announces: <see cref="Version"/> unless the test switch overrides it.</summary>
    public static int AnnouncedVersion(Func<string, string?>? environment = null)
    {
        var raw = (environment ?? Environment.GetEnvironmentVariable)(TestVersionEnvironmentVariable);
        return int.TryParse(raw, out var overridden) ? overridden : Version;
    }
}
