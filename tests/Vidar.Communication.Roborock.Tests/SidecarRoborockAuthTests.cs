using System.Net;
using System.Text;

namespace Vidar.Communication.Roborock.Tests;

// The sidecar's HTTP contract is unchanged by the move from the host into this worker: same
// paths, same request and response bodies.
public class SidecarRoborockAuthTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public List<(string Path, string Body)> Requests { get; } = new();
        private readonly Func<HttpRequestMessage, (HttpStatusCode, string)> _responder;
        public StubHandler(Func<HttpRequestMessage, (HttpStatusCode, string)> r) => _responder = r;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.RequestUri!.AbsolutePath, body));
            var (code, response) = _responder(request);
            return new HttpResponseMessage(code)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }

    private const string AuthResponse =
        "{\"userDataJson\":\"ud\",\"devices\":[{\"duid\":\"d1\",\"name\":\"Downstairs\",\"model\":\"roborock.vacuum.a187\",\"localKey\":\"K\",\"ip\":\"192.168.1.50\"}]}";

    private static (SidecarRoborockAuth Auth, StubHandler Handler) Create(HttpStatusCode code, string body)
    {
        var handler = new StubHandler(_ => (code, body));
        return (new SidecarRoborockAuth(new HttpClient(handler) { BaseAddress = new Uri("http://roborock2mqtt:8895") }), handler);
    }

    [Fact]
    public async Task PasswordLoginAsync_PostsToAuthLogin_AndMapsTheResponse()
    {
        var (auth, handler) = Create(HttpStatusCode.OK, AuthResponse);

        var result = await auth.PasswordLoginAsync("me@example.com", "pw", default);

        Assert.Equal("ud", result.UserDataJson);
        Assert.Equal(new RoborockManifestEntry("d1", "Downstairs", "roborock.vacuum.a187", "K", "192.168.1.50"),
            Assert.Single(result.Devices));
        var (path, body) = Assert.Single(handler.Requests);
        Assert.Equal("/auth/login", path);
        Assert.Equal("{\"email\":\"me@example.com\",\"password\":\"pw\"}", body);
    }

    [Fact]
    public async Task RequestCodeAsync_PostsToAuthRequestCode()
    {
        var (auth, handler) = Create(HttpStatusCode.OK, "{}");

        await auth.RequestCodeAsync("me@example.com", default);

        var (path, body) = Assert.Single(handler.Requests);
        Assert.Equal("/auth/request-code", path);
        Assert.Equal("{\"email\":\"me@example.com\"}", body);
    }

    [Fact]
    public async Task CodeLoginAsync_PostsToAuthCodeLogin_AndMapsTheResponse()
    {
        var (auth, handler) = Create(HttpStatusCode.OK, AuthResponse);

        var result = await auth.CodeLoginAsync("me@example.com", "123456", default);

        Assert.Equal("ud", result.UserDataJson);
        Assert.Single(result.Devices);
        var (path, body) = Assert.Single(handler.Requests);
        Assert.Equal("/auth/code-login", path);
        Assert.Equal("{\"email\":\"me@example.com\",\"code\":\"123456\"}", body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task UpstreamStatus_SurfacesAsHttpRequestExceptionWithThatStatus(HttpStatusCode status)
    {
        var (auth, _) = Create(status, "{}");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => auth.PasswordLoginAsync("me@example.com", "pw", default));

        Assert.Equal(status, ex.StatusCode);
    }
}
