using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Comments JSON (<c>{"schema":1,"snapshotId","title","comments":[…]}</c>) shared by the viewer's
/// Export/Import and the export dialog's seed import: schema, caps, validation, merge-by-id, renumbering.
/// </summary>
public class SnapshotCommentsJsonTests
{
    private readonly CommentableHtmlSnapshotService _svc = new();
    private static readonly DateTimeOffset T0 = new(2026, 12, 31, 9, 0, 0, TimeSpan.Zero);

    // Exactly what the viewer's exportComments() writes (JSON.stringify(doc, null, 2), toISOString dates).
    private const string ViewerExport = """
        {
          "schema": 1,
          "snapshotId": "0123456789abcdef",
          "title": "Architecture review",
          "comments": [
            {
              "id": "9f86d081884c7d65",
              "number": 1,
              "x": 0.2,
              "y": 0.30035,
              "author": "Dana",
              "text": "<img src=x onerror=alert(1)> note",
              "createdUtc": "2026-12-31T09:15:02.123Z",
              "updatedUtc": "2026-12-31T09:16:00.000Z",
              "resolved": false,
              "resolvedUtc": null
            },
            {
              "id": "2c26b46b68ffc68f",
              "number": 2,
              "x": 0.8,
              "y": 0.7,
              "author": "",
              "text": "Second",
              "createdUtc": "2026-12-31T09:20:00.000Z",
              "updatedUtc": "2026-12-31T09:21:00.000Z",
              "resolved": true,
              "resolvedUtc": "2026-12-31T09:21:00.000Z"
            }
          ]
        }
        """;

    private static string Wrap(params JsonObject[] comments)
    {
        var arr = new JsonArray();
        foreach (var c in comments) arr.Add(c);
        return new JsonObject { ["schema"] = 1, ["snapshotId"] = "0123456789abcdef", ["title"] = "t", ["comments"] = arr }.ToJsonString();
    }

    private static JsonObject C(string id = "comment-1", int number = 1, string text = "hello", string? updated = null) => new()
    {
        ["id"] = id,
        ["number"] = number,
        ["x"] = 0.5,
        ["y"] = 0.5,
        ["author"] = "Dana",
        ["text"] = text,
        ["createdUtc"] = "2026-12-31T09:00:00.000Z",
        ["updatedUtc"] = updated ?? "2026-12-31T09:00:00.000Z",
        ["resolved"] = false,
        ["resolvedUtc"] = null,
    };

