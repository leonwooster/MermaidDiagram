using System.Runtime.InteropServices;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// <see cref="PackageIdentity.Interpret"/> over every native result path (spec §6.1.1): no package,
/// buffer sizing and growth, success, unknown codes and the P/Invoke exceptions. No real P/Invoke
/// except <see cref="PackageIdentity.Current"/>, which must not crash on Linux.
/// </summary>
public class PackageIdentityTests
{
    private const string Pfn = "PixlrLabs.MermaidDiagram_1.9.0.0_x64__8wekyb3d8bbwe";

    /// <summary>Scripted native call: returns the queued results in order and records buffer lengths.</summary>
    private sealed class ScriptedCall
    {
        private readonly Queue<(int rc, int length, string? name)> _results;
        public List<int> BufferLengths { get; } = new();

        public ScriptedCall(params (int rc, int length, string? name)[] results) => _results = new(results);

        public (int rc, int length, string? name) Invoke(int bufferLength)
        {
            BufferLengths.Add(bufferLength);
            return _results.Count > 0 ? _results.Dequeue() : throw new InvalidOperationException("unexpected call");
        }
    }

    [Fact]
    public void NoPackage_IsUnpackaged_WithoutDiagnostic()
    {
        var call = new ScriptedCall((PackageIdentity.AppModelErrorNoPackage, 0, null));
        var result = PackageIdentity.Interpret(call.Invoke);

        Assert.False(result.IsPackaged);
        Assert.Null(result.PackageFullName);
        Assert.Null(result.Diagnostic);
        Assert.Equal(new[] { 0 }, call.BufferLengths);
    }

    [Fact]
    public void InsufficientBuffer_ThenSuccess_IsPackaged_WithTrimmedName()
    {
        var call = new ScriptedCall(
            (PackageIdentity.ErrorInsufficientBuffer, Pfn.Length + 1, null),
            (PackageIdentity.ErrorSuccess, Pfn.Length + 1, Pfn + "\0"));

        var result = PackageIdentity.Interpret(call.Invoke);

        Assert.True(result.IsPackaged);
        Assert.Equal(Pfn, result.PackageFullName);
        Assert.Null(result.Diagnostic);
        Assert.Equal(new[] { 0, Pfn.Length + 1 }, call.BufferLengths);
    }

    [Fact]
    public void NameGrewBetweenCalls_RetriesOnce_ThenSucceeds()
    {
        var call = new ScriptedCall(
            (PackageIdentity.ErrorInsufficientBuffer, 20, null),
            (PackageIdentity.ErrorInsufficientBuffer, 40, null),
            (PackageIdentity.ErrorSuccess, 40, Pfn + "\0\0\0"));

        var result = PackageIdentity.Interpret(call.Invoke);

        Assert.True(result.IsPackaged);
        Assert.Equal(Pfn, result.PackageFullName);
        Assert.Equal(new[] { 0, 20, 40 }, call.BufferLengths);
    }

