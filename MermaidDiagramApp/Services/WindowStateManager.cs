using Microsoft.UI.Windowing;
using System;
using System.IO;
using System.Text.Json;
using Windows.Storage;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    public class WindowState
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool IsMaximized { get; set; }
    }

    public static class WindowStateManager
    {
        private const string SettingsFileName = "window-state.json";

        private static readonly ILogger Logger = LoggingService.Instance.CreateLogger("WindowStateManager");

        public static async void SaveWindowState(AppWindow appWindow)
        {
            try
            {
                var windowState = new WindowState
                {
                    X = appWindow.Position.X,
                    Y = appWindow.Position.Y,
                    Width = appWindow.Size.Width,
                    Height = appWindow.Size.Height,
                    IsMaximized = appWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped && 
                                 ((OverlappedPresenter)appWindow.Presenter).State == OverlappedPresenterState.Maximized
                };

                var json = JsonSerializer.Serialize(windowState, new JsonSerializerOptions { WriteIndented = true });
                var filePath = Path.Combine(AppEnvironment.LocalDataPath, SettingsFileName);
                await File.WriteAllTextAsync(filePath, json);
            }
            catch (Exception ex)
            {
                Logger.LogError($"Failed to save window state: {ex.Message}", ex);
            }
        }

        public static async System.Threading.Tasks.Task<WindowState?> LoadWindowStateAsync()
        {
            try
            {
                var filePath = Path.Combine(AppEnvironment.LocalDataPath, SettingsFileName);
                if (!File.Exists(filePath))
                {
                    return null;
                }

                var json = await File.ReadAllTextAsync(filePath);
                return JsonSerializer.Deserialize<WindowState>(json);
            }
            catch (Exception ex)
            {
                Logger.LogError($"Failed to load window state: {ex.Message}", ex);
                return null;
            }
        }
    }
}
