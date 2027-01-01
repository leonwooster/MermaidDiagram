using System.Net;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class CoEditSettingsServiceTests
{
    [Fact]
    public void Defaults_WhenEmpty()
    {
        var s = new CoEditSettingsService(new InMemoryKeyValueStore());
        Assert.Equal(string.Empty, s.LoadDisplayName());
        Assert.Equal(47810, s.LoadPort());
        Assert.Equal("loopback", s.LoadBind());
        Assert.Equal(CoEditRole.Editor, s.LoadDefaultRole());
        Assert.Equal(string.Empty, s.LoadLastJoinAddress());
        Assert.Equal("system", s.LoadSnapshotDefaultTheme());
        Assert.True(s.LoadSnapshotIncludeSource());
        Assert.Equal(string.Empty, s.LoadSnapshotLastAuthor());
    }

    [Fact]
    public void NullStore_DefaultsAndNoThrow()
    {
        var s = new CoEditSettingsService(null);
        s.SavePort(5000);
        s.SaveDisplayName("x");
        Assert.Equal(47810, s.LoadPort());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1024, 1024)]
    [InlineData(65535, 65535)]
    [InlineData(80, 47810)]
    [InlineData(65536, 47810)]
    [InlineData(-5, 47810)]
    public void Port_StoredAsDouble_Clamped(int port, int expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(CoEditSettingsService.PortKey, (double)port);
        Assert.Equal(expected, new CoEditSettingsService(store).LoadPort());
    }

    [Fact]
    public void Port_RoundTrip_InvalidSaveIgnored_WrongTypesDefault()
    {
        var store = new InMemoryKeyValueStore();
        var s = new CoEditSettingsService(store);
        s.SavePort(50000);
        Assert.Equal(50000.0, store.TryGetValue(CoEditSettingsService.PortKey, out var raw) ? raw : null);
        Assert.Equal(50000, s.LoadPort());
        s.SavePort(22);
        Assert.Equal(50000, s.LoadPort());
        store.Set(CoEditSettingsService.PortKey, 5000.5);
        Assert.Equal(47810, s.LoadPort());
        store.Set(CoEditSettingsService.PortKey, true);
        Assert.Equal(47810, s.LoadPort());
    }

    [Theory]
    [InlineData("loopback", "loopback")]
    [InlineData("ALL", "all")]
    [InlineData("192.168.1.20", "192.168.1.20")]
    [InlineData("::1", "loopback")]
    [InlineData("10.1", "loopback")]
    [InlineData("999.1.1.1", "loopback")]
    [InlineData("eth0", "loopback")]
    public void Bind_Validated(string stored, string expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(CoEditSettingsService.BindKey, stored);
        Assert.Equal(expected, new CoEditSettingsService(store).LoadBind());
    }

    [Fact]
    public void ResolveBindAddress()
    {
        Assert.Equal(IPAddress.Loopback, CoEditSettingsService.ResolveBindAddress("loopback"));
        Assert.Equal(IPAddress.Any, CoEditSettingsService.ResolveBindAddress("all"));
        Assert.Equal(IPAddress.Parse("192.168.1.20"), CoEditSettingsService.ResolveBindAddress("192.168.1.20"));
        Assert.Equal(IPAddress.Loopback, CoEditSettingsService.ResolveBindAddress("junk"));
    }

    [Fact]
    public void DisplayName_RoleAndAddress_RoundTrip_WithCaps()
    {
        var store = new InMemoryKeyValueStore();
        var s = new CoEditSettingsService(store);
        s.SaveDisplayName("  Ann\u0007 " + new string('x', 60));
        Assert.True(s.LoadDisplayName().Length <= 40);
        Assert.StartsWith("Ann", s.LoadDisplayName());
        s.SaveDefaultRole(CoEditRole.ReadOnlyViewer);
        Assert.Equal(CoEditRole.ReadOnlyViewer, new CoEditSettingsService(store).LoadDefaultRole());
        s.SaveDefaultRole(CoEditRole.Host);
        Assert.Equal(CoEditRole.ReadOnlyViewer, s.LoadDefaultRole());
        s.SaveLastJoinAddress("192.168.1.20:47810/ABC234");
        Assert.Equal("192.168.1.20:47810/ABC234", s.LoadLastJoinAddress());
        s.SaveLastJoinAddress(new string('a', 201));
        Assert.Equal("192.168.1.20:47810/ABC234", s.LoadLastJoinAddress());
    }

    [Fact]
    public void Snapshot_Settings_RoundTrip_AndLenient()
    {
        var store = new InMemoryKeyValueStore();
        var s = new CoEditSettingsService(store);
        s.SaveSnapshotDefaultTheme("Dark");
        Assert.Equal("dark", s.LoadSnapshotDefaultTheme());
        s.SaveSnapshotDefaultTheme("neon");
        Assert.Equal("dark", s.LoadSnapshotDefaultTheme());
        s.SaveSnapshotIncludeSource(false);
        Assert.False(s.LoadSnapshotIncludeSource());
        store.Set(CoEditSettingsService.SnapshotIncludeSourceKey, "false");
        Assert.True(s.LoadSnapshotIncludeSource());
        s.SaveSnapshotLastAuthor(new string('b', 100));
        Assert.Equal(80, s.LoadSnapshotLastAuthor().Length);
        store.Set(CoEditSettingsService.SnapshotDefaultThemeKey, 3.0);
        Assert.Equal("system", s.LoadSnapshotDefaultTheme());
    }

    [Fact]
    public void NoSecretKeys_AndSourceHasNoPinText()
    {
        var keys = typeof(CoEditSettingsService).GetFields()
            .Where(f => f.IsLiteral && f.Name.EndsWith("Key", StringComparison.Ordinal))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        Assert.Equal(8, keys.Count);
        Assert.All(keys, k => Assert.DoesNotMatch(new Regex("(?i)pin|pass|secret|token|password"), k));
        Assert.All(keys, k => Assert.Matches("^(CoEdit|Snapshot)\\.", k));
    }
}
