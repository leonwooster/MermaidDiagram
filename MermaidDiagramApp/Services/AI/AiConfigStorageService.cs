using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services.AI
{
    public static class AiConfigStorageService
    {
        private const string FileName = "ai-config.json";

        private static string FilePath =>
            Path.Combine(AppEnvironment.LocalDataPath, FileName);

        public static async Task SaveAsync(AiConfiguration config)
        {
            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(FilePath, json);
        }

        public static async Task<AiConfiguration?> LoadAsync()
        {
            try
            {
                var path = FilePath;
                if (!File.Exists(path))
                {
                    return null;
                }

                var json = await File.ReadAllTextAsync(path);
                return JsonSerializer.Deserialize<AiConfiguration>(json);
            }
            catch
            {
                return null;
            }
        }
    }
}
