using System.Net;
using Vidar.Communication.Samsung;

namespace Vidar.Communication.Samsung.Tests;

// A TV is asked which of the known apps it has; only those are offered, each under the id that
// TV answers to (older models carry Netflix and Prime Video under another id).
public class SamsungAppProbeTests
{
    private sealed class FakeTv(Func<string, HttpStatusCode?> answer) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string AppId)> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var appId = request.RequestUri!.Segments[^1];
            Requests.Add((request.Method, appId));
            return answer(appId) is { } status
                ? Task.FromResult(new HttpResponseMessage(status))
                : throw new HttpRequestException("unreachable");
        }
    }

    [Fact]
    public async Task Probe_returns_installed_apps_with_the_id_the_tv_answers_to()
    {
        var installed = new HashSet<string> { "11101200001", "111299001912" }; // old Netflix id, YouTube
        var tv = new FakeTv(id => installed.Contains(id) ? HttpStatusCode.OK : HttpStatusCode.NotFound);

        var apps = await SamsungRestClient.ProbeAppsAsync("tv", SamsungAppCatalog.Known, new HttpClient(tv));

        Assert.NotNull(apps);
        Assert.Equal(new[] { "Netflix", "YouTube" }, apps!.Select(a => a.Name));
        Assert.Equal("11101200001", apps.Single(a => a.Name == "Netflix").AppId);
        Assert.Equal(0, apps.Single(a => a.Name == "Netflix").Index);
        Assert.Equal(1, apps.Single(a => a.Name == "YouTube").Index);
    }

    [Fact]
    public async Task Probe_only_reads_and_never_launches()
    {
        var tv = new FakeTv(_ => HttpStatusCode.OK);

        await SamsungRestClient.ProbeAppsAsync("tv", SamsungAppCatalog.Known, new HttpClient(tv));

        Assert.All(tv.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task Probe_of_an_unreachable_tv_is_unknown_not_empty()
    {
        var tv = new FakeTv(_ => null);

        Assert.Null(await SamsungRestClient.ProbeAppsAsync("tv", SamsungAppCatalog.Known, new HttpClient(tv)));
    }

    [Fact]
    public async Task Probe_of_a_tv_without_any_known_app_is_empty()
    {
        var tv = new FakeTv(_ => HttpStatusCode.NotFound);

        var apps = await SamsungRestClient.ProbeAppsAsync("tv", SamsungAppCatalog.Known, new HttpClient(tv));

        Assert.NotNull(apps);
        Assert.Empty(apps!);
    }

    [Fact]
    public void Known_apps_keep_the_default_positions_as_option_values()
    {
        for (var i = 0; i < SamsungAppCatalog.Default.Count; i++)
        {
            Assert.Equal(i, SamsungAppCatalog.Known[i].Index);
            Assert.Equal(SamsungAppCatalog.Default[i].Name, SamsungAppCatalog.Known[i].Name);
            Assert.Equal(SamsungAppCatalog.Default[i].AppId, SamsungAppCatalog.Known[i].Ids[0]);
        }
    }

    [Fact]
    public void Extra_apps_parse_from_name_id_pairs_and_skip_broken_entries()
    {
        var extra = SamsungAppCatalog.ParseExtra("Joyn = 123, broken, =5, ARD Mediathek=456;\nZDF=789");

        Assert.Equal(new[] { "Joyn", "ARD Mediathek", "ZDF" }, extra.Select(a => a.Name));
        Assert.Equal(new[] { "123", "456", "789" }, extra.Select(a => a.Ids[0]));
        Assert.Equal(SamsungAppCatalog.ExtraBase, extra[0].Index);
        Assert.Equal(SamsungAppCatalog.ExtraBase + 2, extra[2].Index);
        Assert.Empty(SamsungAppCatalog.ParseExtra(null));
    }

    [Fact]
    public void Capabilities_offer_exactly_the_given_apps_under_their_option_values()
    {
        var apps = new List<(int Index, string Name)> { (1, "YouTube"), (1000, "Joyn") };

        var launch = SamsungCapabilities.Build(apps, frameTv: false).Single(c => c.Key == "app_launch");

        Assert.Equal(new[] { 1.0, 1000.0 }, launch.Options!.Select(o => (double)o.Value));
        Assert.Equal(new[] { "YouTube", "Joyn" }, launch.Options!.Select(o => o.Label));
    }

    [Fact]
    public void A_tv_with_no_known_app_gets_no_launch_control()
    {
        var caps = SamsungCapabilities.Build(new List<(int Index, string Name)>(), frameTv: false);

        Assert.DoesNotContain(caps, c => c.Key == "app_launch");
    }
}
