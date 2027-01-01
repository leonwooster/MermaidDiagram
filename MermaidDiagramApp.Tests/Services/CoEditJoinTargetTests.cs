using MermaidDiagramApp.Models;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class CoEditJoinTargetTests
{
    private static CoEditJoinTarget Ok(string address, string? code = null)
    {
        Assert.True(CoEditJoinTarget.TryParse(address, code, out var target, out var error), error);
        Assert.Null(error);
        return target!;
    }

    private static string Bad(string? address, string? code = null)
    {
        Assert.False(CoEditJoinTarget.TryParse(address, code, out var target, out var error));
        Assert.Null(target);
        Assert.False(string.IsNullOrEmpty(error));
        return error!;
    }

    [Fact]
    public void FullWsUrl()
    {
        Assert.Equal(new CoEditJoinTarget("192.168.1.20", 47810, "ABC234"), Ok("ws://192.168.1.20:47810/coedit/ABC234"));
    }

    [Fact]
    public void HostPortRoom_NoScheme()
    {
        Assert.Equal(new CoEditJoinTarget("192.168.1.20", 47810, "ABC234"), Ok("192.168.1.20:47810/ABC234"));
    }

    [Fact]
    public void HostOnly_PlusSeparateCode_DefaultPort()
    {
        Assert.Equal(new CoEditJoinTarget("192.168.1.20", 47810, "K7MQ2P"), Ok("192.168.1.20", "k7m-q2p"));
    }

    [Fact]
    public void HostPort_PlusSeparateCode()
    {
        Assert.Equal(new CoEditJoinTarget("10.0.0.7", 50000, "K7MQ2P"), Ok(" 10.0.0.7:50000 ", "K7MQ2P"));
    }

    [Fact]
    public void ExplicitCodeWinsOverAddressRoom()
    {
        Assert.Equal("K7MQ2P", Ok("ws://10.0.0.7:47810/coedit/ABC234", "K7MQ2P").Room);
    }

    [Theory]
    [InlineData("localhost:47810/ABC234", "localhost")]
    [InlineData("WS://My-PC.local:47810/coedit/abc234", "my-pc.local")]
    [InlineData("desk42/ABC234", "desk42")]
    public void HostNames_Accepted_LowerCased(string address, string host)
    {
        var target = Ok(address);
        Assert.Equal(host, target.Host);
        Assert.Equal("ABC234", target.Room);
    }

    [Fact]
    public void ToUrl_RoundTrips()
    {
        var target = Ok("192.168.1.20:47811", "ABC234");
        Assert.Equal("ws://192.168.1.20:47811/coedit/ABC234", target.ToUrl());
        Assert.Equal(target, Ok(target.ToUrl()));
    }

    [Theory]
    [InlineData("wss://192.168.1.20:47810/coedit/ABC234")]
    [InlineData("http://192.168.1.20:47810/coedit/ABC234")]
    [InlineData("[::1]:47810/ABC234")]
    [InlineData("fe80::1/ABC234")]
    [InlineData("user@192.168.1.20:47810/ABC234")]
    [InlineData("192.168.1.20:47810/coedit/ABC234?x=1")]
    [InlineData("192.168.1.20:47810/coedit/ABC234#frag")]
    [InlineData("192.168.1.20:0/ABC234")]
    [InlineData("192.168.1.20:65536/ABC234")]
    [InlineData("192.168.1.20:abc/ABC234")]
    [InlineData("192.168.1.256:47810/ABC234")]
    [InlineData("2130706433:47810/ABC234")]
    [InlineData("10.1:47810/ABC234")]
    [InlineData("bad_host:47810/ABC234")]
    [InlineData("-host:47810/ABC234")]
    [InlineData("192.168.1.20:47810/other/ABC234")]
    [InlineData("192.168.1.20:47810/a/b/c")]
    public void InvalidAddresses(string address)
    {
        Bad(address);
    }

    [Theory]
    [InlineData("192.168.1.20", null)]
    [InlineData("192.168.1.20:47810", "")]
    [InlineData("192.168.1.20", "ABC12")]
    [InlineData("192.168.1.20", "ABCDE0")]
    [InlineData("192.168.1.20/IIIIII", null)]
    public void MissingOrInvalidRoom(string address, string? code)
    {
        Bad(address, code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void EmptyAddress(string? address)
    {
        Bad(address, "ABC234");
    }

    [Fact]
    public void OverlongAddress_Rejected()
    {
        Bad(new string('a', 201), "ABC234");
    }
}
