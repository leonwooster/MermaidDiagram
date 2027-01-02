using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary><c>version</c>: tool version, engine info and the bundled Mermaid version.</summary>
    public static class VersionCommand
    {
        public static string ReadMermaidVersion(CliEnvironment env)
        {
            var path = Path.Combine(env.BaseDirectory, "assets", "mermaid-version.txt");
            var text = env.FileSystem.ReadAllText(path, 4096) ?? PhysicalCliFileSystem.Instance.ReadAllText(path, 4096);
            return string.IsNullOrWhiteSpace(text) ? "unknown" : text.Trim().Split('\n')[0].Trim();
        }

        public static Task<int> RunAsync(CliCommandContext ctx)
        {
            var version = ctx.ToolVersion;
            var mermaid = ReadMermaidVersion(ctx.Environment);
            var rules = LintRuleCatalog.All.Count;
            var runtime = RuntimeInformation.FrameworkDescription;
            if (ctx.Options.Format == "json")
            {
                using var stream = new MemoryStream();
                using (var w = new Utf8JsonWriter(stream, EngineJson.WriterOptions()))
                {
                    w.WriteStartObject();
                    w.WriteString("tool", SarifWriter.ToolName);
                    w.WriteString("version", version);
                    w.WriteString("mermaid", mermaid);
                    w.WriteNumber("lintRules", rules);
                    w.WriteString("runtime", runtime);
                    w.WriteEndObject();
                }

                ctx.Stdout.Write(EngineJson.NormalizeNewlines(Encoding.UTF8.GetString(stream.ToArray())) + "\n");
            }
            else
            {
                ctx.Stdout.Write($"{SarifWriter.ToolName} {version}\nengine: MermaidDiagram offline engine ({rules} lint rules, LINK001-LINK008, SARIF 2.1.0)\nmermaid: {mermaid}\nruntime: {runtime}\n");
            }

            return Task.FromResult(CliExitCodes.Ok);
        }
    }
}
