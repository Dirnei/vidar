using System.Text;
using Vidar.Communication.Samsung;

namespace Vidar.Communication.Samsung.Tests;

public class SamsungRemoteClientTests
{
    [Fact]
    public void BuildUrl_uses_wss_8002_b64_name_and_token()
    {
        var uri = SamsungRemoteClient.BuildUrl("192.168.1.50", "Vidar", "tok123");
        Assert.Equal("wss", uri.Scheme);
        Assert.Equal(8002, uri.Port);
        Assert.Equal("/api/v2/channels/samsung.remote.control", uri.AbsolutePath);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("Vidar"));
        Assert.Contains($"name={Uri.EscapeDataString(b64)}", uri.Query);
        Assert.Contains("token=tok123", uri.Query);
    }

    [Fact]
    public void BuildUrl_without_token_omits_token_param() =>
        Assert.DoesNotContain("token=", SamsungRemoteClient.BuildUrl("h", "Vidar", null).Query);

    [Fact]
    public void ExtractToken_reads_channel_connect_token()
    {
        var json = """{"event":"ms.channel.connect","data":{"token":"88888888"}}""";
        Assert.Equal("88888888", SamsungRemoteClient.ExtractToken(json));
    }

    [Fact]
    public void ExtractToken_other_event_returns_null() =>
        Assert.Null(SamsungRemoteClient.ExtractToken("""{"event":"ms.channel.unauthorized"}"""));

    [Fact]
    public void ExtractToken_garbage_returns_null() =>
        Assert.Null(SamsungRemoteClient.ExtractToken("not json"));
}
