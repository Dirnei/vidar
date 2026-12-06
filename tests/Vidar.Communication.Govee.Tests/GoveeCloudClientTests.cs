using System.Net;
using System.Text.Json;

namespace Vidar.Communication.Govee.Tests;

// The answers are recorded ones (Fixtures/), except scenes.json: no scene list was recorded, so it
// follows the documented shape with the value design.md records for "Forest".
public class GoveeCloudClientTests
{
    private const string Key = "test-key";
    private const string Lamp = "15:9F:CA:54:01:C6:5A:7E";

    private sealed class FakeHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? RequestBody { get; private set; }
        public Exception? Throw { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Throw is not null) throw Throw;
            Request = request;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static (GoveeCloudClient Client, FakeHandler Handler) Client(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new FakeHandler(status, body);
        return (new GoveeCloudClient(new HttpClient(handler)), handler);
    }

    private static string Fixture(string name) => File.ReadAllText($"Fixtures/{name}");

    [Fact]
    public async Task Devices_are_read_with_the_key_in_the_header()
    {
        var (client, handler) = Client(Fixture("devices.json"));

        var devices = await client.GetDevicesAsync(Key);

        Assert.Equal(HttpMethod.Get, handler.Request!.Method);
        Assert.Equal("https://openapi.api.govee.com/router/api/v1/user/devices", handler.Request.RequestUri!.ToString());
        Assert.Equal(Key, Assert.Single(handler.Request.Headers.GetValues("Govee-API-Key")));
        Assert.Equal(new[] { "H6199", "H60B0", "H6076" }, devices.Select(d => d.Sku));
        Assert.All(devices, d => Assert.True(d.IsLight));

        var lamp = devices[1];
        Assert.Equal(Lamp, lamp.Device);
        Assert.Equal("Uplighter Floor Lamp", lamp.Name);
        var temperature = lamp.Find("colorTemperatureK")!;
        Assert.Equal(2700, temperature.Min);
        Assert.Equal(6500, temperature.Max);
        Assert.Equal("devices.capabilities.toggle", lamp.Find("rippleLightToggle")!.Type);
        Assert.Empty(lamp.Find("snapshot")!.Options!);
    }

    [Fact]
    public void A_device_that_is_no_light_is_recognised()
    {
        var devices = GoveeCloudClient.ParseDevices(
            """{"code":200,"data":[{"sku":"H5179","device":"AA:BB","deviceName":"Thermometer","type":"devices.types.thermometer","capabilities":[]}]}""");

        Assert.False(Assert.Single(devices).IsLight);
    }

    [Fact]
    public async Task State_is_asked_for_one_device_and_read()
    {
        var (client, handler) = Client(Fixture("state.json"));

        var state = await client.GetStateAsync(Key, "H60B0", Lamp);

        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.EndsWith("/device/state", handler.Request.RequestUri!.ToString());
        using var body = JsonDocument.Parse(handler.RequestBody!);
        Assert.False(string.IsNullOrEmpty(body.RootElement.GetProperty("requestId").GetString()));
        Assert.Equal("H60B0", body.RootElement.GetProperty("payload").GetProperty("sku").GetString());
        Assert.Equal(Lamp, body.RootElement.GetProperty("payload").GetProperty("device").GetString());

        Assert.True(state.Online);
        Assert.True(state.On);
        Assert.Equal(21, state.Brightness);
        Assert.Equal(16757302, state.ColorRgb);
        Assert.Equal(0, state.Kelvin);
        // dreamViewToggle carries an empty string: no value, so it is not among the toggles.
        Assert.Equal(new Dictionary<string, bool>
        {
            ["rippleLightToggle"] = true, ["sideLightToggle"] = true, ["bottomLightToggle"] = false,
        }, state.Toggles);
    }

