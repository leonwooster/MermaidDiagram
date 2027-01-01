using System.Collections.Generic;
using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class WalkthroughWebMessagesTests
{
    private static string J(string type, params (string Key, object? Value)[] fields)
    {
        var dict = new Dictionary<string, object?> { ["type"] = type };
        foreach (var (key, value) in fields) dict[key] = value;
        return JsonSerializer.Serialize(dict);
    }

    private static WebMessage? P(string json) => WebMessageParser.TryParse(json, out var message) ? message : null;

    [Theory]
    [InlineData(nameof(WebMessageTypes.WalkthroughState), "walkthroughState")]
    [InlineData(nameof(WebMessageTypes.WalkthroughExit), "walkthroughExit")]
    [InlineData(nameof(WebMessageTypes.WalkthroughNotesVisibility), "walkthroughNotesVisibility")]
    [InlineData(nameof(WebMessageTypes.PresentationNotesVisibility), "presentationNotesVisibility")]
    public void Constants_HaveSpecValues(string field, string expected) =>
        Assert.Equal(expected, typeof(WebMessageTypes).GetField(field)!.GetValue(null));

    // ---- walkthroughState ----

    [Fact]
    public void State_Active_AllFields()
    {
        var json = J("walkthroughState", ("active", true), ("index", 2), ("total", 5), ("diagramIndex", 1), ("missing", 3));
        Assert.Equal(new WalkthroughStateMessage(true, 2, 5, 1, 3), WalkthroughWebMessages.ReadState(json));
        Assert.Equal(new WalkthroughStateMessage(true, 2, 5, 1, 3), WalkthroughWebMessages.ReadState(P(json)));
    }

    [Fact]
    public void State_MissingIsOptional() =>
        Assert.Equal(new WalkthroughStateMessage(true, 0, 1, 0, 0),
            WalkthroughWebMessages.ReadState(J("walkthroughState", ("active", true), ("index", 0), ("total", 1), ("diagramIndex", 0))));

    [Fact]
    public void State_Inactive_IgnoresOtherFields() =>
        Assert.Equal(new WalkthroughStateMessage(false, 0, 0, 0, 0),
            WalkthroughWebMessages.ReadState(J("walkthroughState", ("active", false), ("index", -9), ("total", "junk"))));

    [Fact]
    public void State_ActiveAsString() =>
        Assert.NotNull(WalkthroughWebMessages.ReadState(J("walkthroughState", ("active", "true"), ("index", 0), ("total", 1), ("diagramIndex", 0))));

    [Theory]
    [InlineData(null, 0, 1, 0, 0)]      // no active
    [InlineData("yes", 0, 1, 0, 0)]     // unreadable active
    [InlineData(true, -1, 1, 0, 0)]     // index < 0
    [InlineData(true, 1, 1, 0, 0)]      // index == total
    [InlineData(true, 0, 0, 0, 0)]      // total 0
    [InlineData(true, 0, 201, 0, 0)]    // total > 200
    [InlineData(true, 0, 1, -1, 0)]     // diagramIndex < 0
    [InlineData(true, 0, 1, 10001, 0)]  // diagramIndex too large
    [InlineData(true, 0, 1, 0, -1)]     // missing < 0
    [InlineData(true, 0, 1, 0, 2001)]   // missing too large
    public void State_Invalid_ReturnsNull(object? active, int index, int total, int diagramIndex, int missing)
    {
        var fields = new List<(string, object?)> { ("index", index), ("total", total), ("diagramIndex", diagramIndex), ("missing", missing) };
        if (active != null) fields.Add(("active", active));
        Assert.Null(WalkthroughWebMessages.ReadState(J("walkthroughState", fields.ToArray())));
    }

    [Fact]
    public void State_MissingRequiredIndex_ReturnsNull() =>
        Assert.Null(WalkthroughWebMessages.ReadState(J("walkthroughState", ("active", true), ("total", 3), ("diagramIndex", 0))));

    [Fact]
    public void State_WrongType_ReturnsNull() =>
        Assert.Null(WalkthroughWebMessages.ReadState(J("presentationState", ("active", true), ("index", 0), ("total", 1), ("diagramIndex", 0))));

    // ---- walkthroughExit ----

    [Theory]
    [InlineData(3, 3)]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    [InlineData(500, 0)]
    public void Exit_Index(int index, int expected) =>
        Assert.Equal(new WalkthroughExitMessage(expected), WalkthroughWebMessages.ReadExit(J("walkthroughExit", ("index", index))));

    [Fact]
    public void Exit_WithoutIndex_IsAccepted() =>
        Assert.Equal(new WalkthroughExitMessage(0), WalkthroughWebMessages.ReadExit(P(J("walkthroughExit"))));

    [Fact]
    public void Exit_WrongType_ReturnsNull() => Assert.Null(WalkthroughWebMessages.ReadExit(J("walkthroughState", ("index", 1))));

    // ---- notes visibility ----

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void WalkthroughNotes_Visible(object value, bool expected) =>
        Assert.Equal(expected, WalkthroughWebMessages.ReadWalkthroughNotesVisibility(J("walkthroughNotesVisibility", ("visible", value))));

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void PresentationNotes_Visible(bool value, bool expected) =>
        Assert.Equal(expected, WalkthroughWebMessages.ReadPresentationNotesVisibility(P(J("presentationNotesVisibility", ("visible", value)))));

    [Theory]
    [InlineData("yes")]
    [InlineData(1)]
    [InlineData(null)]
    public void NotesVisibility_Junk_ReturnsNull(object? value)
    {
        Assert.Null(WalkthroughWebMessages.ReadWalkthroughNotesVisibility(J("walkthroughNotesVisibility", ("visible", value))));
        Assert.Null(WalkthroughWebMessages.ReadPresentationNotesVisibility(J("presentationNotesVisibility", ("visible", value))));
    }

    [Fact]
    public void NotesVisibility_MissingField_ReturnsNull()
    {
        Assert.Null(WalkthroughWebMessages.ReadWalkthroughNotesVisibility(J("walkthroughNotesVisibility")));
        Assert.Null(WalkthroughWebMessages.ReadPresentationNotesVisibility(J("presentationNotesVisibility")));
    }

    [Fact]
    public void NotesVisibility_TypesAreNotInterchangeable()
    {
        Assert.Null(WalkthroughWebMessages.ReadWalkthroughNotesVisibility(J("presentationNotesVisibility", ("visible", true))));
        Assert.Null(WalkthroughWebMessages.ReadPresentationNotesVisibility(J("walkthroughNotesVisibility", ("visible", true))));
    }

    // ---- presentationState fragments ----

    [Fact]
    public void PresentationStep_BothFields() =>
        Assert.Equal(new PresentationStepMessage(1, 4),
            WalkthroughWebMessages.ReadPresentationStep(J("presentationState", ("active", true), ("index", 0), ("step", 1), ("stepTotal", 4))));

    [Fact]
    public void PresentationStep_AbsentFields_ReturnNull()
    {
        Assert.Null(WalkthroughWebMessages.ReadPresentationStep(J("presentationState", ("active", true), ("index", 0))));
        Assert.Null(WalkthroughWebMessages.ReadPresentationStep(J("presentationState", ("step", 1))));
    }

    [Theory]
    [InlineData(-1, 4)]
    [InlineData(4, 4)]
    [InlineData(0, 0)]
    [InlineData(0, 201)]
    public void PresentationStep_OutOfRange_ReturnsNull(int step, int total) =>
        Assert.Null(WalkthroughWebMessages.ReadPresentationStep(J("presentationState", ("step", step), ("stepTotal", total))));

    [Fact]
    public void PresentationStep_WrongType_ReturnsNull() =>
        Assert.Null(WalkthroughWebMessages.ReadPresentationStep(J("walkthroughState", ("step", 0), ("stepTotal", 2))));

    // ---- string overloads ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void StringOverloads_Junk_ReturnNull(string? json)
    {
        Assert.Null(WalkthroughWebMessages.ReadState(json));
        Assert.Null(WalkthroughWebMessages.ReadExit(json));
        Assert.Null(WalkthroughWebMessages.ReadWalkthroughNotesVisibility(json));
        Assert.Null(WalkthroughWebMessages.ReadPresentationNotesVisibility(json));
        Assert.Null(WalkthroughWebMessages.ReadPresentationStep(json));
    }

    [Fact]
    public void StringOverloads_OversizedMessage_ReturnsNull()
    {
        var json = J("walkthroughExit", ("index", 1), ("pad", new string('x', WalkthroughWebMessages.MaxMessageLength)));
        Assert.Null(WalkthroughWebMessages.ReadExit(json));
        Assert.NotNull(WalkthroughWebMessages.ReadExit(P(json)));
    }

    [Fact]
    public void NullMessage_ReturnsNull()
    {
        Assert.Null(WalkthroughWebMessages.ReadState((WebMessage?)null));
        Assert.Null(WalkthroughWebMessages.ReadExit((WebMessage?)null));
        Assert.Null(WalkthroughWebMessages.ReadWalkthroughNotesVisibility((WebMessage?)null));
        Assert.Null(WalkthroughWebMessages.ReadPresentationNotesVisibility((WebMessage?)null));
        Assert.Null(WalkthroughWebMessages.ReadPresentationStep((WebMessage?)null));
    }
}
