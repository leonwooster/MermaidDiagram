using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.7 page→host messages (§5.3, §3.3.3): the type constants, <see cref="WorkspaceWebMessages"/>
/// (navigate link, AI fix, Mermaid validation) and <see cref="ExtendedCanvasWebMessages"/> (15
/// sequence / ER / class canvas messages and the extended canvasPreferences fields).
/// </summary>
public class WebMessageParserV170Tests
{
    private static WebMessage Msg(string json)
    {
        Assert.True(WebMessageParser.TryParse(json, out var message));
        return message!;
    }

    private static WebMessage Msg(string type, string fields) => Msg("{\"type\":\"" + type + "\"" + (fields.Length > 0 ? "," + fields : "") + "}");

    private static string Long(int length, char c = 'a') => new(c, length);

    private const string Head = "\"docId\":\"doc-1\",\"diagramIndex\":0";

    #region Constants

    [Fact]
    public void Constants_MatchPageContract()
    {
        Assert.Equal("workspaceNavigateLink", WebMessageTypes.WorkspaceNavigateLink);
        Assert.Equal("aiFixRequest", WebMessageTypes.AiFixRequest);
        Assert.Equal("mermaidValidation", WebMessageTypes.MermaidValidation);
    }

    [Theory]
    [InlineData(WebMessageTypes.CanvasSeqAddParticipant, "canvasSeqAddParticipant")]
    [InlineData(WebMessageTypes.CanvasSeqAddMessage, "canvasSeqAddMessage")]
    [InlineData(WebMessageTypes.CanvasSeqEditMessage, "canvasSeqEditMessage")]
    [InlineData(WebMessageTypes.CanvasSeqDeleteParticipant, "canvasSeqDeleteParticipant")]
    [InlineData(WebMessageTypes.CanvasSeqDeleteMessage, "canvasSeqDeleteMessage")]
    [InlineData(WebMessageTypes.CanvasErAddEntity, "canvasErAddEntity")]
    [InlineData(WebMessageTypes.CanvasErAddAttribute, "canvasErAddAttribute")]
    [InlineData(WebMessageTypes.CanvasErConnect, "canvasErConnect")]
    [InlineData(WebMessageTypes.CanvasErDeleteEntity, "canvasErDeleteEntity")]
    [InlineData(WebMessageTypes.CanvasErDeleteRelationship, "canvasErDeleteRelationship")]
    [InlineData(WebMessageTypes.CanvasClassAdd, "canvasClassAdd")]
    [InlineData(WebMessageTypes.CanvasClassAddMember, "canvasClassAddMember")]
    [InlineData(WebMessageTypes.CanvasClassConnect, "canvasClassConnect")]
    [InlineData(WebMessageTypes.CanvasClassDelete, "canvasClassDelete")]
    [InlineData(WebMessageTypes.CanvasClassDeleteRelationship, "canvasClassDeleteRelationship")]
    public void CanvasConstants_MatchPageContract(string constant, string expected)
    {
        Assert.Equal(expected, constant);
        Assert.Equal(expected, Msg(expected, Head).Type); // TryParse accepts the type
    }

    [Fact]
    public void SequenceArrows_Whitelist()
    {
        Assert.Equal(new[] { "->>", "-->>", "->", "-->", "-x", "--x" }, ExtendedCanvasWebMessages.AllowedSequenceArrows);
    }

    #endregion

    #region workspaceNavigateLink

    [Fact]
    public void NavigateLink_HappyPath()
    {
        var m = WorkspaceWebMessages.ReadNavigateLink(Msg("workspaceNavigateLink", "\"docId\":\"d\",\"href\":\"docs/a.md#x\",\"source\":\"mermaid\",\"diagramIndex\":2,\"nodeId\":\"A\""));
        Assert.NotNull(m);
        Assert.Equal("d", m!.DocId);
        Assert.Equal("docs/a.md#x", m.Href);
        Assert.Equal("mermaid", m.Source);
        Assert.Equal(2, m.DiagramIndex);
        Assert.Equal("A", m.NodeId);
    }

    [Theory]
    [InlineData("\"source\":\"markdown\"", "markdown")]
    [InlineData("\"source\":\"window.open\"", "window.open")]
    [InlineData("\"source\":\"MERMAID\"", "mermaid")]
    [InlineData("\"source\":\"evil\"", "markdown")]
    [InlineData("\"source\":5", "markdown")]
    [InlineData("\"other\":1", "markdown")]
    public void NavigateLink_SourceWhitelist(string field, string expected)
    {
        var m = WorkspaceWebMessages.ReadNavigateLink(Msg("workspaceNavigateLink", "\"docId\":\"d\",\"href\":\"a.md\"," + field));
        Assert.Equal(expected, m!.Source);
    }

