using System.Text;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class AiStreamParsersTests
{
    private static List<string> ReadAll(string text, int chunkSize, bool skipComments = true)
    {
        var reader = new AiSseLineReader(skipComments);
        var bytes = Encoding.UTF8.GetBytes(text);
        var lines = new List<string>();
        for (var i = 0; i < bytes.Length; i += chunkSize)
        {
            lines.AddRange(reader.Feed(bytes.AsSpan(i, System.Math.Min(chunkSize, bytes.Length - i))));
        }
        lines.AddRange(reader.Complete());
        return lines;
    }

    private static (string Text, string? Finish, bool Done, AiStreamDecodeResult? Error) DecodeAll(IAiStreamDecoder decoder, string body, int chunkSize = 5)
    {
        var text = new StringBuilder();
        string? finish = null;
        var lines = ReadAll(body, chunkSize, !decoder.IsLineDelimitedJson);
        var results = lines.Select(decoder.Decode).ToList();
        results.Add(decoder.Complete());
        foreach (var r in results)
        {
            if (r.IsError) return (text.ToString(), finish, true, r);
            if (r.FinishReason != null) finish = r.FinishReason;
            text.Append(r.TextDelta);
            if (r.IsDone) return (text.ToString(), finish, true, null);
        }
        return (text.ToString(), finish, false, null);
    }

    // ---- AiSseLineReader ----

    [Theory]
    [InlineData("a\nb\nc", new[] { "a", "b", "c" })]
    [InlineData("a\r\nb\r\n", new[] { "a", "b" })]
    [InlineData("a\rb\r", new[] { "a", "b" })]
    [InlineData("a\n\nb\n", new[] { "a", "", "b" })]
    [InlineData("", new string[0])]
    public void Reader_SplitsAllLineEndings(string text, string[] expected)
    {
        Assert.Equal(expected, ReadAll(text, 1000));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public void Reader_CrLfSplitAcrossChunks_IsOneEnding(int chunkSize)
    {
        Assert.Equal(new[] { "data: x", "", "data: y", "" }, ReadAll("data: x\r\n\r\ndata: y\r\n\r\n", chunkSize));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Reader_Utf8SplitInsideCharacter_DecodesWhole(int chunkSize)
    {
        var text = "data: Grüße 👋 日本\n";
        Assert.Equal(new[] { "data: Grüße 👋 日本" }, ReadAll(text, chunkSize));
    }

    [Fact]
    public void Reader_SkipsCommentLines_InSseMode()
    {
        Assert.Equal(new[] { "data: 1", "" }, ReadAll(": keep-alive\ndata: 1\n\n", 4));
    }

    [Fact]
    public void Reader_KeepsColonLines_InNdjsonMode()
    {
        Assert.Equal(new[] { ":x", "{}" }, ReadAll(":x\n{}\n", 4, skipComments: false));
    }

    [Fact]
    public void Reader_StripsLeadingBom()
    {
        Assert.Equal(new[] { "data: a" }, ReadAll("﻿data: a\n", 2));
    }

    [Fact]
    public void Reader_DropsOverlongLines_AndCountsThem()
    {
        var reader = new AiSseLineReader();
        var longLine = new string('x', AiSseLineReader.MaxLineBytes + 10);
        var lines = reader.Feed(longLine + "\nok\n").ToList();
        Assert.Equal(new[] { "ok" }, lines);
        Assert.Equal(1, reader.OverlongLines);
    }

    [Fact]
    public void Reader_LineOfExactlyMax_IsKept()
    {
        var reader = new AiSseLineReader();
        var line = new string('y', AiSseLineReader.MaxLineBytes);
        Assert.Equal(new[] { line }, reader.Feed(line + "\n"));
        Assert.Equal(0, reader.OverlongLines);
    }

    [Fact]
    public void Reader_Complete_FlushesUnterminatedLine_Once()
    {
        var reader = new AiSseLineReader();
        Assert.Empty(reader.Feed("partial"));
        Assert.Equal(new[] { "partial" }, reader.Complete());
        Assert.Empty(reader.Complete());
    }

    [Fact]
    public void Reader_CountsTotalBytes()
    {
        var reader = new AiSseLineReader();
        reader.Feed("abc\n");
        reader.Feed("ü");
        Assert.Equal(6, reader.TotalBytes);
    }

    // ---- SseEventAssembler ----

    [Fact]
    public void Assembler_JoinsMultiLineData_AndKeepsEventName()
    {
        var a = new SseEventAssembler();
        Assert.Null(a.Feed("event: delta"));
        Assert.Null(a.Feed("data: one"));
        Assert.Null(a.Feed("data:two"));
        var ev = a.Feed("");
        Assert.NotNull(ev);
        Assert.Equal("delta", ev!.Value.Event);
        Assert.Equal("one\ntwo", ev.Value.Data);
    }

    [Fact]
    public void Assembler_BlankLineWithoutData_DispatchesNothing_AndResetsEvent()
    {
        var a = new SseEventAssembler();
        a.Feed("event: ping");
        Assert.Null(a.Feed(""));
        a.Feed("data: x");
        Assert.Null(a.Feed("")!.Value.Event);
    }

    [Fact]
    public void Assembler_IgnoresUnknownFields()
    {
        var a = new SseEventAssembler();
        a.Feed("id: 5");
        a.Feed("retry: 100");
        Assert.Null(a.Feed(""));
    }

    // ---- OpenAI ----

    private const string OpenAiBody =
        "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"}}]}\n\n" +
        "data: {\"choices\":[{\"delta\":{\"content\":\"flow\"}}]}\n\n" +
        "data: {\"choices\":[{\"delta\":{\"content\":\"chart TD\"}}]}\n\n" +
        "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
        "data: [DONE]\n\n" +
        "data: {\"choices\":[{\"delta\":{\"content\":\"IGNORED\"}}]}\n\n";

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(1000)]
    public void OpenAi_AssemblesDeltas_StopsAtDone(int chunk)
    {
        var (text, finish, done, error) = DecodeAll(new OpenAiStreamDecoder(), OpenAiBody, chunk);
        Assert.Null(error);
        Assert.True(done);
        Assert.Equal("flowchart TD", text);
        Assert.Equal("stop", finish);
    }

    [Fact]
    public void OpenAi_ErrorObject_Fails()
    {
        var (_, _, _, error) = DecodeAll(new OpenAiStreamDecoder(), "data: {\"error\":{\"message\":\"quota\",\"type\":\"insufficient_quota\"}}\n\n");
        Assert.NotNull(error);
        Assert.Equal(AiErrorKind.RateLimited, error!.Value.ErrorKind);
        Assert.Contains("quota", error.Value.Error);
    }

    [Fact]
    public void OpenAi_MalformedJson_IsIgnored_AndCounted()
    {
        var decoder = new OpenAiStreamDecoder();
        var (text, _, _, error) = DecodeAll(decoder, "data: {nope\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\ndata: [DONE]\n\n");
        Assert.Null(error);
        Assert.Equal("ok", text);
        Assert.Equal(1, decoder.IgnoredLines);
    }

    [Fact]
    public void OpenAi_ContentFilterWithoutText_IsContentFiltered()
    {
        var (_, _, _, error) = DecodeAll(new OpenAiStreamDecoder(), "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"content_filter\"}]}\n\ndata: [DONE]\n\n");
        Assert.Equal(AiErrorKind.ContentFiltered, error!.Value.ErrorKind);
    }

    [Fact]
    public void OpenAi_EndOfStreamWithoutDone_StillFinishes_AndFlushesLastEvent()
    {
        var (text, _, done, error) = DecodeAll(new OpenAiStreamDecoder(), "data: {\"choices\":[{\"delta\":{\"content\":\"a\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"b\"}}]}");
        Assert.Null(error);
        Assert.True(done);
        Assert.Equal("ab", text);
    }

    // ---- Anthropic ----

    private const string AnthropicBody =
        "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{}}\n\n" +
        "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":0}\n\n" +
        "event: ping\ndata: {\"type\":\"ping\"}\n\n" +
        "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"hmm\"}}\n\n" +
        "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"graph \"}}\n\n" +
        "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"LR\"}}\n\n" +
        "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}\n\n" +
        "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n";

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    [InlineData(4096)]
    public void Anthropic_TextDeltasOnly_StopReason_MessageStopEnds(int chunk)
    {
        var (text, finish, done, error) = DecodeAll(new AnthropicStreamDecoder(), AnthropicBody, chunk);
        Assert.Null(error);
        Assert.True(done);
        Assert.Equal("graph LR", text);
        Assert.Equal("end_turn", finish);
    }

    [Theory]
    [InlineData("overloaded_error", AiErrorKind.ServerError)]
    [InlineData("rate_limit_error", AiErrorKind.RateLimited)]
    [InlineData("invalid_request_error", AiErrorKind.BadResponse)]
    [InlineData("authentication_error", AiErrorKind.Unauthorized)]
    public void Anthropic_ErrorEvent_MapsKind(string type, AiErrorKind expected)
    {
        var body = "event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"" + type + "\",\"message\":\"Overloaded\"}}\n\n";
        var (_, _, _, error) = DecodeAll(new AnthropicStreamDecoder(), body);
        Assert.Equal(expected, error!.Value.ErrorKind);
        Assert.Contains("Overloaded", error.Value.Error);
    }

    [Fact]
    public void Anthropic_RefusalWithoutText_IsContentFiltered()
    {
        var body = "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"refusal\"}}\n\nevent: message_stop\ndata: {\"type\":\"message_stop\"}\n\n";
        Assert.Equal(AiErrorKind.ContentFiltered, DecodeAll(new AnthropicStreamDecoder(), body).Error!.Value.ErrorKind);
    }

    // ---- Gemini ----

    [Fact]
    public void Gemini_JoinsParts_SkipsThoughts_EndsAtEof()
    {
        var body =
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"thinking...\",\"thought\":true},{\"text\":\"pie\"}]}}]}\r\n\r\n" +
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"\\n  \\\"A\\\" : 1\"}]},\"finishReason\":\"STOP\"}]}\r\n\r\n";
        var (text, finish, done, error) = DecodeAll(new GeminiStreamDecoder(), body, 3);
        Assert.Null(error);
        Assert.True(done);
        Assert.Equal("pie\n  \"A\" : 1", text);
        Assert.Equal("STOP", finish);
    }

    [Theory]
    [InlineData("SAFETY")]
    [InlineData("RECITATION")]
    public void Gemini_FilteredFinish_IsContentFiltered(string reason)
    {
        var body = "data: {\"candidates\":[{\"finishReason\":\"" + reason + "\"}]}\n\n";
        Assert.Equal(AiErrorKind.ContentFiltered, DecodeAll(new GeminiStreamDecoder(), body).Error!.Value.ErrorKind);
    }

    [Fact]
    public void Gemini_PromptBlocked_And_ErrorObject()
    {
        Assert.Equal(AiErrorKind.ContentFiltered,
            DecodeAll(new GeminiStreamDecoder(), "data: {\"promptFeedback\":{\"blockReason\":\"OTHER\"}}\n\n").Error!.Value.ErrorKind);
        var error = DecodeAll(new GeminiStreamDecoder(), "data: {\"error\":{\"code\":429,\"message\":\"slow down\",\"status\":\"RESOURCE_EXHAUSTED\"}}\n\n").Error!.Value;
        Assert.Equal(AiErrorKind.RateLimited, error.ErrorKind);
    }

    // ---- Ollama ----

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(999)]
    public void Ollama_Ndjson_AssemblesUntilDone(int chunk)
    {
        var body =
            "{\"message\":{\"role\":\"assistant\",\"content\":\"state\"},\"done\":false}\n" +
            "{\"message\":{\"role\":\"assistant\",\"content\":\"Diagram\"},\"done\":false}\n" +
            "{\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\"}\n" +
            "{\"message\":{\"content\":\"IGNORED\"},\"done\":false}\n";
        var (text, finish, done, error) = DecodeAll(new OllamaStreamDecoder(), body, chunk);
        Assert.Null(error);
        Assert.True(done);
        Assert.Equal("stateDiagram", text);
        Assert.Equal("stop", finish);
    }

    [Fact]
    public void Ollama_ErrorLine_Fails_AndBadLinesAreIgnored()
    {
        var decoder = new OllamaStreamDecoder();
        var (_, _, _, error) = DecodeAll(decoder, "not json\n[1,2]\n{\"error\":\"model not found\"}\n");
        Assert.Equal(AiErrorKind.BadResponse, error!.Value.ErrorKind);
        Assert.Contains("model not found", error.Value.Error);
        Assert.Equal(2, decoder.IgnoredLines);
    }

    // ---- Fuzz ----

    [Property(MaxTest = 200)]
    public bool Fuzz_Reader_NeverThrows_OnRandomBytesAndSplits(byte[]? data, int seed)
    {
        var bytes = data ?? Array.Empty<byte>();
        var random = new Random(seed);
        var reader = new AiSseLineReader(random.Next(2) == 0);
        var i = 0;
        while (i < bytes.Length)
        {
            var n = System.Math.Min(bytes.Length - i, random.Next(1, 9));
            reader.Feed(bytes.AsSpan(i, n));
            i += n;
        }
        reader.Complete();
        return true;
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_Decoders_NeverThrow(string[]? lines)
    {
        var decoders = new IAiStreamDecoder[] { new OpenAiStreamDecoder(), new AnthropicStreamDecoder(), new GeminiStreamDecoder(), new OllamaStreamDecoder() };
        foreach (var decoder in decoders)
        {
            foreach (var line in lines ?? Array.Empty<string>())
            {
                decoder.Decode(line ?? string.Empty);
                decoder.Decode("data: " + (line ?? string.Empty));
                decoder.Decode(string.Empty);
            }
            decoder.Complete();
        }
        return true;
    }

    [Property(MaxTest = 100)]
    public bool Property_SplitPoints_DoNotChangeLines(int seed)
    {
        var random = new Random(seed);
        var alphabet = new[] { "a", "ü", "👋", "日", ":", " ", "{", "\"", "\n", "\r\n", "\r" };
        var builder = new StringBuilder();
        var length = random.Next(0, 60);
        for (var k = 0; k < length; k++) builder.Append(alphabet[random.Next(alphabet.Length)]);
        var text = builder.ToString();
        var whole = ReadAll(text, 1_000_000);
        var split = ReadAll(text, random.Next(1, 5));
        return whole.SequenceEqual(split);
    }

    [Property(MaxTest = 100)]
    public bool Property_OpenAiDecoder_RoundTripsArbitraryDeltas(int seed)
    {
        var random = new Random(seed);
        var parts = Enumerable.Range(0, random.Next(1, 8))
            .Select(_ => string.Concat(Enumerable.Range(0, random.Next(0, 6)).Select(_ => new[] { "a", "b", "\n", "\"", "\\", "ü", "👋" }[random.Next(7)])))
            .ToList();
        var body = new StringBuilder();
        foreach (var part in parts)
        {
            body.Append("data: {\"choices\":[{\"delta\":{\"content\":").Append(System.Text.Json.JsonSerializer.Serialize(part)).Append("}}]}\n\n");
        }
        body.Append("data: [DONE]\n\n");
        var (text, _, done, error) = DecodeAll(new OpenAiStreamDecoder(), body.ToString(), random.Next(1, 12));
        return error == null && done && text == string.Concat(parts);
    }
}
