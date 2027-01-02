using System;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Services;

namespace MermaidDiagramCli;

/// <summary>Thin entry point: every command lives in MermaidDiagramApp/Services/Engine/Cli (spec §1.3, C2).</summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        return await CliApplication.RunAsync(args, Console.Out, Console.Error, CliEnvironment.CreateDefault(AppContext.BaseDirectory), cts.Token);
    }
}
