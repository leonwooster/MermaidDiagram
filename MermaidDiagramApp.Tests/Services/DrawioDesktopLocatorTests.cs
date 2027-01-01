using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioDesktopLocatorTests
{
    private static readonly Dictionary<string, string?> WindowsEnv = new()
    {
        ["LOCALAPPDATA"] = @"C:\Users\leon\AppData\Local",
        ["ProgramFiles"] = @"C:\Program Files",
        ["ProgramFiles(x86)"] = @"C:\Program Files (x86)\"
    };

    private static Func<string, string?> Env(Dictionary<string, string?> values) => name => values.TryGetValue(name, out var v) ? v : null;

    [Fact]
    public void Candidates_AreTheThreeFixedLocations_InOrder()
    {
        var candidates = DrawioDesktopLocator.GetInstallCandidates(Env(WindowsEnv));
        Assert.Equal(new[]
        {
            @"C:\Users\leon\AppData\Local\Programs\draw.io\draw.io.exe",
            @"C:\Program Files\draw.io\draw.io.exe",
            @"C:\Program Files (x86)\draw.io\draw.io.exe"
        }, candidates);
    }

    [Fact]
    public void Candidates_SkipUnsetOrUnsafeVariables()
    {
        var env = new Dictionary<string, string?>
        {
            ["LOCALAPPDATA"] = "",
            ["ProgramFiles"] = @"\\server\share",
            ["ProgramFiles(x86)"] = "relative\\path"
        };
        Assert.Empty(DrawioDesktopLocator.GetInstallCandidates(Env(env)));
    }

    [Fact]
    public void Candidates_ThrowingEnvironment_IsTreatedAsUnset()
    {
        Assert.Empty(DrawioDesktopLocator.GetInstallCandidates(_ => throw new InvalidOperationException()));
    }

    [Fact]
    public void Locate_PerUserInstallWins()
    {
        var all = new HashSet<string>(DrawioDesktopLocator.GetInstallCandidates(Env(WindowsEnv)));
        var location = DrawioDesktopLocator.Locate(Env(WindowsEnv), all.Contains);
        Assert.NotNull(location);
        Assert.Equal(@"C:\Users\leon\AppData\Local\Programs\draw.io\draw.io.exe", location!.ExecutablePath);
        Assert.False(location.IsUserOverride);
    }

    [Fact]
    public void Locate_FallsBackToProgramFilesX86()
    {
        var location = DrawioDesktopLocator.Locate(Env(WindowsEnv), p => p == @"C:\Program Files (x86)\draw.io\draw.io.exe");
        Assert.Equal(@"C:\Program Files (x86)\draw.io\draw.io.exe", location!.ExecutablePath);
    }

    [Fact]
    public void Locate_NothingInstalled_ReturnsNull()
    {
        Assert.Null(DrawioDesktopLocator.Locate(Env(WindowsEnv), _ => false));
    }

    [Fact]
    public void Locate_ProbeExceptions_CountAsMissing()
    {
        Assert.Null(DrawioDesktopLocator.Locate(Env(WindowsEnv), _ => throw new IOException()));
    }

    [Fact]
    public void Locate_ValidExistingOverride_Wins()
    {
        const string custom = @"D:\Tools\draw.io\draw.io.exe";
        var location = DrawioDesktopLocator.Locate(Env(WindowsEnv), _ => true, custom);
        Assert.Equal(custom, location!.ExecutablePath);
        Assert.True(location.IsUserOverride);
    }

    [Fact]
    public void Locate_MissingOverride_FallsBackToInstalls()
    {
        const string custom = @"D:\Tools\draw.io\draw.io.exe";
        var location = DrawioDesktopLocator.Locate(Env(WindowsEnv), p => p != custom, custom);
        Assert.False(location!.IsUserOverride);
    }

    [Theory]
    [InlineData(@"D:\Tools\draw.io\notepad.exe")]
    [InlineData(@"D:\Tools\draw.io\draw.io.exe.bat")]
    [InlineData(@"\\evil\share\draw.io.exe")]
    [InlineData(@"\\?\C:\draw.io.exe")]
    [InlineData(@"C:draw.io.exe")]
    [InlineData(@"draw.io.exe")]
    [InlineData(@"C:\Tools\..\Windows\draw.io.exe")]
    [InlineData(@"C:\Tools\draw.io.exe:stream")]
    [InlineData("C:\\Tools\\dr\"aw.io.exe")]
    [InlineData("")]
    [InlineData(null)]
    public void Override_Invalid_IsRejected(string? path)
    {
        Assert.NotNull(DrawioDesktopLocator.ValidateOverride(path));
        Assert.False(DrawioDesktopLocator.IsValidOverride(path, _ => true));
    }

    [Theory]
    [InlineData(@"C:\Program Files\draw.io\draw.io.exe")]
    [InlineData(@"D:/apps/DRAW.IO.EXE")]
    [InlineData("/opt/drawio/draw.io.exe")]
    public void Override_WellFormed_IsAccepted(string path)
    {
        Assert.Null(DrawioDesktopLocator.ValidateOverride(path));
    }

    [Fact]
    public void Launcher_StartInfo_HasNoShell_AndOneArgument()
    {
        var info = DrawioDesktopLauncher.CreateStartInfo(@"C:\Program Files\draw.io\draw.io.exe", @"C:\Temp\drawio-bridge\t-a b.drawio");
        Assert.False(info.UseShellExecute);
        Assert.Single(info.ArgumentList);
        Assert.Equal(@"C:\Temp\drawio-bridge\t-a b.drawio", info.ArgumentList[0]);
        Assert.Equal(string.Empty, info.Arguments);
    }

    [Fact]
    public void Launcher_Launches_FoundExecutable()
    {
        var file = Path.GetFullPath("bridge/x.drawio");
        ProcessStartInfo? started = null;
        var launcher = new DrawioDesktopLauncher(Env(WindowsEnv), p => p == file || p == @"C:\Program Files\draw.io\draw.io.exe",
            info => { started = info; return true; });
        var result = launcher.Launch(file);
        Assert.Equal(DrawioLaunchOutcome.Launched, result.Outcome);
        Assert.Equal(@"C:\Program Files\draw.io\draw.io.exe", started!.FileName);
        Assert.Equal(file, started.ArgumentList.Single());
    }

    [Fact]
    public void Launcher_NotInstalled_ReportsNotFound_WithoutStarting()
    {
        var file = Path.GetFullPath("bridge/x.drawio");
        var calls = 0;
        var launcher = new DrawioDesktopLauncher(Env(WindowsEnv), p => p == file, _ => { calls++; return true; });
        var result = launcher.Launch(file);
        Assert.Equal(DrawioLaunchOutcome.NotFound, result.Outcome);
        Assert.Equal(DrawioDesktopLauncher.NotFoundMessage, result.Message);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("relative.drawio")]
    [InlineData("x.txt")]
    public void Launcher_InvalidFile_Fails(string? file)
    {
        var launcher = new DrawioDesktopLauncher(Env(WindowsEnv), _ => true, _ => true);
        var path = file == "x.txt" ? Path.GetFullPath(file) : file;
        Assert.Equal(DrawioLaunchOutcome.Failed, launcher.Launch(path).Outcome);
    }

    [Fact]
    public void Launcher_MissingFile_Fails()
    {
        var launcher = new DrawioDesktopLauncher(Env(WindowsEnv), p => !p.EndsWith(".drawio"), _ => true);
        Assert.Equal(DrawioLaunchOutcome.Failed, launcher.Launch(Path.GetFullPath("gone.drawio")).Outcome);
    }

    [Fact]
    public void Launcher_StartThrows_ReportsFailed()
    {
        var launcher = new DrawioDesktopLauncher(Env(WindowsEnv), _ => true, _ => throw new System.ComponentModel.Win32Exception());
        var result = launcher.Launch(Path.GetFullPath("x.drawio"));
        Assert.Equal(DrawioLaunchOutcome.Failed, result.Outcome);
        Assert.NotNull(result.ExecutablePath);
    }
}