    [Theory]
    [InlineData("\"href\":\"a.md\"")]
    [InlineData("\"docId\":\"d\"")]
    [InlineData("\"docId\":\"d\",\"href\":\"\"")]
    [InlineData("\"docId\":\"d\",\"href\":\"   \"")]
    [InlineData("\"docId\":\"d\",\"href\":{}")]
    [InlineData("\"docId\":\"\",\"href\":\"a.md\"")]
    public void NavigateLink_MissingRequired_IsNull(string fields)
    {
        Assert.Null(WorkspaceWebMessages.ReadNavigateLink(Msg("workspaceNavigateLink", fields)));
    }

    [Fact]
    public void NavigateLink_HrefOver2048_IsRejectedNotCut()
    {
        Assert.Null(WorkspaceWebMessages.ReadNavigateLink(Msg("workspaceNavigateLink", "\"docId\":\"d\",\"href\":\"" + Long(2049) + "\"")));
        Assert.Equal(2048, WorkspaceWebMessages.ReadNavigateLink(Msg("workspaceNavigateLink", "\"docId\":\"d\",\"href\":\"" + Long(2048) + "\""))!.Href.Length);
    }

    [Fact]
    public void NavigateLink_OptionalFields_Lenient()
    {
        var m = WorkspaceWebMessages.ReadNavigateLink(Msg("workspaceNavigateLink",
            "\"docId\":\"" + Long(300) + "\",\"href\":\"#top\",\"diagramIndex\":-1,\"nodeId\":\"" + Long(250, 'n') + "\""));
        Assert.Equal(200, m!.DocId.Length);
        Assert.Null(m.DiagramIndex);
        Assert.Equal(200, m.NodeId!.Length);

        var s = WorkspaceWebMessages.ReadNavigateLink(Msg("workspaceNavigateLink", "\"docId\":\"d\",\"href\":\"x\",\"diagramIndex\":\"3\",\"nodeId\":null"));
        Assert.Equal(3, s!.DiagramIndex);
        Assert.Null(s.NodeId);
    }

    [Fact]
    public void NavigateLink_WrongType_IsNull()
    {
        Assert.Null(WorkspaceWebMessages.ReadNavigateLink(Msg("aiFixRequest", "\"docId\":\"d\",\"href\":\"a.md\"")));
        Assert.Null(WorkspaceWebMessages.ReadNavigateLink(null));
    }

    #endregion

    #region aiFixRequest

    [Fact]
    public void AiFix_HappyPath()
    {
        var m = WorkspaceWebMessages.ReadAiFixRequest(Msg("aiFixRequest", Head.Replace("0", "1") + ",\"error\":\"Parse error on line 2\",\"line\":2,\"column\":5,\"docLine\":14,\"fenceLine\":12"));
        Assert.Equal("doc-1", m!.DocId);
        Assert.Equal(1, m.DiagramIndex);
        Assert.Equal("Parse error on line 2", m.Error);
        Assert.Equal(2, m.Line);
        Assert.Equal(5, m.Column);
        Assert.Equal(14, m.DocLine);
        Assert.Equal(12, m.FenceLine);
    }

    [Fact]
    public void AiFix_OptionalLinesMissing_Defaults()
    {
        var m = WorkspaceWebMessages.ReadAiFixRequest(Msg("aiFixRequest", Head + ",\"error\":\"bad\""));
        Assert.Null(m!.Line);
        Assert.Null(m.Column);
        Assert.Equal(0, m.DocLine);
        Assert.Equal(0, m.FenceLine);
    }