    [Fact]
    public async Task Scenes_are_read_with_the_value_that_activates_them()
    {
        var (client, handler) = Client(Fixture("scenes.json"));

        var scenes = await client.GetScenesAsync(Key, "H60B0", Lamp);

        Assert.EndsWith("/device/scenes", handler.Request!.RequestUri!.ToString());
        Assert.Equal(new[] { "Forest", "Sunrise" }, scenes.Select(s => s.Name));
        using var value = JsonDocument.Parse(scenes[0].ValueJson);
        Assert.Equal(27868, value.RootElement.GetProperty("paramId").GetInt32());
        Assert.Equal(17706, value.RootElement.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task A_scene_is_activated_with_its_value_object()
    {
        var (client, handler) = Client("""{"requestId":"r","msg":"success","code":200,"capability":{"type":"devices.capabilities.dynamic_scene","instance":"lightScene","state":{"status":"success"},"value":{"paramId":27868,"id":17706}}}""");

        await client.ControlAsync(Key, "H60B0", Lamp, GoveeCloudCommand.Scene("""{"paramId":27868,"id":17706}"""));

        Assert.EndsWith("/device/control", handler.Request!.RequestUri!.ToString());
        using var body = JsonDocument.Parse(handler.RequestBody!);
        var capability = body.RootElement.GetProperty("payload").GetProperty("capability");
        Assert.Equal("devices.capabilities.dynamic_scene", capability.GetProperty("type").GetString());
        Assert.Equal("lightScene", capability.GetProperty("instance").GetString());
        Assert.Equal(27868, capability.GetProperty("value").GetProperty("paramId").GetInt32());
        Assert.Equal(17706, capability.GetProperty("value").GetProperty("id").GetInt32());
    }

    [Fact]
    public void Commands_have_the_types_and_values_the_account_expects()
    {
        Assert.Equal(new GoveeCloudCommand("devices.capabilities.on_off", "powerSwitch", "1"), GoveeCloudCommand.Power(true));
        Assert.Equal(new GoveeCloudCommand("devices.capabilities.range", "brightness", "40"), GoveeCloudCommand.Brightness(40));
        Assert.Equal(new GoveeCloudCommand("devices.capabilities.color_setting", "colorRgb", "16757302"), GoveeCloudCommand.Color(255, 178, 54));
        Assert.Equal(new GoveeCloudCommand("devices.capabilities.color_setting", "colorTemperatureK", "4000"), GoveeCloudCommand.ColorTemperature(4000));
        Assert.Equal(new GoveeCloudCommand("devices.capabilities.toggle", "bottomLightToggle", "0"), GoveeCloudCommand.Toggle("bottomLightToggle", false));
        Assert.Equal(new GoveeCloudCommand("devices.capabilities.dynamic_scene", "snapshot", "3781"), GoveeCloudCommand.Snapshot("3781"));
    }

    [Fact]
    public async Task A_number_value_is_sent_as_a_number()
    {
        var (client, handler) = Client("""{"code":200,"msg":"success"}""");

        await client.ControlAsync(Key, "H60B0", Lamp, GoveeCloudCommand.Toggle("bottomLightToggle", true));

        using var body = JsonDocument.Parse(handler.RequestBody!);
        var value = body.RootElement.GetProperty("payload").GetProperty("capability").GetProperty("value");
        Assert.Equal(JsonValueKind.Number, value.ValueKind);
        Assert.Equal(1, value.GetInt32());
    }

    [Fact]
    public async Task Http_401_means_the_key_was_rejected()
    {
        var (client, _) = Client("""{"message":"Unauthorized"}""", HttpStatusCode.Unauthorized);

        var ex = await Assert.ThrowsAsync<GoveeCloudException>(() => client.GetDevicesAsync(Key));

        Assert.Equal(GoveeCloudError.KeyRejected, ex.Error);
        Assert.DoesNotContain(Key, ex.Message);
    }

    [Fact]
    public async Task Http_429_means_the_limit_is_reached()
    {
        var (client, _) = Client("too many", HttpStatusCode.TooManyRequests);

        var ex = await Assert.ThrowsAsync<GoveeCloudException>(() => client.GetStateAsync(Key, "H60B0", Lamp));

        Assert.Equal(GoveeCloudError.LimitReached, ex.Error);
    }

    [Fact]
    public async Task Another_status_is_a_failure()
    {
        var (client, _) = Client("oops", HttpStatusCode.InternalServerError);

        var ex = await Assert.ThrowsAsync<GoveeCloudException>(() => client.GetDevicesAsync(Key));

        Assert.Equal(GoveeCloudError.Failed, ex.Error);
        Assert.Contains("500", ex.Message);
    }

    [Fact]
    public async Task No_connection_is_a_failure()
    {
        var client = new GoveeCloudClient(new HttpClient(
            new FakeHandler(HttpStatusCode.OK, "") { Throw = new HttpRequestException("no route to host") }));

        var ex = await Assert.ThrowsAsync<GoveeCloudException>(() => client.GetDevicesAsync(Key));

        Assert.Equal(GoveeCloudError.Failed, ex.Error);
    }

    [Fact]
    public async Task A_refused_command_is_a_failure()
    {
        var (client, _) = Client("""{"code":400,"msg":"Parameter value out of range"}""");

        var ex = await Assert.ThrowsAsync<GoveeCloudException>(
            () => client.ControlAsync(Key, "H60B0", Lamp, GoveeCloudCommand.Brightness(50)));

        Assert.Equal(GoveeCloudError.Failed, ex.Error);
        Assert.Contains("out of range", ex.Message);
    }

    [Fact]
    public async Task An_answer_that_is_not_json_is_a_failure()
    {
        var (client, _) = Client("<html>gateway</html>");

        var ex = await Assert.ThrowsAsync<GoveeCloudException>(() => client.GetDevicesAsync(Key));

        Assert.Equal(GoveeCloudError.Failed, ex.Error);
    }
}
