using System.Net;
using System.Net.Http.Headers;

namespace Vidar.Communication.CalDav.Tests;

public class DigestAuthTests
{
    private static DigestChallenge? Challenge(string parameter) =>
        DigestChallenge.From([new AuthenticationHeaderValue("Digest", parameter)]);

    [Fact]
    public void Answer_MatchesTheRfc2617Example()
    {
        var challenge = Challenge(
            "realm=\"testrealm@host.com\", qop=\"auth,auth-int\", nonce=\"dcd98b7102dd2f0e8b11d0f600bfb0c093\", opaque=\"5ccc069c403ebaf9f0171e9517f40e41\"")!;

        var header = challenge.Answer("GET", "/dir/index.html", "Mufasa", "Circle Of Life", 1, "0a4f113b");

        Assert.Contains("response=\"6629fae49393a05397450978507c4ef1\"", header);
        Assert.Contains("username=\"Mufasa\"", header);
        Assert.Contains("uri=\"/dir/index.html\"", header);
        Assert.Contains("nc=00000001", header);
        Assert.Contains("cnonce=\"0a4f113b\"", header);
        Assert.Contains("opaque=\"5ccc069c403ebaf9f0171e9517f40e41\"", header);
    }

    [Fact]
    public void Answer_WithoutQop_UsesTheOlderForm()
    {
        var challenge = Challenge("realm=\"r\", nonce=\"n\"")!;

        var header = challenge.Answer("PROPFIND", "/calendars/", "anna", "secret", 1, "ignored");

        // MD5(MD5(anna:r:secret):n:MD5(PROPFIND:/calendars/))
        Assert.Contains("response=\"022ca4b90b054c973ccd3b0b8c1759b4\"", header);
        Assert.DoesNotContain("qop=", header);
        Assert.DoesNotContain("cnonce=", header);
    }

    [Fact]
    public void From_ReadsQuotedValuesWithCommas()
    {
        var challenge = Challenge("realm=\"NMMDav\",qop=\"auth\",nonce=\"6b20837d7b5d1\",opaque=\"67ae\"")!;

        Assert.Equal("NMMDav", challenge.Realm);
        Assert.Equal("6b20837d7b5d1", challenge.Nonce);
        Assert.Equal("67ae", challenge.Opaque);
        Assert.True(challenge.Qop);
        Assert.Equal("MD5", challenge.Algorithm);
    }

    [Fact]
    public void From_IgnoresSchemesAndAlgorithmsItCannotAnswer()
    {
        Assert.Null(DigestChallenge.From([new AuthenticationHeaderValue("Basic", "realm=\"r\"")]));
        Assert.Null(Challenge("realm=\"r\", nonce=\"n\", algorithm=SHA-512-256"));
        Assert.Null(Challenge("realm=\"r\", nonce=\"n\", qop=\"auth-int\""));
    }
}

// A server that only accepts Digest, as all-inkl's CalDAV does: Basic gets the challenge.
public class CalDavClientDigestTests
{
    private const string ChallengeText = "realm=\"NMMDav\",qop=\"auth\",nonce=\"abc123\",opaque=\"op\"";

    private sealed class DigestServer(string nonce = "abc123") : HttpMessageHandler
    {
        public string Nonce { get; set; } = nonce;
        public List<string?> Authorizations { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var authorization = request.Headers.Authorization;
            Authorizations.Add(authorization?.ToString());
            var path = request.RequestUri!.PathAndQuery;
            if (authorization?.Scheme == "Digest" && authorization.Parameter is { } p
                && p.Contains($"nonce=\"{Nonce}\"") && p.Contains($"uri=\"{path}\"") && p.Contains("username=\"anna\""))
            {
                var body = path switch
                {
                    "/.well-known/caldav" => Fixture.Read("nextcloud/principal.xml"),
                    "/remote.php/dav/principals/users/anna/" => Fixture.Read("nextcloud/home-set.xml"),
                    "/remote.php/dav/calendars/anna/" => Fixture.Read("nextcloud/calendars.xml"),
                    _ => null,
                };
                return Task.FromResult(body is null
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : new HttpResponseMessage((HttpStatusCode)207) { Content = new StringContent(body) });
            }
            var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            challenge.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Digest", ChallengeText.Replace("abc123", Nonce)));
            return Task.FromResult(challenge);
        }
    }

    private static readonly CalDavAccount Account = new(new Uri("https://dav.example.com"), "anna", "app-password");

    [Fact]
    public async Task Discover_AnswersADigestChallenge()
    {
        var server = new DigestServer();
        var client = new CalDavClient(new HttpClient(server));

        var calendars = await client.DiscoverAsync(Account);

        Assert.NotEmpty(calendars);
        // Basic once, then Digest; after that the known challenge is answered up front.
        Assert.StartsWith("Basic ", server.Authorizations[0]);
        Assert.All(server.Authorizations.Skip(1), a => Assert.StartsWith("Digest ", a));
        Assert.Equal(4, server.Authorizations.Count);
        Assert.Contains("nc=00000003", server.Authorizations[3]);
    }

    [Fact]
    public async Task Discover_TakesANewNonceWhenTheServerRetiresTheOldOne()
    {
        var server = new DigestServer();
        var client = new CalDavClient(new HttpClient(server));
        await client.DiscoverAsync(Account);
        server.Nonce = "fresh456";
        server.Authorizations.Clear();

        var calendars = await client.DiscoverAsync(Account);

        Assert.NotEmpty(calendars);
        Assert.Contains("nonce=\"abc123\"", server.Authorizations[0]);
        Assert.Contains("nonce=\"fresh456\"", server.Authorizations[1]);
        Assert.Contains("nc=00000001", server.Authorizations[1]);
    }

    [Fact]
    public async Task Discover_WrongPassword_IsRejectedAfterOneDigestAttempt()
    {
        var server = new DigestServer();
        var client = new CalDavClient(new HttpClient(server));
        var wrong = Account with { User = "someone-else" };

        var ex = await Assert.ThrowsAsync<CalDavException>(() => client.DiscoverAsync(wrong));

        Assert.Equal(CalDavError.Rejected, ex.Error);
        Assert.Equal(2, server.Authorizations.Count);
    }
}
