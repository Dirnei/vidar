namespace Vidar.Communication.Govee.Tests;

public class GoveeScanRangesTests
{
    [Fact]
    public void A_slash_24_has_254_hosts_without_network_and_broadcast()
    {
        Assert.True(GoveeScanRanges.TryParseRange("192.168.1.0/24", out var hosts, out _));

        Assert.Equal(254, hosts.Count);
        Assert.Equal("192.168.1.1", hosts[0].ToString());
        Assert.Equal("192.168.1.254", hosts[^1].ToString());
    }

    [Fact]
    public void The_range_is_taken_from_any_address_inside_it()
    {
        Assert.True(GoveeScanRanges.TryParseRange("192.168.1.77/30", out var hosts, out _));

        Assert.Equal(new[] { "192.168.1.77", "192.168.1.78" }, hosts.Select(h => h.ToString()));
    }

    [Fact]
    public void A_slash_22_is_the_largest_range()
    {
        Assert.True(GoveeScanRanges.TryParseRange("10.0.4.0/22", out var hosts, out _));

        Assert.Equal(1022, hosts.Count);
        Assert.Equal("10.0.4.1", hosts[0].ToString());
        Assert.Equal("10.0.7.254", hosts[^1].ToString());
    }

    [Theory]
    [InlineData("10.0.0.0/21")]
    [InlineData("10.0.0.0/8")]
    [InlineData("0.0.0.0/0")]
    public void A_larger_range_is_refused(string range)
    {
        Assert.False(GoveeScanRanges.TryParseRange(range, out var hosts, out var error));

        Assert.Empty(hosts);
        Assert.Contains("too large", error);
        Assert.Contains("/22", error);
    }

    [Theory]
    [InlineData("192.168.1.70", "192.168.1.70")]
    [InlineData("192.168.1.70/32", "192.168.1.70")]
    public void A_single_address_is_a_range_of_one(string range, string expected)
    {
        Assert.True(GoveeScanRanges.TryParseRange(range, out var hosts, out _));

        Assert.Equal(expected, Assert.Single(hosts).ToString());
    }

    [Fact]
    public void A_slash_31_has_both_addresses()
    {
        Assert.True(GoveeScanRanges.TryParseRange("192.168.1.10/31", out var hosts, out _));

        Assert.Equal(new[] { "192.168.1.10", "192.168.1.11" }, hosts.Select(h => h.ToString()));
    }

    [Theory]
    [InlineData("lamp.local/24")]
    [InlineData("192.168.1/24")]
    [InlineData("192.168.1.0/abc")]
    [InlineData("192.168.1.0/33")]
    [InlineData("192.168.1.0/-1")]
    [InlineData("192.168.1.300/24")]
    [InlineData("fe80::1/64")]
    public void What_is_not_an_ipv4_range_is_refused(string range)
    {
        Assert.False(GoveeScanRanges.TryParseRange(range, out var hosts, out var error));

        Assert.Empty(hosts);
        Assert.Contains(range, error);
    }

    [Fact]
    public void Parse_combines_ranges_without_repeating_an_address()
    {
        var plan = GoveeScanRanges.Parse("192.168.1.0/30, 192.168.1.2 ,192.168.2.9");

        Assert.Empty(plan.Errors);
        Assert.Equal(new[] { "192.168.1.1", "192.168.1.2", "192.168.2.9" }, plan.Addresses.Select(a => a.ToString()));
    }

    [Fact]
    public void Parse_keeps_the_valid_ranges_and_names_the_others()
    {
        var plan = GoveeScanRanges.Parse("192.168.1.0/30,10.0.0.0/8,nonsense");

        Assert.Equal(2, plan.Addresses.Count);
        Assert.Equal(2, plan.Errors.Count);
        Assert.Contains("10.0.0.0/8", plan.Errors[0]);
        Assert.Contains("nonsense", plan.Errors[1]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void No_range_means_nothing_to_search(string? setting)
    {
        var plan = GoveeScanRanges.Parse(setting);

        Assert.Empty(plan.Addresses);
        Assert.Empty(plan.Errors);
    }
}
