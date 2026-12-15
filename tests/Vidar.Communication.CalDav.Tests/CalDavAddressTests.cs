namespace Vidar.Communication.CalDav.Tests;

public class CalDavAddressTests
{
    [Theory]
    [InlineData("cloud.example.com", "https://cloud.example.com/")]
    [InlineData(" https://cloud.example.com/remote.php/dav ", "https://cloud.example.com/remote.php/dav")]
    [InlineData("https://caldav.icloud.com", "https://caldav.icloud.com/")]
    [InlineData("http://192.168.1.20:5232", "http://192.168.1.20:5232/")]
    [InlineData("http://radicale.local:5232/anna/", "http://radicale.local:5232/anna/")]
    [InlineData("http://nas:5000", "http://nas:5000/")]
    public void An_address_is_accepted(string input, string expected)
    {
        Assert.True(CalDavAddress.TryParse(input, out var server, out _));
        Assert.Equal(expected, server.AbsoluteUri);
    }

    [Theory]
    [InlineData("http://cloud.example.com", "https")]
    [InlineData("http://8.8.8.8/dav", "https")]
    [InlineData("", "required")]
    [InlineData(null, "required")]
    [InlineData("ftp://cloud.example.com", "web address")]
    [InlineData("https://", "web address")]
    public void An_address_is_refused(string? input, string because)
    {
        Assert.False(CalDavAddress.TryParse(input, out _, out var error));
        Assert.Contains(because, error);
    }

    [Theory]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.16.4.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.178.2", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("[fd12:3456::1]", true)]
    [InlineData("synology.home.arpa", true)]
    [InlineData("example.com", false)]
    [InlineData("93.184.216.34", false)]
    public void Private_hosts_are_told_from_public_ones(string host, bool isPrivate) =>
        Assert.Equal(isPrivate, CalDavAddress.IsPrivateHost(host));
}
