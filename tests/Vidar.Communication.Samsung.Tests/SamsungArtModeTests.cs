namespace Vidar.Communication.Samsung.Tests;

public class SamsungArtModeTests
{
    // ── Channel URL ─────────────────────────────────────────────────────────

    [Fact]
    public void BuildUrl_targets_the_art_app_channel_with_token()
    {
        var uri = SamsungArtMode.BuildUrl("10.0.0.5", "Vidar", "tok");
        Assert.Equal("wss", uri.Scheme);
        Assert.Equal(8002, uri.Port);
        Assert.Contains("/api/v2/channels/com.samsung.art-app", uri.AbsolutePath);
        Assert.Contains("token=tok", uri.Query);
        // name is base64 of "Vidar", same encoding the remote channel uses
        var b64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Vidar"));
        Assert.Contains($"name={Uri.EscapeDataString(b64)}", uri.Query);
    }

    // ── Status request frame ────────────────────────────────────────────────

    [Fact]
    public void StatusRequest_emits_get_artmode_status_with_nested_json_data()
    {
        var json = SamsungArtMode.StatusRequest("req-1");
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("ms.channel.emit", root.GetProperty("method").GetString());
        var p = root.GetProperty("params");
        Assert.Equal("art_app_request", p.GetProperty("event").GetString());
        Assert.Equal("host", p.GetProperty("to").GetString());

        // data is a JSON *string* containing another JSON document - the protocol's quirk
        var inner = p.GetProperty("data").GetString()!;
        using var innerDoc = System.Text.Json.JsonDocument.Parse(inner);
        Assert.Equal("get_artmode_status", innerDoc.RootElement.GetProperty("request").GetString());
        Assert.Equal("req-1", innerDoc.RootElement.GetProperty("id").GetString());
    }

    // ── Set request frame ───────────────────────────────────────────────────

    [Theory]
    [InlineData(true, "on")]
    [InlineData(false, "off")]
    public void SetRequest_emits_set_artmode_status_with_nested_json_data(bool on, string expected)
    {
        var json = SamsungArtMode.SetRequest("req-7", on);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Same envelope as StatusRequest — only the inner document differs.
        Assert.Equal("ms.channel.emit", root.GetProperty("method").GetString());
        var p = root.GetProperty("params");
        Assert.Equal("art_app_request", p.GetProperty("event").GetString());
        Assert.Equal("host", p.GetProperty("to").GetString());

        var inner = p.GetProperty("data").GetString()!;
        using var innerDoc = System.Text.Json.JsonDocument.Parse(inner);
        Assert.Equal("set_artmode_status", innerDoc.RootElement.GetProperty("request").GetString());
        Assert.Equal(expected, innerDoc.RootElement.GetProperty("value").GetString());
        Assert.Equal("req-7", innerDoc.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public void SetRequest_round_trips_through_ParseArtMode_shape()
    {
        // The TV echoes the same value field back on the status channel, so what we send and what
        // we parse must agree on the vocabulary ("on"/"off", not true/false).
        var sent = SamsungArtMode.SetRequest("req-8", true);
        using var doc = System.Text.Json.JsonDocument.Parse(sent);
        var inner = doc.RootElement.GetProperty("params").GetProperty("data").GetString()!;
        var echoed = System.Text.Json.JsonSerializer.Serialize(new
        {
            @event = "d2d_service_message",
            data = inner,
        });
        Assert.True(SamsungArtMode.ParseArtMode(echoed));
    }

    // ── Parsing replies / events ────────────────────────────────────────────

    [Fact]
    public void ParseArtMode_reads_status_response_value()
    {
        var frame = """{"event":"d2d_service_message","data":"{\"event\":\"art_mode_status\",\"value\":\"on\"}"}""";
        Assert.True(SamsungArtMode.ParseArtMode(frame));
    }

    [Fact]
    public void ParseArtMode_reads_off()
    {
        var frame = """{"event":"d2d_service_message","data":"{\"event\":\"art_mode_status\",\"value\":\"off\"}"}""";
        Assert.False(SamsungArtMode.ParseArtMode(frame));
    }

    [Fact]
    public void ParseArtMode_reads_pushed_change_event_using_status_field()
    {
        // Firmware variance: some models send "status" rather than "value".
        var frame = """{"event":"d2d_service_message","data":"{\"event\":\"art_mode_changed\",\"status\":\"on\"}"}""";
        Assert.True(SamsungArtMode.ParseArtMode(frame));
    }

    [Fact]
    public void ParseArtMode_ignores_unrelated_frames()
    {
        Assert.Null(SamsungArtMode.ParseArtMode("""{"event":"ms.channel.connect","data":{"token":"t"}}"""));
        Assert.Null(SamsungArtMode.ParseArtMode("""{"event":"d2d_service_message","data":"{\"event\":\"go_to_standby\"}"}"""));
        Assert.Null(SamsungArtMode.ParseArtMode("not json"));
        Assert.Null(SamsungArtMode.ParseArtMode("""{"event":"d2d_service_message","data":"not json either"}"""));
    }

    // ── Power resolution ────────────────────────────────────────────────────
    // The whole point: on a Frame, Art Mode keeps PowerState "on", so power must be
    // resolved as "awake AND not showing art".

    [Fact]
    public void ResolvePower_frame_in_art_mode_is_off_even_though_powerstate_is_on()
    {
        Assert.False(SamsungArtMode.ResolvePower(powerState: true, frameTv: true, artModeOn: true));
    }

    [Fact]
    public void ResolvePower_frame_not_in_art_mode_follows_powerstate()
    {
        Assert.True(SamsungArtMode.ResolvePower(powerState: true, frameTv: true, artModeOn: false));
        Assert.False(SamsungArtMode.ResolvePower(powerState: false, frameTv: true, artModeOn: false));
    }

    [Fact]
    public void ResolvePower_frame_with_unknown_art_mode_falls_back_to_powerstate()
    {
        Assert.True(SamsungArtMode.ResolvePower(powerState: true, frameTv: true, artModeOn: null));
    }

    [Fact]
    public void ResolvePower_non_frame_ignores_art_mode_entirely()
    {
        // A non-Frame model must keep the cheap REST-only behaviour.
        Assert.True(SamsungArtMode.ResolvePower(powerState: true, frameTv: false, artModeOn: true));
        Assert.False(SamsungArtMode.ResolvePower(powerState: false, frameTv: false, artModeOn: null));
    }

    [Fact]
    public void ResolvePower_unknown_powerstate_stays_unknown()
    {
        Assert.Null(SamsungArtMode.ResolvePower(powerState: null, frameTv: true, artModeOn: false));
        Assert.Null(SamsungArtMode.ResolvePower(powerState: null, frameTv: false, artModeOn: null));
    }
}
