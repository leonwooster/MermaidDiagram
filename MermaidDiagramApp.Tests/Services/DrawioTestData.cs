using System.IO;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Locates fixtures under <c>MermaidDiagramApp.Tests/TestData/Drawio</c> by walking up from the test output folder.</summary>
internal static class DrawioTestData
{
    public static string Folder
    {
        get
        {
            var dir = Directory.GetCurrentDirectory();
            while (dir != null)
            {
                var candidate = Path.Combine(dir, "MermaidDiagramApp.Tests", "TestData", "Drawio");
                if (Directory.Exists(candidate)) return candidate;
                dir = Directory.GetParent(dir)?.FullName;
            }
            throw new DirectoryNotFoundException("Could not find MermaidDiagramApp.Tests/TestData/Drawio");
        }
    }

    public static string PathOf(string name) => Path.Combine(Folder, name.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));

    public static string Read(string name) => File.ReadAllText(PathOf(name));

    public static bool Exists(string name) => File.Exists(PathOf(name));
}
