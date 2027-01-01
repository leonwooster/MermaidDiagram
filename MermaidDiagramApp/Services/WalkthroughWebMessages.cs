using System;

namespace MermaidDiagramApp.Services;

/// <summary>
/// walkthroughState: <paramref name="Index"/> 0-based step, <paramref name="Total"/> steps,
/// <paramref name="DiagramIndex"/> the diagram walked through, <paramref name="Missing"/> unresolved targets
/// of the step. An inactive state (teardown) carries zeros.
/// </summary>
public sealed record WalkthroughStateMessage(bool Active, int Index, int Total, int DiagramIndex, int Missing);

/// <summary>walkthroughExit: the page asked to leave (Esc) at step <paramref name="Index"/>.</summary>
public sealed record WalkthroughExitMessage(int Index);

/// <summary>The optional fragment fields of presentationState: 0-based <paramref name="Step"/> of <paramref name="StepTotal"/>.</summary>
public sealed record PresentationStepMessage(int Step, int StepTotal);

/// <summary>
/// Typed, capped readers for the v2.0 walkthrough page → host messages (spec §5.4, §9.5) plus the
/// Presentation Mode notes toggle and fragment fields. Every reader returns null when the message has
/// another type or a required field is missing, of the wrong type or out of range. Never throws.
/// </summary>
public static class WalkthroughWebMessages
{
    /// <summary>Largest message text the string overloads parse.</summary>
    public const int MaxMessageLength = 4096;

    /// <summary>Highest diagram index accepted.</summary>
    public const int MaxDiagramIndex = 10_000;

    /// <summary>Highest unresolved-target count accepted.</summary>
    public const int MaxMissing = WalkthroughDirectiveParser.MaxTargetsPerStep;

    /// <summary>
    /// walkthroughState. <c>active</c> (JSON boolean or "true"/"false") is required. When active:
    /// <c>total</c> 1..200, <c>index</c> 0..total-1, <c>diagramIndex</c> 0..10,000, <c>missing</c> 0..2,000
    /// (optional, default 0). When inactive, the other fields are ignored.
    /// </summary>
    public static WalkthroughStateMessage? ReadState(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.WalkthroughState)) return null;
        var active = ReadBoolean(message!, "active");
        if (active == null) return null;
        if (active == false) return new WalkthroughStateMessage(false, 0, 0, 0, 0);

        var total = message!.GetInt32("total");
        var index = message.GetInt32("index");
        var diagramIndex = message.GetInt32("diagramIndex");
        if (total is not (>= 1 and <= WalkthroughDirectiveParser.MaxSteps)) return null;
        if (index is not >= 0 || index >= total) return null;
        if (diagramIndex is not (>= 0 and <= MaxDiagramIndex)) return null;

        var missing = 0;
        if (message.HasProperty("missing"))
        {
            var value = message.GetInt32("missing");
            if (value is not (>= 0 and <= MaxMissing)) return null;
            missing = value.Value;
        }
        return new WalkthroughStateMessage(true, index.Value, total.Value, diagramIndex.Value, missing);
    }

    public static WalkthroughStateMessage? ReadState(string? json) => ReadState(ParseSmall(json));

    /// <summary>walkthroughExit: <c>index</c> 0..199 when present and valid, else 0 (an exit is never refused).</summary>
    public static WalkthroughExitMessage? ReadExit(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.WalkthroughExit)) return null;
        var index = message!.GetInt32("index");
        return new WalkthroughExitMessage(index is >= 0 and < WalkthroughDirectiveParser.MaxSteps ? index.Value : 0);
    }

    public static WalkthroughExitMessage? ReadExit(string? json) => ReadExit(ParseSmall(json));

    /// <summary>walkthroughNotesVisibility: <c>visible</c> true or false (JSON boolean or "true"/"false"); anything else null.</summary>
    public static bool? ReadWalkthroughNotesVisibility(WebMessage? message) =>
        Is(message, WebMessageTypes.WalkthroughNotesVisibility) ? ReadBoolean(message!, "visible") : null;

    public static bool? ReadWalkthroughNotesVisibility(string? json) => ReadWalkthroughNotesVisibility(ParseSmall(json));

    /// <summary>presentationNotesVisibility: <c>visible</c> true or false; anything else null.</summary>
    public static bool? ReadPresentationNotesVisibility(WebMessage? message) =>
        Is(message, WebMessageTypes.PresentationNotesVisibility) ? ReadBoolean(message!, "visible") : null;

    public static bool? ReadPresentationNotesVisibility(string? json) => ReadPresentationNotesVisibility(ParseSmall(json));

    /// <summary>
    /// The fragment fields of a presentationState message: null unless both <c>step</c> and <c>stepTotal</c>
    /// are present with <c>stepTotal</c> 1..200 and <c>step</c> 0..stepTotal-1 (slides without steps send neither).
    /// </summary>
    public static PresentationStepMessage? ReadPresentationStep(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.PresentationState)) return null;
        if (!message!.HasProperty("step") || !message.HasProperty("stepTotal")) return null;
        var total = message.GetInt32("stepTotal");
        var step = message.GetInt32("step");
        if (total is not (>= 1 and <= WalkthroughDirectiveParser.MaxSteps)) return null;
        if (step is not >= 0 || step >= total) return null;
        return new PresentationStepMessage(step.Value, total.Value);
    }

    public static PresentationStepMessage? ReadPresentationStep(string? json) => ReadPresentationStep(ParseSmall(json));

    private static bool? ReadBoolean(WebMessage message, string name)
    {
        if (!message.HasProperty(name)) return null;
        // a value GetBoolean can't read falls back to its default, so the two defaults disagree
        var value = message.GetBoolean(name);
        return value == message.GetBoolean(name, defaultValue: true) ? value : null;
    }

    private static bool Is(WebMessage? message, string type) =>
        message != null && string.Equals(message.Type, type, StringComparison.Ordinal);

    private static WebMessage? ParseSmall(string? json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > MaxMessageLength) return null;
        return WebMessageParser.TryParse(json, out var message) ? message : null;
    }
}