    [Theory]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":0")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":0,\"error\":\"  \"")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":-1,\"error\":\"x\"")]
    [InlineData("\"docId\":\"d\",\"error\":\"x\"")]
    [InlineData("\"diagramIndex\":0,\"error\":\"x\"")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":0,\"error\":\"x\",\"docLine\":-3")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":0,\"error\":\"x\",\"fenceLine\":\"abc\"")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":\"zero\",\"error\":\"x\"")]
    public void AiFix_Invalid_IsNull(string fields)
    {
        Assert.Null(WorkspaceWebMessages.ReadAiFixRequest(Msg("aiFixRequest", fields)));
    }

    [Fact]
    public void AiFix_ErrorCutTo2000_NumbersAsStrings_BadLineIgnored()
    {
        var m = WorkspaceWebMessages.ReadAiFixRequest(Msg("aiFixRequest",
            "\"docId\":\"d\",\"diagramIndex\":\"2\",\"error\":\"" + Long(3000) + "\",\"line\":0,\"column\":\"x\",\"docLine\":\"7\""));
        Assert.Equal(2000, m!.Error.Length);
        Assert.Equal(2, m.DiagramIndex);
        Assert.Null(m.Line);
        Assert.Null(m.Column);
        Assert.Equal(7, m.DocLine);
    }

    #endregion

    #region mermaidValidation

    [Theory]
    [InlineData("\"requestId\":\"abc-123\",\"ok\":true", true, null)]
    [InlineData("\"requestId\":\"r1\",\"ok\":false,\"error\":\"Parse error\"", false, "Parse error")]
    [InlineData("\"requestId\":\"r1\",\"ok\":\"true\"", true, null)]
    [InlineData("\"requestId\":\"r1\",\"ok\":true,\"error\":\"  \"", true, null)]
    public void Validation_HappyPath(string fields, bool ok, string? error)
    {
        var m = WorkspaceWebMessages.ReadMermaidValidation(Msg("mermaidValidation", fields));
        Assert.NotNull(m);
        Assert.Equal(ok, m!.Ok);
        Assert.Equal(error, m.Error);
    }

    [Theory]
    [InlineData("\"ok\":true")]
    [InlineData("\"requestId\":\"r1\"")]
    [InlineData("\"requestId\":\"r1\",\"ok\":\"yes\"")]
    [InlineData("\"requestId\":\"r1\",\"ok\":1")]
    [InlineData("\"requestId\":\"r 1\",\"ok\":true")]
    [InlineData("\"requestId\":\"r_1\",\"ok\":true")]
    [InlineData("\"requestId\":\"<script>\",\"ok\":true")]
    [InlineData("\"requestId\":\"\",\"ok\":true")]
    public void Validation_Invalid_IsNull(string fields)
    {
        Assert.Null(WorkspaceWebMessages.ReadMermaidValidation(Msg("mermaidValidation", fields)));
    }

    [Fact]
    public void Validation_RequestIdOver64_Rejected_ErrorCut()
    {
        Assert.Null(WorkspaceWebMessages.ReadMermaidValidation(Msg("mermaidValidation", "\"requestId\":\"" + Long(65) + "\",\"ok\":true")));
        var m = WorkspaceWebMessages.ReadMermaidValidation(Msg("mermaidValidation", "\"requestId\":\"" + Long(64) + "\",\"ok\":false,\"error\":\"" + Long(2500) + "\""));
        Assert.Equal(2000, m!.Error!.Length);
    }

    #endregion

    #region Sequence

    [Theory]
    [InlineData("participant", SequenceParticipantKind.Participant)]
    [InlineData("actor", SequenceParticipantKind.Actor)]
    [InlineData("Actor", SequenceParticipantKind.Actor)]
    public void SeqAddParticipant_HappyPath(string kind, SequenceParticipantKind expected)
    {
        var m = ExtendedCanvasWebMessages.ReadSeqAddParticipant(Msg("canvasSeqAddParticipant", Head + ",\"id\":\" Alice \",\"alias\":\"A\",\"kind\":\"" + kind + "\""));
        Assert.Equal("doc-1", m!.DocId);
        Assert.Equal(0, m.DiagramIndex);
        Assert.Equal("Alice", m.Id);
        Assert.Equal("A", m.Alias);
        Assert.Equal(expected, m.Kind);
    }

    [Theory]
    [InlineData(",\"id\":\"A\",\"kind\":\"boundary\"")]
    [InlineData(",\"id\":\"A\"")]
    [InlineData(",\"kind\":\"actor\"")]
    [InlineData(",\"id\":\"  \",\"kind\":\"actor\"")]
    [InlineData(",\"id\":{},\"kind\":\"actor\"")]
    public void SeqAddParticipant_Invalid_IsNull(string fields)
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqAddParticipant(Msg("canvasSeqAddParticipant", Head + fields)));
    }

    [Fact]
    public void SeqAddParticipant_IdOver64_Rejected_AliasCut()
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqAddParticipant(Msg("canvasSeqAddParticipant", Head + ",\"id\":\"" + Long(65) + "\",\"kind\":\"actor\"")));
        var m = ExtendedCanvasWebMessages.ReadSeqAddParticipant(Msg("canvasSeqAddParticipant", Head + ",\"id\":\"" + Long(64) + "\",\"alias\":\"" + Long(300) + "\",\"kind\":\"actor\""));
        Assert.Equal(64, m!.Id.Length);
        Assert.Equal(200, m.Alias!.Length);
        var noAlias = ExtendedCanvasWebMessages.ReadSeqAddParticipant(Msg("canvasSeqAddParticipant", Head + ",\"id\":\"A\",\"alias\":\"  \",\"kind\":\"participant\""));
        Assert.Null(noAlias!.Alias);
    }

    [Theory]
    [InlineData("->>")]
    [InlineData("-->>")]
    [InlineData("->")]
    [InlineData("-->")]
    [InlineData("-x")]
    [InlineData("--x")]
    public void SeqAddMessage_EveryArrow(string arrow)
    {
        var m = ExtendedCanvasWebMessages.ReadSeqAddMessage(Msg("canvasSeqAddMessage", Head + ",\"fromId\":\"A\",\"toId\":\"B\",\"arrow\":\"" + arrow + "\",\"label\":\"Hi\""));
        Assert.Equal(arrow, m!.Arrow);
        Assert.Equal("A", m.FromId);
        Assert.Equal("B", m.ToId);
        Assert.Equal("Hi", m.Label);
    }

    [Theory]
    [InlineData("<<->>")]
    [InlineData("-)")]
    [InlineData("=>")]
    [InlineData("--X")]
    [InlineData("")]
    public void SeqAddMessage_UnknownArrow_IsNull(string arrow)
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqAddMessage(Msg("canvasSeqAddMessage", Head + ",\"fromId\":\"A\",\"toId\":\"B\",\"arrow\":\"" + arrow + "\"")));
    }

    [Fact]
    public void SeqAddMessage_CapsAndOptionalLabel()
    {
        var m = ExtendedCanvasWebMessages.ReadSeqAddMessage(Msg("canvasSeqAddMessage",
            Head + ",\"fromId\":\"" + Long(250) + "\",\"toId\":42,\"arrow\":\"->>\",\"label\":\"" + Long(600) + "\""));
        Assert.Equal(200, m!.FromId.Length);
        Assert.Equal("42", m.ToId);
        Assert.Equal(500, m.Label!.Length);
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqAddMessage(Msg("canvasSeqAddMessage", Head + ",\"fromId\":\"A\",\"toId\":\"B\",\"arrow\":\"->\""))!.Label);
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqAddMessage(Msg("canvasSeqAddMessage", Head + ",\"toId\":\"B\",\"arrow\":\"->\"")));
    }

    [Theory]
    [InlineData("\"messageIndex\":3,\"label\":\"New\"", 3, "New")]
    [InlineData("\"messageIndex\":\"7\",\"label\":\"\"", 7, "")]
    [InlineData("\"messageIndex\":100000,\"label\":\"x\"", 100000, "x")]
    [InlineData("\"messageIndex\":0,\"label\":12", 0, "12")]
    public void SeqEditMessage_HappyPath(string fields, int index, string label)
    {
        var m = ExtendedCanvasWebMessages.ReadSeqEditMessage(Msg("canvasSeqEditMessage", Head + "," + fields));
        Assert.Equal(index, m!.MessageIndex);
        Assert.Equal(label, m.Label);
    }

    [Theory]
    [InlineData("\"messageIndex\":100001,\"label\":\"x\"")]
    [InlineData("\"messageIndex\":-1,\"label\":\"x\"")]
    [InlineData("\"label\":\"x\"")]
    [InlineData("\"messageIndex\":1")]
    [InlineData("\"messageIndex\":1,\"label\":[]")]
    [InlineData("\"messageIndex\":\"one\",\"label\":\"x\"")]
    public void SeqEditMessage_Invalid_IsNull(string fields)
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqEditMessage(Msg("canvasSeqEditMessage", Head + "," + fields)));
    }

    [Fact]
    public void SeqEditMessage_LabelCut()
    {
        Assert.Equal(500, ExtendedCanvasWebMessages.ReadSeqEditMessage(Msg("canvasSeqEditMessage", Head + ",\"messageIndex\":1,\"label\":\"" + Long(800) + "\""))!.Label.Length);
    }

    [Fact]
    public void SeqDeleteParticipant_AndMessage()
    {
        Assert.Equal("Bob", ExtendedCanvasWebMessages.ReadSeqDeleteParticipant(Msg("canvasSeqDeleteParticipant", Head + ",\"id\":\"Bob\""))!.Id);
        Assert.Equal(200, ExtendedCanvasWebMessages.ReadSeqDeleteParticipant(Msg("canvasSeqDeleteParticipant", Head + ",\"id\":\"" + Long(400) + "\""))!.Id.Length);
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqDeleteParticipant(Msg("canvasSeqDeleteParticipant", Head)));

        Assert.Equal(4, ExtendedCanvasWebMessages.ReadSeqDeleteMessage(Msg("canvasSeqDeleteMessage", Head + ",\"messageIndex\":4"))!.MessageIndex);
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqDeleteMessage(Msg("canvasSeqDeleteMessage", Head + ",\"messageIndex\":200000")));
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqDeleteMessage(Msg("canvasSeqDeleteMessage", Head)));
    }

    #endregion

    #region Common header

    [Theory]
    [InlineData("\"diagramIndex\":0")]
    [InlineData("\"docId\":\"d\"")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":-1")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":\"x\"")]
    [InlineData("\"docId\":\"  \",\"diagramIndex\":0")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":true")]
    public void CanvasHeader_Invalid_IsNull(string head)
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadErAddEntity(Msg("canvasErAddEntity", head + ",\"name\":\"CUSTOMER\"")));
        Assert.Null(ExtendedCanvasWebMessages.ReadClassDelete(Msg("canvasClassDelete", head + ",\"name\":\"A\"")));
    }

    [Fact]
    public void CanvasHeader_DocIdCut_IndexAsString()
    {
        var m = ExtendedCanvasWebMessages.ReadErAddEntity(Msg("canvasErAddEntity", "\"docId\":\"" + Long(300) + "\",\"diagramIndex\":\"3\",\"name\":\"X\""));
        Assert.Equal(200, m!.DocId.Length);
        Assert.Equal(3, m.DiagramIndex);
    }

    [Fact]
    public void Readers_IgnoreOtherTypes()
    {
        var other = Msg("canvasAddNode", Head + ",\"name\":\"X\",\"id\":\"A\",\"kind\":\"actor\"");
        Assert.Null(ExtendedCanvasWebMessages.ReadErAddEntity(other));
        Assert.Null(ExtendedCanvasWebMessages.ReadSeqAddParticipant(other));
        Assert.Null(ExtendedCanvasWebMessages.ReadClassAdd(other));
        Assert.Null(ExtendedCanvasWebMessages.ReadPreferences(other));
        Assert.Null(ExtendedCanvasWebMessages.ReadClassAdd(null));
    }

    #endregion

    #region ER

    [Fact]
    public void ErAddEntity_HappyPath_AndNameCap()
    {
        Assert.Equal("CUSTOMER", ExtendedCanvasWebMessages.ReadErAddEntity(Msg("canvasErAddEntity", Head + ",\"name\":\" CUSTOMER \""))!.Name);
        Assert.Null(ExtendedCanvasWebMessages.ReadErAddEntity(Msg("canvasErAddEntity", Head + ",\"name\":\"" + Long(65) + "\"")));
        Assert.NotNull(ExtendedCanvasWebMessages.ReadErAddEntity(Msg("canvasErAddEntity", Head + ",\"name\":\"" + Long(64) + "\"")));
        Assert.Null(ExtendedCanvasWebMessages.ReadErAddEntity(Msg("canvasErAddEntity", Head)));
    }

    [Fact]
    public void ErAddAttribute_HappyPath()
    {
        var m = ExtendedCanvasWebMessages.ReadErAddAttribute(Msg("canvasErAddAttribute",
            Head + ",\"entity\":\"CUSTOMER\",\"dataType\":\"string\",\"name\":\"email\",\"keyType\":\"UK\",\"comment\":\"login\""));
        Assert.Equal("CUSTOMER", m!.Entity);
        Assert.Equal("string", m.DataType);
        Assert.Equal("email", m.Name);
        Assert.Equal("UK", m.KeyType);
        Assert.Equal("login", m.Comment);
    }

    [Theory]
    [InlineData(",\"dataType\":\"string\",\"name\":\"email\"")]
    [InlineData(",\"entity\":\"C\",\"name\":\"email\"")]
    [InlineData(",\"entity\":\"C\",\"dataType\":\"string\"")]
    [InlineData(",\"entity\":\"C\",\"dataType\":\"string\",\"name\":\"email\",\"keyType\":\"PK, FK, UK, EXTRA\"")]
    [InlineData(",\"entity\":\"C\",\"dataType\":\"string\",\"name\":\"email\",\"keyType\":[]")]
    public void ErAddAttribute_Invalid_IsNull(string fields)
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadErAddAttribute(Msg("canvasErAddAttribute", Head + fields)));
    }

    [Fact]
    public void ErAddAttribute_OptionalFieldsAndCaps()
    {
        var m = ExtendedCanvasWebMessages.ReadErAddAttribute(Msg("canvasErAddAttribute",
            Head + ",\"entity\":\"" + Long(300) + "\",\"dataType\":\"int\",\"name\":\"id\",\"keyType\":\"\",\"comment\":\"" + Long(300) + "\""));
        Assert.Equal(200, m!.Entity.Length);
        Assert.Null(m.KeyType);
        Assert.Equal(200, m.Comment!.Length);
        Assert.Null(ExtendedCanvasWebMessages.ReadErAddAttribute(Msg("canvasErAddAttribute", Head + ",\"entity\":\"C\",\"dataType\":\"" + Long(65) + "\",\"name\":\"id\"")));
    }

    [Theory]
    [InlineData("exactlyOne", "zeroOrMore", ErCardinality.ExactlyOne, ErCardinality.ZeroOrMore)]
    [InlineData("zeroOrOne", "oneOrMore", ErCardinality.ZeroOrOne, ErCardinality.OneOrMore)]
    [InlineData("ONEORMORE", "ZeroOrOne", ErCardinality.OneOrMore, ErCardinality.ZeroOrOne)]
    public void ErConnect_Cardinalities(string left, string right, ErCardinality l, ErCardinality r)
    {
        var m = ExtendedCanvasWebMessages.ReadErConnect(Msg("canvasErConnect",
            Head + ",\"left\":\"CUSTOMER\",\"right\":\"ORDER\",\"leftCardinality\":\"" + left + "\",\"rightCardinality\":\"" + right + "\",\"identifying\":false,\"label\":\"places\""));
        Assert.Equal(l, m!.LeftCardinality);
        Assert.Equal(r, m.RightCardinality);
        Assert.False(m.Identifying);
        Assert.Equal("places", m.Label);
        Assert.Equal("CUSTOMER", m.Left);
        Assert.Equal("ORDER", m.Right);
    }

    [Theory]
    [InlineData("\"leftCardinality\":\"many\",\"rightCardinality\":\"zeroOrMore\",\"identifying\":true")]
    [InlineData("\"leftCardinality\":\"||\",\"rightCardinality\":\"zeroOrMore\",\"identifying\":true")]
    [InlineData("\"leftCardinality\":\"exactlyOne\",\"identifying\":true")]
    [InlineData("\"leftCardinality\":\"exactlyOne\",\"rightCardinality\":\"zeroOrMore\"")]
    [InlineData("\"leftCardinality\":\"exactlyOne\",\"rightCardinality\":\"zeroOrMore\",\"identifying\":\"maybe\"")]
    [InlineData("\"leftCardinality\":\"exactlyOne\",\"rightCardinality\":\"zeroOrMore\",\"identifying\":1")]
    public void ErConnect_Invalid_IsNull(string fields)
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadErConnect(Msg("canvasErConnect", Head + ",\"left\":\"A\",\"right\":\"B\"," + fields)));
    }

    [Fact]
    public void ErConnect_IdentifyingAsString_AndNoLabel()
    {
        var m = ExtendedCanvasWebMessages.ReadErConnect(Msg("canvasErConnect",
            Head + ",\"left\":\"A\",\"right\":\"B\",\"leftCardinality\":\"exactlyOne\",\"rightCardinality\":\"zeroOrMore\",\"identifying\":\"true\""));
        Assert.True(m!.Identifying);
        Assert.Null(m.Label);
    }

    [Fact]
    public void ErDeleteEntity_AndRelationship()
    {
        Assert.Equal("ORDER", ExtendedCanvasWebMessages.ReadErDeleteEntity(Msg("canvasErDeleteEntity", Head + ",\"name\":\"ORDER\""))!.Name);
        Assert.Null(ExtendedCanvasWebMessages.ReadErDeleteEntity(Msg("canvasErDeleteEntity", Head + ",\"name\":\"\"")));

        var r = ExtendedCanvasWebMessages.ReadErDeleteRelationship(Msg("canvasErDeleteRelationship", Head + ",\"left\":\"A\",\"right\":\"B\",\"occurrence\":\"2\""));
        Assert.Equal(("A", "B", 2), (r!.Left, r.Right, r.Occurrence));
        Assert.Null(ExtendedCanvasWebMessages.ReadErDeleteRelationship(Msg("canvasErDeleteRelationship", Head + ",\"left\":\"A\",\"right\":\"B\",\"occurrence\":10001")));
        Assert.Null(ExtendedCanvasWebMessages.ReadErDeleteRelationship(Msg("canvasErDeleteRelationship", Head + ",\"left\":\"A\",\"right\":\"B\"")));
        Assert.Null(ExtendedCanvasWebMessages.ReadErDeleteRelationship(Msg("canvasErDeleteRelationship", Head + ",\"left\":\"A\",\"occurrence\":0")));
    }

    #endregion

    #region Class

    [Fact]
    public void ClassAdd_HappyPath_AndCaps()
    {
        var m = ExtendedCanvasWebMessages.ReadClassAdd(Msg("canvasClassAdd", Head + ",\"name\":\"Animal\",\"stereotype\":\"interface\""));
        Assert.Equal(("Animal", "interface"), (m!.Name, m.Stereotype));
        Assert.Null(ExtendedCanvasWebMessages.ReadClassAdd(Msg("canvasClassAdd", Head + ",\"name\":\"A\""))!.Stereotype);
        Assert.Null(ExtendedCanvasWebMessages.ReadClassAdd(Msg("canvasClassAdd", Head + ",\"name\":\"A\",\"stereotype\":\"" + Long(33) + "\"")));
        Assert.Null(ExtendedCanvasWebMessages.ReadClassAdd(Msg("canvasClassAdd", Head + ",\"name\":\"" + Long(65) + "\"")));
        Assert.Null(ExtendedCanvasWebMessages.ReadClassAdd(Msg("canvasClassAdd", Head)));
    }

    [Theory]
    [InlineData("+")]
    [InlineData("-")]
    [InlineData("#")]
    [InlineData("~")]
    public void ClassAddMember_Visibilities(string visibility)
    {
        var m = ExtendedCanvasWebMessages.ReadClassAddMember(Msg("canvasClassAddMember",
            Head + ",\"className\":\"Animal\",\"visibility\":\"" + visibility + "\",\"signature\":\"eat(food) bool\",\"isMethod\":true"));
        Assert.Equal(visibility, m!.Visibility);
        Assert.Equal("eat(food) bool", m.Signature);
        Assert.True(m.IsMethod);
        Assert.Equal("Animal", m.ClassName);
    }

    [Theory]
    [InlineData("\"visibility\":\"*\",\"signature\":\"x\",\"isMethod\":false")]
    [InlineData("\"visibility\":\"\",\"signature\":\"x\",\"isMethod\":false")]
    [InlineData("\"visibility\":\"+\",\"isMethod\":false")]
    [InlineData("\"visibility\":\"+\",\"signature\":\"x\"")]
    [InlineData("\"visibility\":\"+\",\"signature\":\"x\",\"isMethod\":\"nope\"")]
    [InlineData("\"visibility\":\"+\",\"signature\":\"x\",\"isMethod\":0")]
    public void ClassAddMember_Invalid_IsNull(string fields)
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadClassAddMember(Msg("canvasClassAddMember", Head + ",\"className\":\"A\"," + fields)));
    }

    [Fact]
    public void ClassAddMember_SignatureCapRejects_IsMethodString()
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadClassAddMember(Msg("canvasClassAddMember",
            Head + ",\"className\":\"A\",\"visibility\":\"+\",\"signature\":\"" + Long(201) + "\",\"isMethod\":false")));
        var m = ExtendedCanvasWebMessages.ReadClassAddMember(Msg("canvasClassAddMember",
            Head + ",\"className\":\"A\",\"visibility\":\"-\",\"signature\":\"name String\",\"isMethod\":\"false\""));
        Assert.False(m!.IsMethod);
    }

    [Theory]
    [InlineData("inheritance", ClassRelationType.Inheritance)]
    [InlineData("composition", ClassRelationType.Composition)]
    [InlineData("aggregation", ClassRelationType.Aggregation)]
    [InlineData("association", ClassRelationType.Association)]
    [InlineData("dependency", ClassRelationType.Dependency)]
    [InlineData("Realization", ClassRelationType.Realization)]
    public void ClassConnect_Relations(string relation, ClassRelationType expected)
    {
        var m = ExtendedCanvasWebMessages.ReadClassConnect(Msg("canvasClassConnect",
            Head + ",\"fromClass\":\"Animal\",\"toClass\":\"Duck\",\"relation\":\"" + relation + "\",\"label\":\"is\""));
        Assert.Equal(expected, m!.Relation);
        Assert.Equal(("Animal", "Duck", "is"), (m.FromClass, m.ToClass, m.Label));
    }

    [Theory]
    [InlineData("\"fromClass\":\"A\",\"toClass\":\"B\",\"relation\":\"link\"")]
    [InlineData("\"fromClass\":\"A\",\"toClass\":\"B\",\"relation\":\"<|--\"")]
    [InlineData("\"fromClass\":\"A\",\"toClass\":\"B\"")]
    [InlineData("\"fromClass\":\"A\",\"relation\":\"association\"")]
    [InlineData("\"fromClass\":\"A\",\"toClass\":\"B\",\"relation\":3")]
    public void ClassConnect_Invalid_IsNull(string fields)
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadClassConnect(Msg("canvasClassConnect", Head + "," + fields)));
    }

    [Fact]
    public void ClassConnect_LabelCutTo200()
    {
        var m = ExtendedCanvasWebMessages.ReadClassConnect(Msg("canvasClassConnect",
            Head + ",\"fromClass\":\"A\",\"toClass\":\"B\",\"relation\":\"dependency\",\"label\":\"" + Long(300) + "\""));
        Assert.Equal(200, m!.Label!.Length);
    }

    [Fact]
    public void ClassDelete_AndRelationship()
    {
        Assert.Equal("Duck", ExtendedCanvasWebMessages.ReadClassDelete(Msg("canvasClassDelete", Head + ",\"name\":\"Duck\""))!.Name);
        Assert.Null(ExtendedCanvasWebMessages.ReadClassDelete(Msg("canvasClassDelete", Head)));

        var r = ExtendedCanvasWebMessages.ReadClassDeleteRelationship(Msg("canvasClassDeleteRelationship", Head + ",\"fromClass\":\"A\",\"toClass\":\"B\",\"occurrence\":0"));
        Assert.Equal(("A", "B", 0), (r!.FromClass, r.ToClass, r.Occurrence));
        Assert.Null(ExtendedCanvasWebMessages.ReadClassDeleteRelationship(Msg("canvasClassDeleteRelationship", Head + ",\"fromClass\":\"A\",\"toClass\":\"B\",\"occurrence\":-1")));
        Assert.Null(ExtendedCanvasWebMessages.ReadClassDeleteRelationship(Msg("canvasClassDeleteRelationship", Head + ",\"fromClass\":\"A\",\"toClass\":\"B\",\"occurrence\":\"x\"")));
    }

    #endregion

    #region Extended preferences

    [Fact]
    public void Preferences_AllFields()
    {
        var m = ExtendedCanvasWebMessages.ReadPreferences(Msg("canvasPreferences",
            "\"shape\":\"rect\",\"seqArrow\":\"-->>\",\"erLeft\":\"zeroOrOne\",\"erRight\":\"oneOrMore\",\"erIdentifying\":false,\"classRelation\":\"composition\""));
        Assert.Equal("-->>", m!.SeqArrow);
        Assert.Equal(ErCardinality.ZeroOrOne, m.ErLeft);
        Assert.Equal(ErCardinality.OneOrMore, m.ErRight);
        Assert.False(m.ErIdentifying);
        Assert.Equal(ClassRelationType.Composition, m.ClassRelation);
    }

    [Fact]
    public void Preferences_PartialAndUnknown()
    {
        var m = ExtendedCanvasWebMessages.ReadPreferences(Msg("canvasPreferences", "\"seqArrow\":\"=>\",\"erLeft\":\"many\",\"erIdentifying\":\"true\",\"classRelation\":\"x\""));
        Assert.Null(m!.SeqArrow);
        Assert.Null(m.ErLeft);
        Assert.Null(m.ErRight);
        Assert.True(m.ErIdentifying);
        Assert.Null(m.ClassRelation);
    }

    [Theory]
    [InlineData("\"shape\":\"rect\",\"edgeStyle\":\"arrow\"")]
    [InlineData("\"erIdentifying\":\"junk\"")]
    [InlineData("\"erIdentifying\":1")]
    [InlineData("")]
    public void Preferences_NothingUsable_IsNull(string fields)
    {
        Assert.Null(ExtendedCanvasWebMessages.ReadPreferences(Msg("canvasPreferences", fields)));
    }

    [Fact]
    public void Preferences_V16ReaderUnchanged()
    {
        var message = Msg("canvasPreferences", "\"shape\":\"diamond\",\"seqArrow\":\"->\"");
        Assert.Equal("diamond", CanvasWebMessages.ReadPreferences(message)!.Shape);
        Assert.Equal("->", ExtendedCanvasWebMessages.ReadPreferences(message)!.SeqArrow);
    }

    #endregion

    #region Name helpers

    [Theory]
    [InlineData(ErCardinality.ExactlyOne, "exactlyOne")]
    [InlineData(ErCardinality.ZeroOrOne, "zeroOrOne")]
    [InlineData(ErCardinality.OneOrMore, "oneOrMore")]
    [InlineData(ErCardinality.ZeroOrMore, "zeroOrMore")]
    public void ErCardinalityNames_RoundTrip(ErCardinality value, string name)
    {
        Assert.Equal(name, ExtendedCanvasWebMessages.GetErCardinalityName(value));
        Assert.True(ExtendedCanvasWebMessages.TryParseErCardinalityName(name, out var parsed));
        Assert.Equal(value, parsed);
    }

    [Fact]
    public void ClassRelationNames_RoundTrip()
    {
        foreach (var value in Enum.GetValues<ClassRelationType>())
        {
            var name = ExtendedCanvasWebMessages.GetClassRelationName(value);
            Assert.Equal(value.ToString().ToLowerInvariant(), name);
            Assert.True(ExtendedCanvasWebMessages.TryParseClassRelationName(name, out var parsed));
            Assert.Equal(value, parsed);
        }
        Assert.False(ExtendedCanvasWebMessages.TryParseClassRelationName(null, out _));
        Assert.False(ExtendedCanvasWebMessages.TryParseErCardinalityName("}|", out _));
    }

    #endregion
}
