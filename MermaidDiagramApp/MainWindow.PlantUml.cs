using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

// MainWindow.PlantUml.cs (v2.0 Pass 2, spec §7.4 / C4 / C21): the window side of the host.plantuml service
// used by the bundled plantuml-interop plugin. host.invoke('plantuml', detect|import|export, params) reaches
// InvokePlantUmlHostService after PluginHostRequestValidator (host.plantuml permission) in
// MainWindow.Plugins.InvokePluginHostService. The converter is pure C#: no file system, no network, no Java.
// Imports open as a new tab through the plugin's importer contribution (host.openNewDocument); nothing here
// writes to the active document.

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        private PlantUmlHostService? _plantUmlHostService;

        private PlantUmlHostService EnsurePlantUmlHostService()
        {
            if (_plantUmlHostService != null) return _plantUmlHostService;
            var environment = new PlantUmlHostEnvironment(this);
            var factory = ResolveAppService<Func<IPlantUmlHostEnvironment, PlantUmlHostService>>();
            return _plantUmlHostService = factory?.Invoke(environment) ?? new PlantUmlHostService(environment);
        }

        partial void InvokePlantUmlHostService(string method, JsonElement parameters, ref PluginHostServiceResponse? response) =>
            response = InvokePlantUmlHostService(method, parameters);

        /// <summary><c>host.invoke('plantuml', method, params)</c>: never throws (the service reports every failure).</summary>
        internal PluginHostServiceResponse InvokePlantUmlHostService(string method, JsonElement parameters)
        {
            try
            {
                return EnsurePlantUmlHostService().Invoke(method, parameters);
            }
            catch (Exception ex)
            {
                _logger.LogError($"PlantUML host service '{method}' failed: {ex.Message}", ex);
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.HostError, PlantUmlHostService.FailedMessage);
            }
        }

        /// <summary>
        /// File ▸ Open / command line / drop of a PlantUML file: the first enabled importer that claims the extension
        /// (normally plantuml-interop) converts it into a new tab. Without one (plugin disabled) the user is told; PlantUML
        /// text is never opened as a Mermaid document.
        /// </summary>
        private async Task ImportPlantUmlFileAsync(string filePath)
        {
            try
            {
                if (!_pluginsInitialized) InitializePlugins();
                var importer = _pluginRegistry.GetImportersFor(System.IO.Path.GetFileName(filePath)).FirstOrDefault();
                if (importer == null)
                {
                    ShowToast("Enable the PlantUML Interop plugin (Ctrl+Shift+X) to open PlantUML files.");
                    return;
                }
                await ImportFileWithPluginAsync(importer.Key, filePath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"PlantUML import failed: {ex.Message}");
                ShowToast("The PlantUML file couldn't be imported.");
            }
        }

        /// <summary>The window seam of <see cref="PlantUmlHostService"/>: the active editor document (UI thread).</summary>
        private sealed class PlantUmlHostEnvironment : IPlantUmlHostEnvironment
        {
            private readonly MainWindow _owner;

            public PlantUmlHostEnvironment(MainWindow owner) => _owner = owner;

            public DrawioHostDocument? GetActiveDocument() => _owner.GetActiveDrawioDocument();
        }
    }
}
