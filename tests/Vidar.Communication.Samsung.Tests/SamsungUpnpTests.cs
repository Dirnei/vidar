namespace Vidar.Communication.Samsung.Tests;

public class SamsungUpnpTests
{
    private const string VolumeResponse = """
        <?xml version="1.0"?>
        <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
          <s:Body>
            <u:GetVolumeResponse xmlns:u="urn:schemas-upnp-org:service:RenderingControl:1">
              <CurrentVolume>20</CurrentVolume>
            </u:GetVolumeResponse>
          </s:Body>
        </s:Envelope>
        """;

    private const string MuteResponse = """
        <?xml version="1.0"?>
        <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
          <s:Body>
            <u:GetMuteResponse xmlns:u="urn:schemas-upnp-org:service:RenderingControl:1">
              <CurrentMute>1</CurrentMute>
            </u:GetMuteResponse>
          </s:Body>
        </s:Envelope>
        """;

    // ── Endpoint ────────────────────────────────────────────────────────────

    [Fact]
    public void ControlUrl_targets_rendering_control_on_9197() =>
        Assert.Equal("http://10.1.31.153:9197/upnp/control/RenderingControl1",
            SamsungUpnp.ControlUrl("10.1.31.153"));

    [Fact]
    public void SoapAction_is_the_quoted_service_qualified_action() =>
        Assert.Equal("\"urn:schemas-upnp-org:service:RenderingControl:1#GetVolume\"",
            SamsungUpnp.SoapAction("GetVolume"));

    // ── Parsing ─────────────────────────────────────────────────────────────

    [Fact]
    public void ParseVolume_reads_current_volume() =>
        Assert.Equal(20, SamsungUpnp.ParseVolume(VolumeResponse));

    [Fact]
    public void ParseMute_reads_current_mute()
    {
        Assert.True(SamsungUpnp.ParseMute(MuteResponse));
        Assert.False(SamsungUpnp.ParseMute(MuteResponse.Replace(
            "<CurrentMute>1</CurrentMute>", "<CurrentMute>0</CurrentMute>")));
    }

    [Fact]
    public void Parsers_return_null_on_junk_or_missing_fields()
    {
        Assert.Null(SamsungUpnp.ParseVolume("not xml"));
        Assert.Null(SamsungUpnp.ParseMute("not xml"));
        Assert.Null(SamsungUpnp.ParseVolume(MuteResponse));  // no CurrentVolume element
        Assert.Null(SamsungUpnp.ParseMute(VolumeResponse));  // no CurrentMute element
    }

    // ── Request bodies ──────────────────────────────────────────────────────

    [Fact]
    public void GetVolumeBody_names_the_action_instance_and_channel()
    {
        var body = SamsungUpnp.GetVolumeBody();
        Assert.Contains("u:GetVolume", body);
        Assert.Contains("<InstanceID>0</InstanceID>", body);
        Assert.Contains("<Channel>Master</Channel>", body);
    }

    [Fact]
    public void SetVolumeBody_carries_the_desired_volume()
    {
        Assert.Contains("<DesiredVolume>35</DesiredVolume>", SamsungUpnp.SetVolumeBody(35));
        Assert.Contains("u:SetVolume", SamsungUpnp.SetVolumeBody(35));
    }

    [Fact]
    public void SetVolumeBody_clamps_out_of_range_values()
    {
        Assert.Contains("<DesiredVolume>0</DesiredVolume>", SamsungUpnp.SetVolumeBody(-5));
        Assert.Contains("<DesiredVolume>100</DesiredVolume>", SamsungUpnp.SetVolumeBody(150));
    }

    [Fact]
    public void SetMuteBody_uses_1_and_0()
    {
        Assert.Contains("<DesiredMute>1</DesiredMute>", SamsungUpnp.SetMuteBody(true));
        Assert.Contains("<DesiredMute>0</DesiredMute>", SamsungUpnp.SetMuteBody(false));
    }
}
