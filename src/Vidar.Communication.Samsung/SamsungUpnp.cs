using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace Vidar.Communication.Samsung;

/// <summary>
/// The TV's UPnP RenderingControl service (port 9197). The remote-control WebSocket is write-only -
/// it takes key presses and reports nothing - so volume and mute are read here instead. This is
/// also the only way to set an absolute volume; the remote can only step up and down.
///
/// SOAP building and parsing are pure and unit-tested; only the HTTP calls touch the network.
/// </summary>
public static class SamsungUpnp
{
    private const string Service = "urn:schemas-upnp-org:service:RenderingControl:1";

    public static string ControlUrl(string host) =>
        $"http://{host}:9197/upnp/control/RenderingControl1";

    public static string SoapAction(string action) => $"\"{Service}#{action}\"";

    public static string GetVolumeBody() => Envelope("GetVolume", "");

    public static string GetMuteBody() => Envelope("GetMute", "");

    public static string SetVolumeBody(int volume) =>
        Envelope("SetVolume", $"<DesiredVolume>{Math.Clamp(volume, 0, 100)}</DesiredVolume>");

    public static string SetMuteBody(bool mute) =>
        Envelope("SetMute", $"<DesiredMute>{(mute ? 1 : 0)}</DesiredMute>");

    public static int? ParseVolume(string xml) =>
        Element(xml, "CurrentVolume") is { } s
        && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? v
            : null;

    public static bool? ParseMute(string xml) => Element(xml, "CurrentMute") switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        _ => null,
    };

    // ── Network ─────────────────────────────────────────────────────────────

    public static async Task<int?> GetVolumeAsync(string host, HttpClient http, CancellationToken ct = default) =>
        await PostAsync(host, "GetVolume", GetVolumeBody(), http, ct) is { } xml ? ParseVolume(xml) : null;

    public static async Task<bool?> GetMuteAsync(string host, HttpClient http, CancellationToken ct = default) =>
        await PostAsync(host, "GetMute", GetMuteBody(), http, ct) is { } xml ? ParseMute(xml) : null;

    public static async Task<bool> SetVolumeAsync(string host, int volume, HttpClient http, CancellationToken ct = default) =>
        await PostAsync(host, "SetVolume", SetVolumeBody(volume), http, ct) is not null;

    public static async Task<bool> SetMuteAsync(string host, bool mute, HttpClient http, CancellationToken ct = default) =>
        await PostAsync(host, "SetMute", SetMuteBody(mute), http, ct) is not null;

    private static async Task<string?> PostAsync(string host, string action, string body,
        HttpClient http, CancellationToken ct)
    {
        try
        {
            using var content = new StringContent(body, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };

            using var request = new HttpRequestMessage(HttpMethod.Post, ControlUrl(host)) { Content = content };
            request.Headers.TryAddWithoutValidation("SOAPACTION", SoapAction(action));

            using var response = await http.SendAsync(request, ct);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(ct) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static string Envelope(string action, string arguments) =>
        $"""
         <?xml version="1.0" encoding="utf-8"?>
         <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">
           <s:Body>
             <u:{action} xmlns:u="{Service}">
               <InstanceID>0</InstanceID><Channel>Master</Channel>{arguments}
             </u:{action}>
           </s:Body>
         </s:Envelope>
         """;

    /// <summary>First element with this local name, ignoring namespaces (the TV's responses put the
    /// arguments in no namespace, but that isn't worth relying on).</summary>
    private static string? Element(string xml, string localName)
    {
        try
        {
            return XDocument.Parse(xml)
                .Descendants()
                .FirstOrDefault(e => e.Name.LocalName == localName)?.Value.Trim();
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }
}
