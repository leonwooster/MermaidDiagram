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

        /// <summary>v1.7: sequence message arrow (one of <see cref="ExtendedCanvasWebMessages.AllowedSequenceArrows"/>).</summary>
        public const string SeqArrowKey = "Canvas.SeqArrow";

        /// <summary>v1.7: ER left cardinality name (<c>exactlyOne</c>, …).</summary>
        public const string ErLeftKey = "Canvas.ErLeft";

        /// <summary>v1.7: ER right cardinality name.</summary>
        public const string ErRightKey = "Canvas.ErRight";

        /// <summary>v1.7: ER identifying (solid) relationships.</summary>
        public const string ErIdentifyingKey = "Canvas.ErIdentifying";

        /// <summary>v1.7: class relation name (<c>association</c>, …).</summary>
        public const string ClassRelationKey = "Canvas.ClassRelation";

        public const CanvasNodeShape DefaultShape = CanvasNodeShape.Rect;
        public const CanvasEdgeStyle DefaultEdgeStyle = CanvasEdgeStyle.Arrow;
        public const bool DefaultHintShown = false;
        public const string DefaultSeqArrow = "->>";
        public const ErCardinality DefaultErLeft = ErCardinality.ExactlyOne;
        public const ErCardinality DefaultErRight = ErCardinality.ZeroOrMore;
        public const bool DefaultErIdentifying = true;
        public const ClassRelationType DefaultClassRelation = ClassRelationType.Association;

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

        /// <summary>The stored arrow when it is in the whitelist (exact match), else <see cref="DefaultSeqArrow"/>.</summary>
        public string LoadSeqArrow() =>
            ExtendedCanvasWebMessages.NormalizeSequenceArrow(Read(SeqArrowKey) as string) ?? DefaultSeqArrow;

        /// <summary>Ignores arrows outside the whitelist.</summary>
        public void SaveSeqArrow(string? arrow)
        {
            var normalized = ExtendedCanvasWebMessages.NormalizeSequenceArrow(arrow);
            if (normalized != null) Write(SeqArrowKey, normalized);
        }

        public ErCardinality LoadErLeft() => ReadCardinality(ErLeftKey, DefaultErLeft);

        public void SaveErLeft(ErCardinality value) => WriteCardinality(ErLeftKey, value);

        public ErCardinality LoadErRight() => ReadCardinality(ErRightKey, DefaultErRight);

        public void SaveErRight(ErCardinality value) => WriteCardinality(ErRightKey, value);

        /// <summary>Lenient: bool, "true"/"false" text or a number (non-zero = identifying).</summary>
        public bool LoadErIdentifying() => InspectorSettingsService.ReadBool(Read(ErIdentifyingKey), DefaultErIdentifying);

        public void SaveErIdentifying(bool identifying) => Write(ErIdentifyingKey, identifying);

        public ClassRelationType LoadClassRelation() =>
            Read(ClassRelationKey) is string name && ExtendedCanvasWebMessages.TryParseClassRelationName(name, out var relation) ? relation : DefaultClassRelation;

        public void SaveClassRelation(ClassRelationType relation)
        {
            if (!Enum.IsDefined(relation)) return;
            Write(ClassRelationKey, ExtendedCanvasWebMessages.GetClassRelationName(relation));
        }

        private ErCardinality ReadCardinality(string key, ErCardinality fallback) =>
            Read(key) is string name && ExtendedCanvasWebMessages.TryParseErCardinalityName(name, out var value) ? value : fallback;

        private void WriteCardinality(string key, ErCardinality value)
        {
            if (!Enum.IsDefined(value)) return;
            Write(key, ExtendedCanvasWebMessages.GetErCardinalityName(value));
        }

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