    [Fact]
    public void ViewerExport_Parses()
    {
        Assert.True(_svc.TryParseCommentsJson(ViewerExport, out var comments, out var error), error);
        Assert.Null(error);
        Assert.Equal(2, comments.Count);
        var first = comments[0];
        Assert.Equal(("9f86d081884c7d65", 1, 0.2, 0.30035, "Dana"), (first.Id, first.Number, first.X, first.Y, first.Author));
        Assert.Equal("<img src=x onerror=alert(1)> note", first.Text);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 9, 15, 2, 123, TimeSpan.Zero), first.CreatedUtc);
        Assert.False(first.Resolved);
        Assert.True(comments[1].Resolved);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 9, 21, 0, TimeSpan.Zero), comments[1].ResolvedUtc);
    }

    [Fact]
    public void BuildCommentsJson_RoundTrips()
    {
        var input = new[]
        {
            new SnapshotComment("abcdefgh", 1, 0.1, 0.9, "Lee", "One", T0, T0.AddMinutes(1), false, null),
            new SnapshotComment("ABCD-1234", 2, 1, 0, "", "Two\nlines", T0, T0.AddMinutes(2), true, T0.AddMinutes(2)),
        };
        var json = CommentableHtmlSnapshotService.BuildCommentsJson("0123456789abcdef", "Title", input);
        Assert.True(_svc.TryParseCommentsJson(json, out var parsed, out _));
        Assert.Equal(input, parsed);
        var root = JsonDocument.Parse(json).RootElement;
        Assert.Equal(new[] { "schema", "snapshotId", "title", "comments" }, root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("2026-12-31T09:01:00.000Z", root.GetProperty("comments")[0].GetProperty("updatedUtc").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("comments")[0].GetProperty("resolvedUtc").ValueKind);
    }

    [Theory]
    [InlineData("{\"comments\":[]}")]
    [InlineData("{\"schema\":2,\"comments\":[]}")]
    [InlineData("{\"schema\":\"1\",\"comments\":[]}")]
    public void WrongOrMissingSchema_IsRejected(string json)
    {
        Assert.False(_svc.TryParseCommentsJson(json, out var comments, out var error));
        Assert.Empty(comments);
        Assert.Equal("Unsupported comments schema.", error);
    }

    [Theory]
    [InlineData("", "The file is empty.")]
    [InlineData("   ", "The file is empty.")]
    [InlineData("{not json", "The file isn't valid JSON.")]
    [InlineData("[1,2]", "The file isn't a comments export.")]
    [InlineData("{\"schema\":1}", "The file has no comments list.")]
    [InlineData("{\"schema\":1,\"comments\":{}}", "The file has no comments list.")]
    public void MalformedFiles_AreRejectedWithFriendlyErrors(string json, string expected)
    {
        Assert.False(_svc.TryParseCommentsJson(json, out _, out var error));
        Assert.Equal(expected, error);
    }

    [Fact]
    public void EmptyCommentsList_IsValid()
    {
        Assert.True(_svc.TryParseCommentsJson("{\"schema\":1,\"comments\":[]}", out var comments, out _));
        Assert.Empty(comments);
    }

    [Fact]
    public void CountCap_2000()
    {
        var ok = Wrap(Enumerable.Range(1, 2_000).Select(i => C($"id-{i:D6}", i)).ToArray());
        Assert.True(_svc.TryParseCommentsJson(ok, out var comments, out _));
        Assert.Equal(2_000, comments.Count);
        var tooMany = Wrap(Enumerable.Range(1, 2_001).Select(i => C($"id-{i:D6}", i)).ToArray());
        Assert.False(_svc.TryParseCommentsJson(tooMany, out _, out var error));
        Assert.Contains("2,000", error);
    }

    [Theory]
    [InlineData("id", "\"short\"", "has an invalid id")]
    [InlineData("id", "\"bad id with spaces\"", "has an invalid id")]
    [InlineData("id", "\"0123456789012345678901234567890123\"", "has an invalid id")]
    [InlineData("number", "0", "has an invalid number")]
    [InlineData("number", "1.5", "has an invalid number")]
    [InlineData("x", "\"0.5\"", "has invalid coordinates")]
    [InlineData("text", "\"   \"", "has invalid text")]
    [InlineData("author", "42", "has an invalid author")]
    [InlineData("createdUtc", "\"yesterday\"", "has an invalid createdUtc")]
    [InlineData("updatedUtc", "17", "has an invalid updatedUtc")]
    [InlineData("resolved", "\"yes\"", "has an invalid resolved flag")]
    [InlineData("resolvedUtc", "\"not a date\"", "has an invalid resolvedUtc")]
    public void InvalidComment_RejectsTheFile_NamingTheEntry(string field, string rawValue, string reason)
    {
        var second = C("comment-2", 2);
        second[field] = JsonNode.Parse(rawValue);
        Assert.False(_svc.TryParseCommentsJson(Wrap(C(), second), out var comments, out var error));
        Assert.Empty(comments);
        Assert.Equal($"Comment 2 {reason}.", error);
    }

    [Fact]
    public void TextAndAuthorLengthCaps()
    {
        Assert.True(_svc.TryParseCommentsJson(Wrap(C(text: new string('t', 4_000))), out _, out _));
        Assert.False(_svc.TryParseCommentsJson(Wrap(C(text: new string('t', 4_001))), out _, out var e1));
        Assert.Equal("Comment 1 has invalid text.", e1);
        var longAuthor = C();
        longAuthor["author"] = new string('a', 81);
        Assert.False(_svc.TryParseCommentsJson(Wrap(longAuthor), out _, out var e2));
        Assert.Equal("Comment 1 has an invalid author.", e2);
    }

    [Fact]
    public void Coordinates_AreClampedToUnitSquare()
    {
        var c = C();
        c["x"] = -3;
        c["y"] = 1.5;
        Assert.True(_svc.TryParseCommentsJson(Wrap(c), out var comments, out _));
        Assert.Equal((0d, 1d), (comments[0].X, comments[0].Y));
    }

    [Fact]
    public void DuplicateIds_NewerUpdatedUtcWins()
    {
        var older = C("same-id-1", 1, "old", "2026-12-31T09:00:00.000Z");
        var newer = C("same-id-1", 5, "new", "2026-12-31T10:00:00.000Z");
        var stale = C("same-id-1", 7, "stale", "2026-12-31T08:00:00.000Z");
        Assert.True(_svc.TryParseCommentsJson(Wrap(older, newer, stale), out var comments, out _));
        var only = Assert.Single(comments);
        Assert.Equal("new", only.Text);
    }

    [Fact]
    public void DuplicateNumbers_AreRenumberedAfterTheHighest()
    {
        Assert.True(_svc.TryParseCommentsJson(Wrap(C("aaaaaaaa", 1), C("bbbbbbbb", 3), C("cccccccc", 1), C("dddddddd", 3)), out var comments, out _));
        Assert.Equal(new[] { 1, 3, 4, 5 }, comments.Select(c => c.Number).ToArray());
        Assert.Equal(new[] { "aaaaaaaa", "bbbbbbbb", "cccccccc", "dddddddd" }, comments.Select(c => c.Id).ToArray());
    }

    [Fact]
    public void OptionalFields_GetDefaults_AndUnknownFieldsAreIgnored()
    {
        var json = "{\"schema\":1,\"extra\":{\"deep\":true},\"comments\":[{\"id\":\"minimal-1\",\"number\":1,\"x\":0.1,\"y\":0.2,\"text\":\"t\",\"createdUtc\":\"2026-12-31T09:00:00Z\",\"color\":\"red\"}]}";
        Assert.True(_svc.TryParseCommentsJson(json, out var comments, out var error), error);
        var c = Assert.Single(comments);
        Assert.Equal(string.Empty, c.Author);
        Assert.Equal(c.CreatedUtc, c.UpdatedUtc);
        Assert.False(c.Resolved);
        Assert.Null(c.ResolvedUtc);
    }

    [Fact]
    public void ResolvedUtc_IsDropped_WhenNotResolved()
    {
        var c = C();
        c["resolvedUtc"] = "2026-12-31T09:30:00.000Z";
        Assert.True(_svc.TryParseCommentsJson(Wrap(c), out var comments, out _));
        Assert.Null(comments[0].ResolvedUtc);
    }

    [Fact]
    public void OffsetDates_AreNormalizedToUtc()
    {
        var c = C();
        c["createdUtc"] = "2027-01-01T01:00:00+02:00";
        c["updatedUtc"] = null;
        Assert.True(_svc.TryParseCommentsJson(Wrap(c), out var comments, out _));
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero), comments[0].CreatedUtc);
        Assert.Equal(TimeSpan.Zero, comments[0].CreatedUtc.Offset);
        Assert.Equal(comments[0].CreatedUtc, comments[0].UpdatedUtc);
    }

    [Fact]
    public void OversizedFile_IsRejected_WithoutParsing()
    {
        var huge = "{\"schema\":1,\"comments\":[],\"pad\":\"" + new string('p', CommentableHtmlSnapshotService.MaxCommentsJsonChars) + "\"}";
        Assert.False(_svc.TryParseCommentsJson(huge, out _, out var error));
        Assert.Equal("The file is too large.", error);
    }

    [Fact]
    public void DeeplyNestedJson_DoesNotThrow()
    {
        var deep = "{\"schema\":1,\"comments\":[],\"x\":" + string.Concat(Enumerable.Repeat("[", 200)) + string.Concat(Enumerable.Repeat("]", 200)) + "}";
        Assert.False(_svc.TryParseCommentsJson(deep, out _, out var error));
        Assert.Equal("The file isn't valid JSON.", error);
    }
}