    [Fact]
    public void NameKeptGrowing_GivesUpAfterOneRetry_Unpackaged()
    {
        var call = new ScriptedCall(
            (PackageIdentity.ErrorInsufficientBuffer, 20, null),
            (PackageIdentity.ErrorInsufficientBuffer, 40, null),
            (PackageIdentity.ErrorInsufficientBuffer, 80, null));

        var result = PackageIdentity.Interpret(call.Invoke);

        Assert.False(result.IsPackaged);
        Assert.NotNull(result.Diagnostic);
        Assert.Equal(3, call.BufferLengths.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(PackageIdentity.MaxBufferLength + 1)]
    [InlineData(int.MaxValue)]
    public void InsufficientBuffer_WithInvalidLength_IsUnpackaged_NoSecondCall(int length)
    {
        var call = new ScriptedCall((PackageIdentity.ErrorInsufficientBuffer, length, null));

        var result = PackageIdentity.Interpret(call.Invoke);

        Assert.False(result.IsPackaged);
        Assert.Contains(length.ToString(), result.Diagnostic);
        Assert.Single(call.BufferLengths);
    }

    [Fact]
    public void LengthAtCap_IsAccepted()
    {
        var call = new ScriptedCall(
            (PackageIdentity.ErrorInsufficientBuffer, PackageIdentity.MaxBufferLength, null),
            (PackageIdentity.ErrorSuccess, PackageIdentity.MaxBufferLength, Pfn));

        Assert.True(PackageIdentity.Interpret(call.Invoke).IsPackaged);
    }

    [Theory]
    [InlineData(5)]       // ERROR_ACCESS_DENIED
    [InlineData(87)]      // ERROR_INVALID_PARAMETER
    [InlineData(-1)]
    public void UnknownReturnCode_IsUnpackaged_WithRcDiagnostic(int rc)
    {
        var result = PackageIdentity.Interpret(new ScriptedCall((rc, 0, null)).Invoke);

        Assert.False(result.IsPackaged);
        Assert.Equal($"rc={rc}", result.Diagnostic);
    }

    [Fact]
    public void UnknownReturnCode_OnSecondCall_IsUnpackaged()
    {
        var call = new ScriptedCall((PackageIdentity.ErrorInsufficientBuffer, 30, null), (87, 30, null));

        Assert.Equal("rc=87", PackageIdentity.Interpret(call.Invoke).Diagnostic);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\0\0")]
    public void Success_WithEmptyName_IsUnpackaged(string? name)
    {
        var result = PackageIdentity.Interpret(new ScriptedCall((PackageIdentity.ErrorSuccess, 0, name)).Invoke);

        Assert.False(result.IsPackaged);
        Assert.NotNull(result.Diagnostic);
    }

    [Fact]
    public void Success_OnSizeQuery_IsPackaged()
    {
        var result = PackageIdentity.Interpret(new ScriptedCall((PackageIdentity.ErrorSuccess, Pfn.Length, Pfn)).Invoke);

        Assert.True(result.IsPackaged);
        Assert.Equal(Pfn, result.PackageFullName);
    }

    public static IEnumerable<object[]> NativeExceptions() => new[]
    {
        new object[] { new DllNotFoundException("kernel32") },
        new object[] { new EntryPointNotFoundException("GetCurrentPackageFullName") },
        new object[] { new SEHException("boom") },
    };

    [Theory]
    [MemberData(nameof(NativeExceptions))]
    public void NativeExceptions_AreUnpackaged_WithTypeDiagnostic(Exception exception)
    {
        var result = PackageIdentity.Interpret(_ => throw exception);

        Assert.False(result.IsPackaged);
        Assert.Equal(exception.GetType().Name, result.Diagnostic);
    }

    [Fact]
    public void AnyOtherException_IsUnpackaged_NeverThrows()
    {
        var result = PackageIdentity.Interpret(_ => throw new InvalidOperationException("odd"));

        Assert.False(result.IsPackaged);
        Assert.Contains("InvalidOperationException", result.Diagnostic);
    }

    [Fact]
    public void ExceptionOnSecondCall_IsUnpackaged()
    {
        var calls = 0;
        var result = PackageIdentity.Interpret(n =>
            calls++ == 0 ? (PackageIdentity.ErrorInsufficientBuffer, 10, null) : throw new EntryPointNotFoundException());

        Assert.False(result.IsPackaged);
        Assert.Equal(nameof(EntryPointNotFoundException), result.Diagnostic);
    }

    [Fact]
    public void NullCall_IsUnpackaged()
    {
        Assert.False(PackageIdentity.Interpret(null!).IsPackaged);
    }

    [Fact]
    public void Evaluate_NonWindows_IsUnpackaged_AndNeverCallsNative()
    {
        var called = false;
        var result = PackageIdentity.Evaluate(false, true, _ => { called = true; return (0, 0, Pfn); });

        Assert.False(called);
        Assert.Equal(new PackageProbeResult(false, null, "not Windows"), result);
    }

    [Fact]
    public void Evaluate_OldWindows_IsUnpackaged_AndNeverCallsNative()
    {
        var called = false;
        var result = PackageIdentity.Evaluate(true, false, _ => { called = true; return (0, 0, Pfn); });

        Assert.False(called);
        Assert.False(result.IsPackaged);
        Assert.Equal(PackageIdentity.OldWindowsDiagnostic, result.Diagnostic);
    }

    [Fact]
    public void Evaluate_Windows_DelegatesToInterpret()
    {
        var result = PackageIdentity.Evaluate(true, true, new ScriptedCall((PackageIdentity.ErrorSuccess, Pfn.Length, Pfn)).Invoke);

        Assert.True(result.IsPackaged);
    }

    [Fact]
    public void Current_NeverThrows_AndIsUnpackagedOffWindows()
    {
        var result = PackageIdentity.Current;

        Assert.NotNull(result);
        Assert.Same(result, PackageIdentity.Current);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(new PackageProbeResult(false, null, "not Windows"), result);
        }
        else
        {
            // The xUnit host is never packaged.
            Assert.False(result.IsPackaged);
        }
    }

    [Fact]
    public void NativeProbe_NeverThrows()
    {
        var result = new NativePackageIdentityProbe().Probe();

        Assert.False(result.IsPackaged);
    }

    private sealed class ThrowingProbe : IPackageIdentityProbe
    {
        public PackageProbeResult Probe() => throw new InvalidOperationException("probe failed");
    }

    [Fact]
    public void SafeProbe_ThrowingProbe_IsUnpackaged()
    {
        var result = PackageIdentity.SafeProbe(new ThrowingProbe());

        Assert.False(result.IsPackaged);
        Assert.Contains("probe failed", result.Diagnostic);
    }

    [Fact]
    public void DescribeEdition_FormatsBothEditions()
    {
        Assert.Equal($"Edition: Microsoft Store (package {Pfn})",
            PackageIdentity.DescribeEdition(new PackageProbeResult(true, Pfn, null), AppDataRootKind.PackageLocalState));
        Assert.Equal("Edition: Standalone (data: PortableNextToExe)",
            PackageIdentity.DescribeEdition(new PackageProbeResult(false, null, null), AppDataRootKind.PortableNextToExe));
        Assert.Equal("Edition: Standalone (data: LocalAppDataFallback)",
            PackageIdentity.DescribeEdition(new PackageProbeResult(false, null, "not Windows"), AppDataRootKind.LocalAppDataFallback));
    }

    [Fact]
    public void ErrorCodes_MatchWin32Values()
    {
        Assert.Equal(0, PackageIdentity.ErrorSuccess);
        Assert.Equal(122, PackageIdentity.ErrorInsufficientBuffer);
        Assert.Equal(15700, PackageIdentity.AppModelErrorNoPackage);
    }
}
