using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Remembers the Canvas Edit tool defaults in the key/value settings store: the Add Node shape
    /// (<c>Canvas.DefaultShape</c>, <c>rect</c>), the Connect edge style (<c>Canvas.EdgeStyle</c>,
    /// <c>arrow</c>) and whether the first-use hint was shown (<c>Canvas.HintShown</c>). Shapes and
    /// styles are stored as their lowercase names; unknown names or wrong types read as the
    /// default. Never throws.
    /// </summary>
    public sealed class CanvasSettingsService
    {
        public const string DefaultShapeKey = "Canvas.DefaultShape";
        public const string EdgeStyleKey = "Canvas.EdgeStyle";
        public const string HintShownKey = "Canvas.HintShown";

        public const CanvasNodeShape DefaultShape = CanvasNodeShape.Rect;
        public const CanvasEdgeStyle DefaultEdgeStyle = CanvasEdgeStyle.Arrow;
        public const bool DefaultHintShown = false;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public CanvasSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal CanvasSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public CanvasNodeShape LoadDefaultShape() =>
            Read(DefaultShapeKey) is string name && MermaidCanvasEditService.TryParseShape(name, out var shape) ? shape : DefaultShape;

        public void SaveDefaultShape(CanvasNodeShape shape)
        {
            if (!Enum.IsDefined(shape)) return;
            Write(DefaultShapeKey, MermaidCanvasEditService.GetShapeName(shape));
        }

        public CanvasEdgeStyle LoadEdgeStyle() =>
            Read(EdgeStyleKey) is string name && MermaidCanvasEditService.TryParseEdgeStyle(name, out var style) ? style : DefaultEdgeStyle;

        public void SaveEdgeStyle(CanvasEdgeStyle style)
        {
            if (!Enum.IsDefined(style)) return;
            Write(EdgeStyleKey, MermaidCanvasEditService.GetEdgeStyleName(style));
        }

        /// <summary>Lenient: bool, "true"/"false" text or a number (non-zero = shown).</summary>
        public bool LoadHintShown() => InspectorSettingsService.ReadBool(Read(HintShownKey), DefaultHintShown);

        public void SaveHintShown(bool shown) => Write(HintShownKey, shown);

        private object? Read(string key)
        {
            if (_store == null) return null;
            try
            {
                return _store.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.Message}");
                return null;
            }
        }

        private void Write(string key, object value)
        {
            if (_store == null) return;
            try
            {
                _store.Set(key, value);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save {key}: {ex.Message}");
            }
        }

        private static IKeyValueStore? TryGetDefaultStore()
        {
            try
            {
                return PortableKeyValueStore.Instance;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Canvas settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
