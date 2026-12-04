using System.Net;
using System.Text;

namespace Vidar.Communication.Loxone.Tests;

// The sidecar's HTTP contract is unchanged by the move from the host into this worker.
public class LoxoneSidecarTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public List<(string Path, string Body)> Requests { get; } = new();
        private readonly (HttpStatusCode Code, string Body) _response;
        public StubHandler(HttpStatusCode code, string body) => _response = (code, body);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.RequestUri!.AbsolutePath, body));
            return new HttpResponseMessage(_response.Code)
            {
                Content = new StringContent(_response.Body, Encoding.UTF8, "application/json")
            };
        }
    }

    [Fact]
    public async Task ProbeAsync_PostsToAuthLogin_AndMapsTheResponse()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "{\"serial\":\"504F94A0\",\"controlCount\":12,\"roomCount\":3}");
        var sidecar = new LoxoneSidecar(new HttpClient(handler) { BaseAddress = new Uri("http://loxone2mqtt:8897") });

        var result = await sidecar.ProbeAsync("10.0.0.5", "admin", "secret", default);

        Assert.Equal(new LoxoneProbeResult("504F94A0", 12, 3), result);
        var (path, body) = Assert.Single(handler.Requests);
        Assert.Equal("/auth/login", path);
        Assert.Equal("{\"host\":\"10.0.0.5\",\"user\":\"admin\",\"password\":\"secret\"}", body);
    }

    [Fact]
    public async Task ProbeAsync_Rejected_SurfacesAsHttpRequestExceptionWithThatStatus()
    {
        var handler = new StubHandler(HttpStatusCode.Unauthorized, "{}");
        var sidecar = new LoxoneSidecar(new HttpClient(handler) { BaseAddress = new Uri("http://loxone2mqtt:8897") });

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => sidecar.ProbeAsync("10.0.0.5", "admin", "wrong", default));

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }
}
