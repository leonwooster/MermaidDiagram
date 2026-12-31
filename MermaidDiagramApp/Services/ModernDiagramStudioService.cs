using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Catalog and snippet builder behind the Modern Diagram Studio: templates for the modern
    /// Mermaid diagram kinds (architecture, kanban, packet, block, sankey, timeline), the icon and
    /// badge catalog, and the Snippet Builder forms with their validation. Pure and static; never throws.
    /// </summary>
    public static class ModernDiagramStudioService
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
        private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

        private static readonly Regex IdentifierPattern = new(@"^[A-Za-z_][A-Za-z0-9_-]*$", Options, RegexTimeout);
        private static readonly Regex TicketPattern = new(@"^[A-Za-z0-9_-]{1,40}$", Options, RegexTimeout);
        private static readonly Regex PacketAbsoluteLine = new(@"^\s*(\d+)(?:-(\d+))?\s*:", Options, RegexTimeout);
        private static readonly Regex PacketRelativeLine = new(@"^\s*\+(\d+)\s*:", Options, RegexTimeout);

        /// <summary>Message for an identifier that doesn't match <c>^[A-Za-z_][A-Za-z0-9_-]*$</c>.</summary>
        public const string IdentifierMessage = "Use letters, digits, _ and -";

        /// <summary>Message for a kanban ticket that doesn't match <c>^[A-Za-z0-9_-]{1,40}$</c>.</summary>
        public const string TicketMessage = "Use 1 to 40 letters, digits, _ and -";

        /// <summary>The five icons Mermaid's architecture diagrams ship without icon packs (C15).</summary>
        public static readonly IReadOnlyList<string> ArchitectureIconNames = new[] { "cloud", "database", "disk", "internet", "server" };

        /// <summary>Architecture edge sides.</summary>
        public static readonly IReadOnlyList<string> EdgeSides = new[] { "L", "R", "T", "B" };

        /// <summary>Architecture edge arrows.</summary>
        public static readonly IReadOnlyList<string> EdgeArrows = new[] { "--", "-->", "<--", "<-->" };

        /// <summary>Kanban card priorities.</summary>
        public static readonly IReadOnlyList<string> KanbanPriorities = new[] { "Very High", "High", "Low", "Very Low" };

        /// <summary>Block shapes of the Add Block snippet (name → opening and closing delimiters).</summary>
        private static readonly (string Name, string Open, string Close)[] BlockShapeDelimiters =
        {
            ("rect", "[", "]"),
            ("round", "(", ")"),
            ("stadium", "([", "])"),
            ("cylinder", "[(", ")]"),
            ("circle", "((", "))"),
            ("asymmetric", ">", "]"),
            ("rhombus", "{", "}"),
            ("hexagon", "{{", "}}")
        };

        /// <summary>Block shape names accepted by the Add Block snippet.</summary>
        public static readonly IReadOnlyList<string> BlockShapes = BlockShapeDelimiters.Select(s => s.Name).ToArray();

        private static readonly StudioDiagramKind[] AllKinds =
        {
            StudioDiagramKind.Architecture, StudioDiagramKind.Kanban, StudioDiagramKind.Packet,
            StudioDiagramKind.Block, StudioDiagramKind.Sankey, StudioDiagramKind.Timeline
        };

        /// <summary>Every Studio diagram kind in display order.</summary>
        public static IReadOnlyList<StudioDiagramKind> Kinds => AllKinds;

        /// <summary>The header keyword the Studio writes for <paramref name="kind"/> (the approved <c>-beta</c> spellings, C14).</summary>
        public static string GetHeaderKeyword(StudioDiagramKind kind) => kind switch
        {
            StudioDiagramKind.Architecture => "architecture-beta",
            StudioDiagramKind.Kanban => "kanban",
            StudioDiagramKind.Packet => "packet-beta",
            StudioDiagramKind.Block => "block-beta",
            StudioDiagramKind.Sankey => "sankey-beta",
            StudioDiagramKind.Timeline => "timeline",
            _ => "diagram"
        };

        /// <summary>The <see cref="DiagramBlock.Type"/> name <see cref="MermaidElementLocator"/> reports for <paramref name="kind"/>.</summary>
        public static string GetLocatorType(StudioDiagramKind kind) => kind switch
        {
            StudioDiagramKind.Architecture => "architecture",
            StudioDiagramKind.Kanban => "kanban",
            StudioDiagramKind.Packet => "packet",
            StudioDiagramKind.Block => "block",
            StudioDiagramKind.Sankey => "sankey",
            StudioDiagramKind.Timeline => "timeline",
            _ => "diagram"
        };

        /// <summary>The kind for a <see cref="DiagramBlock.Type"/> name; null for other diagram types.</summary>
        public static StudioDiagramKind? FromLocatorType(string? type)
        {
            foreach (var kind in AllKinds)
            {
                if (string.Equals(GetLocatorType(kind), type, StringComparison.OrdinalIgnoreCase)) return kind;
            }
            return null;
        }

        /// <summary>
        /// The Studio kind of a diagram's source (header detected by <see cref="MermaidElementLocator"/>,
        /// so <c>%%</c> comments, directives and front matter are skipped); null for other or empty diagrams.
        /// </summary>
        public static StudioDiagramKind? DetectKind(string? diagramCode)
        {
            if (string.IsNullOrWhiteSpace(diagramCode)) return null;
            try
            {
                var blocks = MermaidElementLocator.EnumerateBlocks(diagramCode, isMarkdown: false);
                return blocks.Count == 0 ? null : FromLocatorType(blocks[0].Type);
            }
            catch (Exception)
            {
                return null;
            }
        }

        #region Templates

        private static readonly StudioTemplate[] TemplateCatalog =
        {
            new("arch-cloud-web", StudioDiagramKind.Architecture,
                "Cloud web app",
                "Group, server, database, disk and edges",
                new[] { "architecture", "cloud", "web", "server", "database", "disk", "group" },
                "architecture-beta\n" +
                "    group api(cloud)[API]\n" +
                "\n" +
                "    service db(database)[Database] in api\n" +
                "    service disk1(disk)[Storage] in api\n" +
                "    service disk2(disk)[Storage] in api\n" +
                "    service server(server)[Server] in api\n" +
                "\n" +
                "    db:L -- R:server\n" +
                "    disk1:T -- B:server\n" +
                "    disk2:T -- B:db\n"),

            new("arch-internet-edge", StudioDiagramKind.Architecture,
                "Internet edge",
                "Internet to a load balancer and services, with a junction",
                new[] { "architecture", "internet", "load balancer", "junction", "services", "edge" },
                "architecture-beta\n" +
                "    group app(cloud)[App tier]\n" +
                "\n" +
                "    service internet(internet)[Internet]\n" +
                "    service lb(server)[Load Balancer]\n" +
                "    junction hub\n" +
                "    service web1(server)[Web 1] in app\n" +
                "    service web2(server)[Web 2] in app\n" +
                "    service db(database)[Database]\n" +
                "\n" +
                "    internet:R --> L:lb\n" +
                "    lb:R -- L:hub\n" +
                "    hub:T --> B:web1\n" +
                "    hub:B --> T:web2\n" +
                "    web1:R --> L:db\n"),

            new("arch-data-pipeline", StudioDiagramKind.Architecture,
                "Data pipeline",
                "Ingestion and warehouse groups nested in a platform group",
                new[] { "architecture", "data", "pipeline", "etl", "nested", "groups", "warehouse" },
                "architecture-beta\n" +
                "    group platform(cloud)[Data Platform]\n" +
                "    group ingest(cloud)[Ingestion] in platform\n" +
                "    group warehouse(cloud)[Warehouse] in platform\n" +
                "\n" +
                "    service sources(internet)[Sources]\n" +
                "    service collector(server)[Collector] in ingest\n" +
                "    service queue(disk)[Queue] in ingest\n" +
                "    service etl(server)[ETL] in warehouse\n" +
                "    service dw(database)[Warehouse DB] in warehouse\n" +
                "\n" +
                "    sources:R --> L:collector\n" +
                "    collector:R --> L:queue\n" +
                "    queue:B --> T:etl\n" +
                "    etl:R --> L:dw\n"),

            new("kanban-sprint", StudioDiagramKind.Kanban,
                "Sprint board",
                "To Do, In Progress and Done columns with card metadata",
                new[] { "kanban", "sprint", "board", "agile", "tasks", "metadata" },
                "kanban\n" +
                "  todo[To Do]\n" +
                "    t1[Write v1.7 spec]@{ ticket: MD-101, assigned: 'alex', priority: 'High' }\n" +
                "    t2[Design Copilot panel]@{ priority: 'Very High' }\n" +
                "  doing[In Progress]\n" +
                "    t3[Workspace Explorer]@{ assigned: 'sam' }\n" +
                "  done[Done]\n" +
                "    t4[Ship v1.6]\n"),

            new("kanban-bug-triage", StudioDiagramKind.Kanban,
                "Bug triage",
                "Bug triage board with tickets, owners and priorities",
                new[] { "kanban", "bug", "triage", "priority", "issues", "tickets" },
                "kanban\n" +
                "  triage[Triage]\n" +
                "    b1[Crash on save]@{ ticket: BUG-12, priority: 'Very High' }\n" +
                "    b2[Typo in About dialog]@{ priority: 'Very Low' }\n" +
                "  fixing[Fixing]\n" +
                "    b3[Export loses theme]@{ ticket: BUG-9, assigned: 'kim', priority: 'High' }\n" +
                "  verify[Verify]\n" +
                "    b4[Slow startup]@{ priority: 'Low' }\n" +
                "  closed[Closed]\n" +
                "    b5[Broken link in readme]\n"),

            new("packet-tcp", StudioDiagramKind.Packet,
                "TCP header",
                "The TCP segment header, bit by bit",
                new[] { "packet", "tcp", "header", "network", "protocol", "bits" },
                "packet-beta\n" +
                "0-15: \"Source Port\"\n" +
                "16-31: \"Destination Port\"\n" +
                "32-63: \"Sequence Number\"\n" +
                "64-95: \"Acknowledgment Number\"\n" +
                "96-99: \"Data Offset\"\n" +
                "100-105: \"Reserved\"\n" +
                "106: \"URG\"\n" +
                "107: \"ACK\"\n" +
                "108: \"PSH\"\n" +
                "109: \"RST\"\n" +
                "110: \"SYN\"\n" +
                "111: \"FIN\"\n" +
                "112-127: \"Window\"\n" +
                "128-143: \"Checksum\"\n" +
                "144-159: \"Urgent Pointer\"\n" +
                "160-191: \"(Options and Padding)\"\n" +
                "192-255: \"Data (variable length)\"\n"),

            new("packet-ipv4", StudioDiagramKind.Packet,
                "IPv4 header",
                "The IPv4 packet header fields",
                new[] { "packet", "ipv4", "ip", "header", "network", "protocol" },
                "packet-beta\n" +
                "0-3: \"Version\"\n" +
                "4-7: \"IHL\"\n" +
                "8-13: \"DSCP\"\n" +
                "14-15: \"ECN\"\n" +
                "16-31: \"Total Length\"\n" +
                "32-47: \"Identification\"\n" +
                "48-50: \"Flags\"\n" +
                "51-63: \"Fragment Offset\"\n" +
                "64-71: \"Time to Live\"\n" +
                "72-79: \"Protocol\"\n" +
                "80-95: \"Header Checksum\"\n" +
                "96-127: \"Source Address\"\n" +
                "128-159: \"Destination Address\"\n" +
                "160-191: \"(Options and Padding)\"\n"),

            new("packet-custom", StudioDiagramKind.Packet,
                "Custom binary frame",
                "Magic, version, flags, length and payload of a custom frame",
                new[] { "packet", "binary", "frame", "custom", "format", "payload" },
                "packet-beta\n" +
                "0-15: \"Magic\"\n" +
                "16-23: \"Version\"\n" +
                "24-31: \"Flags\"\n" +
                "32-63: \"Payload Length\"\n" +
                "64-127: \"Payload (variable length)\"\n"),

            new("block-three-tier", StudioDiagramKind.Block,
                "Three-tier blocks",
                "Frontend, API, database and cache blocks with arrows",
                new[] { "block", "three-tier", "architecture", "frontend", "api", "database", "arrows" },
                "block-beta\n" +
                "  columns 3\n" +
                "  frontend[\"Frontend\"] space api[\"API\"]\n" +
                "  space:3\n" +
                "  db[(\"Database\")] space cache[(\"Cache\")]\n" +
                "  frontend --> api\n" +
                "  api --> db\n" +
                "  api --> cache\n"),

            new("block-grid", StudioDiagramKind.Block,
                "Grid layout",
                "Multi-column grid with spans, spaces and a nested block",
                new[] { "block", "grid", "columns", "layout", "span", "space", "nested" },
                "block-beta\n" +
                "  columns 4\n" +
                "  header[\"Header\"]:4\n" +
                "  nav[\"Nav\"] side[\"Sidebar\"] main[\"Main\"]:2\n" +
                "  space:2 footer[\"Footer\"]:2\n" +
                "  block:widgets:4\n" +
                "    columns 2\n" +
                "    w1[\"Widget 1\"] w2[\"Widget 2\"]\n" +
                "  end\n"),

            new("sankey-energy", StudioDiagramKind.Sankey,
                "Energy flow",
                "Energy from solar and wind through the grid to consumers",
                new[] { "sankey", "energy", "flow", "solar", "wind", "grid" },
                "sankey-beta\n" +
                "Solar,Grid,120\n" +
                "Wind,Grid,180\n" +
                "Grid,Homes,160\n" +
                "Grid,Industry,140\n"),

            new("sankey-budget", StudioDiagramKind.Sankey,
                "Budget allocation",
                "A budget split across departments and their spending",
                new[] { "sankey", "budget", "allocation", "finance", "spending", "money" },
                "sankey-beta\n" +
                "Budget,Engineering,450\n" +
                "Budget,Marketing,200\n" +
                "Budget,Operations,150\n" +
                "Engineering,Salaries,380\n" +
                "Engineering,Tooling,70\n" +
                "Marketing,Campaigns,140\n" +
                "Marketing,Events,60\n"),

            new("timeline-roadmap", StudioDiagramKind.Timeline,
                "Product roadmap",
                "Quarterly roadmap grouped in yearly sections",
                new[] { "timeline", "roadmap", "product", "plan", "quarters", "sections" },
                "timeline\n" +
                "    title Product roadmap\n" +
                "    section 2026\n" +
                "        Q3 : Discovery : Prototype\n" +
                "        Q4 : Beta\n" +
                "    section 2027\n" +
                "        Q1 : General availability\n" +
                "        Q2 : Enterprise features\n"),

            new("timeline-history", StudioDiagramKind.Timeline,
                "Release history",
                "Past releases and their highlights",
                new[] { "timeline", "release", "history", "versions", "changelog" },
                "timeline\n" +
                "    title Release history\n" +
                "    section 2025\n" +
                "        v1.0 : First public release\n" +
                "        v1.1 : Live preview : Themes\n" +
                "    section 2026\n" +
                "        v1.4 : Lightbox : Batch export\n" +
                "        v1.6 : Canvas editor\n")
        };

        /// <summary>
        /// Templates of <paramref name="kind"/> (all kinds when null) whose title, description or
        /// keywords contain every whitespace-separated term of <paramref name="query"/> (case-insensitive).
        /// </summary>
        public static IReadOnlyList<StudioTemplate> GetTemplates(StudioDiagramKind? kind = null, string? query = null)
        {
            var terms = SplitQuery(query);
            return TemplateCatalog
                .Where(t => kind == null || t.Kind == kind)
                .Where(t => MatchesAll(terms, new[] { t.Title, t.Description }.Concat(t.Keywords)))
                .ToArray();
        }

        /// <summary>The template with <paramref name="id"/>; null when unknown.</summary>
        public static StudioTemplate? GetTemplate(string? id) =>
            TemplateCatalog.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));

        #endregion

        #region Icons

        private static readonly StudioIcon[] IconCatalog = BuildIconCatalog();

        private static StudioIcon[] BuildIconCatalog()
        {
            var arch = new[] { StudioDiagramKind.Architecture };
            var kanban = new[] { StudioDiagramKind.Kanban };
            var block = new[] { StudioDiagramKind.Block };
            var packet = new[] { StudioDiagramKind.Packet };
            var sankey = new[] { StudioDiagramKind.Sankey };
            var timeline = new[] { StudioDiagramKind.Timeline };

            var icons = new List<StudioIcon>();
            var glyphs = new Dictionary<string, string>
            {
                ["cloud"] = "", ["database"] = "DB", ["disk"] = "", ["internet"] = "", ["server"] = ""
            };
            foreach (var name in ArchitectureIconNames)
            {
                var label = char.ToUpperInvariant(name[0]) + name.Substring(1);
                icons.Add(new StudioIcon($"arch-service-{name}", StudioIconCategory.ArchitectureIcons, $"{label} service",
                    glyphs[name], $"service {name}_svc({name})[{label}]", arch));
                icons.Add(new StudioIcon($"arch-group-{name}", StudioIconCategory.ArchitectureIcons, $"{label} group",
                    glyphs[name], $"group {name}_group({name})[{label}]", arch));
            }

            icons.Add(new StudioIcon("edge-right", StudioIconCategory.EdgeDirections, "Arrow right", "→", "a:R --> L:b", arch));
            icons.Add(new StudioIcon("edge-left", StudioIconCategory.EdgeDirections, "Arrow left", "←", "a:L <-- R:b", arch));
            icons.Add(new StudioIcon("edge-down", StudioIconCategory.EdgeDirections, "Line down", "│", "a:B -- T:b", arch));
            icons.Add(new StudioIcon("edge-both", StudioIconCategory.EdgeDirections, "Arrows both ways", "↕", "a:T <--> B:b", arch));
            icons.Add(new StudioIcon("edge-group", StudioIconCategory.EdgeDirections, "Group to group", "⇉", "a{group}:R --> L:b{group}", arch));
            icons.Add(new StudioIcon("edge-junction", StudioIconCategory.EdgeDirections, "Junction", "●", "junction j1", arch));

            icons.Add(new StudioIcon("badge-priority-very-high", StudioIconCategory.KanbanBadges, "Priority: Very High", "!!!", "@{ priority: 'Very High' }", kanban));
            icons.Add(new StudioIcon("badge-priority-high", StudioIconCategory.KanbanBadges, "Priority: High", "!!", "@{ priority: 'High' }", kanban));
            icons.Add(new StudioIcon("badge-priority-low", StudioIconCategory.KanbanBadges, "Priority: Low", "!", "@{ priority: 'Low' }", kanban));
            icons.Add(new StudioIcon("badge-priority-very-low", StudioIconCategory.KanbanBadges, "Priority: Very Low", "·", "@{ priority: 'Very Low' }", kanban));
            icons.Add(new StudioIcon("badge-assigned", StudioIconCategory.KanbanBadges, "Assigned to", "", "@{ assigned: 'name' }", kanban));
            icons.Add(new StudioIcon("badge-ticket", StudioIconCategory.KanbanBadges, "Ticket", "#", "@{ ticket: ID-1 }", kanban));

            icons.Add(new StudioIcon("block-rect", StudioIconCategory.BlockShapes, "Rectangle", "▭", "id[\"rect\"]", block));
            icons.Add(new StudioIcon("block-round", StudioIconCategory.BlockShapes, "Rounded", "▢", "id(\"round\")", block));
            icons.Add(new StudioIcon("block-stadium", StudioIconCategory.BlockShapes, "Stadium", "⬭", "id([\"stadium\"])", block));
            icons.Add(new StudioIcon("block-cylinder", StudioIconCategory.BlockShapes, "Cylinder", "⛁", "id[(\"cylinder\")]", block));
            icons.Add(new StudioIcon("block-circle", StudioIconCategory.BlockShapes, "Circle", "○", "id((\"circle\"))", block));
            icons.Add(new StudioIcon("block-asymmetric", StudioIconCategory.BlockShapes, "Asymmetric", "▷", "id>\"asymmetric\"]", block));
            icons.Add(new StudioIcon("block-rhombus", StudioIconCategory.BlockShapes, "Rhombus", "◇", "id{\"rhombus\"}", block));
            icons.Add(new StudioIcon("block-hexagon", StudioIconCategory.BlockShapes, "Hexagon", "⬡", "id{{\"hexagon\"}}", block));
            icons.Add(new StudioIcon("block-space", StudioIconCategory.BlockShapes, "Space", "␣", "space", block));
            icons.Add(new StudioIcon("block-space-2", StudioIconCategory.BlockShapes, "Space (2 columns)", "␣␣", "space:2", block));
            icons.Add(new StudioIcon("block-group", StudioIconCategory.BlockShapes, "Nested block", "⧉", "block:grp:2\n  a[\"A\"] b[\"B\"]\nend", block));
            icons.Add(new StudioIcon("block-arrow", StudioIconCategory.BlockShapes, "Block arrow", "⇨", "arrow<[\"label\"]>(right)", block));

            icons.Add(new StudioIcon("packet-byte", StudioIconCategory.PacketPresets, "Byte (8 bits)", "8", "0-7: \"Byte\"", packet));
            icons.Add(new StudioIcon("packet-word", StudioIconCategory.PacketPresets, "Word (16 bits)", "16", "0-15: \"Word\"", packet));
            icons.Add(new StudioIcon("packet-dword", StudioIconCategory.PacketPresets, "Dword (32 bits)", "32", "0-31: \"Dword\"", packet));
            icons.Add(new StudioIcon("packet-next-byte", StudioIconCategory.PacketPresets, "Next byte (relative)", "+8", "+8: \"Next byte\"", packet));

            icons.Add(new StudioIcon("sankey-row", StudioIconCategory.SankeyRows, "Flow row", "⇛", "Source,Target,10", sankey));

            icons.Add(new StudioIcon("timeline-section", StudioIconCategory.TimelineParts, "Section", "§", "section Section name", timeline));
            icons.Add(new StudioIcon("timeline-period", StudioIconCategory.TimelineParts, "Period with an event", "●", "Period : Event", timeline));
            icons.Add(new StudioIcon("timeline-period-events", StudioIconCategory.TimelineParts, "Period with two events", "●●", "Period : First event : Second event", timeline));

            return icons.ToArray();
        }

        /// <summary>
        /// Icons filtered by <paramref name="category"/>, by <paramref name="kind"/> and by
        /// <paramref name="query"/> (every term in the label, id or snippet, case-insensitive).
        /// </summary>
        public static IReadOnlyList<StudioIcon> GetIcons(string? query = null, StudioIconCategory? category = null, StudioDiagramKind? kind = null)
        {
            var terms = SplitQuery(query);
            return IconCatalog
                .Where(i => category == null || i.Category == category)
                .Where(i => kind == null || i.Kinds.Contains(kind.Value))
                .Where(i => MatchesAll(terms, new[] { i.Label, i.Id, i.Snippet }))
                .ToArray();
        }

        #endregion

        #region Snippet definitions

        private static StudioSnippetParameter Id(string name = "id", string label = "Id", string? def = "node1", bool required = true) =>
            new(name, label, StudioParameterKind.Identifier, def, Required: required, MaxLength: 64);

        private static StudioSnippetParameter Text(string name, string label, string? def, bool required = true, int maxLength = 200) =>
            new(name, label, StudioParameterKind.Text, def, Required: required, MaxLength: maxLength);

        private static StudioSnippetParameter Choice(string name, string label, IReadOnlyList<string> choices, string? def, bool required = true) =>
            new(name, label, StudioParameterKind.Choice, def, choices, Required: required);

        private static readonly StudioSnippetDefinition[] SnippetCatalog =
        {
            new("arch-add-service", StudioDiagramKind.Architecture, "Add Service", "A service with one of the built-in icons, optionally in a group",
                new[]
                {
                    Id(def: "service1"),
                    new StudioSnippetParameter("icon", "Icon", StudioParameterKind.Icon, "server", ArchitectureIconNames),
                    Text("label", "Label", "Service"),
                    Id("group", "Group", null, required: false)
                }),
            new("arch-add-group", StudioDiagramKind.Architecture, "Add Group", "A group, optionally nested in a parent group",
                new[]
                {
                    Id(def: "group1"),
                    new StudioSnippetParameter("icon", "Icon", StudioParameterKind.Icon, "cloud", ArchitectureIconNames),
                    Text("label", "Label", "Group"),
                    Id("parent", "Parent group", null, required: false)
                }),
            new("arch-add-edge", StudioDiagramKind.Architecture, "Add Edge", "An edge between two services, groups or junctions",
                new[]
                {
                    Id("from", "From", "a"),
                    Choice("fromSide", "From side", EdgeSides, "R"),
                    Choice("arrow", "Arrow", EdgeArrows, "-->"),
                    Choice("toSide", "To side", EdgeSides, "L"),
                    Id("to", "To", "b")
                }),
            new("arch-add-junction", StudioDiagramKind.Architecture, "Add Junction", "A junction that splits or merges edges",
                new[]
                {
                    Id(def: "junction1"),
                    Id("group", "Group", null, required: false)
                }),
            new("kanban-add-column", StudioDiagramKind.Kanban, "Add Column", "A new kanban column",
                new[]
                {
                    Id(def: "column1"),
                    Text("title", "Title", "New column")
                }),
            new("kanban-add-card", StudioDiagramKind.Kanban, "Add Card", "A card with optional ticket, assignee and priority",
                new[]
                {
                    Id(def: "card1"),
                    Text("title", "Title", "New card"),
                    Text("assigned", "Assigned to", null, required: false, maxLength: 80),
                    new StudioSnippetParameter("ticket", "Ticket", StudioParameterKind.Text, null, Required: false, MaxLength: 40),
                    Choice("priority", "Priority", KanbanPriorities, null, required: false)
                }),
            new("packet-add-range", StudioDiagramKind.Packet, "Add Bit Range", "A field of one or more bits (starts at the next free bit by default)",
                new[]
                {
                    new StudioSnippetParameter("start", "Start bit", StudioParameterKind.Integer, null, Required: false, Min: 0, Max: 1048576),
                    new StudioSnippetParameter("bits", "Bits", StudioParameterKind.Integer, "8", Min: 1, Max: 1024),
                    Text("label", "Label", "Field")
                }),
            new("block-add-block", StudioDiagramKind.Block, "Add Block", "A block with a shape and an optional column span",
                new[]
                {
                    Id(def: "block1"),
                    Text("label", "Label", "Block"),
                    Choice("shape", "Shape", BlockShapes, "rect"),
                    new StudioSnippetParameter("width", "Width (columns)", StudioParameterKind.Integer, null, Required: false, Min: 1, Max: 12)
                }),
            new("block-add-arrow", StudioDiagramKind.Block, "Add Arrow", "An arrow between two blocks, optionally labelled",
                new[]
                {
                    Id("from", "From", "a"),
                    Id("to", "To", "b"),
                    Text("label", "Label", null, required: false)
                }),
            new("sankey-add-row", StudioDiagramKind.Sankey, "Add Flow Row", "A source, target and value row",
                new[]
                {
                    Text("source", "Source", "Source"),
                    Text("target", "Target", "Target"),
                    new StudioSnippetParameter("value", "Value", StudioParameterKind.Number, "10")
                }),
            new("timeline-add-period", StudioDiagramKind.Timeline, "Add Period", "A period with one or more events (separate events with ;)",
                new[]
                {
                    Text("period", "Period", "2027"),
                    Text("events", "Events", "Event", maxLength: 500)
                }),
            new("timeline-add-section", StudioDiagramKind.Timeline, "Add Section", "A section that groups the periods after it",
                new[]
                {
                    Text("name", "Name", "Section")
                })
        };

        /// <summary>The Snippet Builder snippets of <paramref name="kind"/>.</summary>
        public static IReadOnlyList<StudioSnippetDefinition> GetSnippetDefinitions(StudioDiagramKind kind) =>
            SnippetCatalog.Where(s => s.Kind == kind).ToArray();

        /// <summary>The snippet with <paramref name="id"/>; null when unknown.</summary>
        public static StudioSnippetDefinition? GetSnippetDefinition(string? id) =>
            SnippetCatalog.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

        #endregion

        #region Snippet builder

        private sealed class SnippetValidationException : Exception
        {
            public SnippetValidationException(string field, string message) : base(message) => Field = field;
            public string Field { get; }
        }

        /// <summary>
        /// Builds the body line(s) of snippet <paramref name="snippetId"/> from the form
        /// <paramref name="values"/> (a missing key uses the parameter default). Ids that
        /// <paramref name="currentDiagramCode"/> already declares are refused. Never throws.
        /// </summary>
        public static StudioSnippetResult BuildSnippet(string snippetId, IReadOnlyDictionary<string, string?> values, string? currentDiagramCode = null)
        {
            var definition = GetSnippetDefinition(snippetId);
            if (definition == null) return new StudioSnippetResult(false, string.Empty, $"Unknown snippet '{snippetId}'", null);

            try
            {
                var form = new Form(definition, values ?? new Dictionary<string, string?>());
                var code = definition.Id switch
                {
                    "arch-add-service" => BuildArchitectureNode("service", form, currentDiagramCode, "group"),
                    "arch-add-group" => BuildArchitectureNode("group", form, currentDiagramCode, "parent"),
                    "arch-add-edge" => $"{form.Get("from")}:{form.Get("fromSide")} {form.Get("arrow")} {form.Get("toSide")}:{form.Get("to")}",
                    "arch-add-junction" => BuildJunction(form, currentDiagramCode),
                    "kanban-add-column" => BuildKanbanColumn(form, currentDiagramCode),
                    "kanban-add-card" => BuildKanbanCard(form, currentDiagramCode),
                    "packet-add-range" => BuildPacketRange(form, currentDiagramCode),
                    "block-add-block" => BuildBlock(form, currentDiagramCode),
                    "block-add-arrow" => BuildBlockArrow(form),
                    "sankey-add-row" => $"{CsvField(form.Get("source"))},{CsvField(form.Get("target"))},{form.Get("value")}",
                    "timeline-add-period" => BuildTimelinePeriod(form),
                    "timeline-add-section" => "section " + TimelineText(form, "name"),
                    _ => throw new SnippetValidationException(string.Empty, $"Unknown snippet '{snippetId}'")
                };
                return new StudioSnippetResult(true, code, null, null);
            }
            catch (SnippetValidationException ex)
            {
                return new StudioSnippetResult(false, string.Empty, ex.Message, string.IsNullOrEmpty(ex.Field) ? null : ex.Field);
            }
            catch (RegexMatchTimeoutException)
            {
                return new StudioSnippetResult(false, string.Empty, "The diagram is too large to check", null);
            }
            catch (Exception ex)
            {
                return new StudioSnippetResult(false, string.Empty, ex.Message, null);
            }
        }

        /// <summary>Validated, normalised form values of one snippet.</summary>
        private sealed class Form
        {
            private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

            public Form(StudioSnippetDefinition definition, IReadOnlyDictionary<string, string?> raw)
            {
                foreach (var parameter in definition.Parameters)
                {
                    var value = raw.TryGetValue(parameter.Name, out var given) ? given : parameter.Default;
                    _values[parameter.Name] = Validate(parameter, value?.Trim() ?? string.Empty);
                }
            }

            public string Get(string name) => _values.TryGetValue(name, out var value) ? value : string.Empty;

            private static string Validate(StudioSnippetParameter p, string value)
            {
                if (value.Length == 0)
                {
                    if (p.Required) throw new SnippetValidationException(p.Name, $"{p.Label} is required");
                    return string.Empty;
                }
                if (value.Length > p.MaxLength) throw new SnippetValidationException(p.Name, $"{p.Label} must be {p.MaxLength} characters or fewer");
                if (value.Any(c => char.IsControl(c))) throw new SnippetValidationException(p.Name, $"{p.Label} must be a single line");

                switch (p.Kind)
                {
                    case StudioParameterKind.Identifier:
                        if (!IdentifierPattern.IsMatch(value)) throw new SnippetValidationException(p.Name, IdentifierMessage);
                        return value;

                    case StudioParameterKind.Choice:
                    case StudioParameterKind.Icon:
                        var choice = p.Choices?.FirstOrDefault(c => string.Equals(c, value, StringComparison.OrdinalIgnoreCase));
                        if (choice == null) throw new SnippetValidationException(p.Name, $"Choose one of: {string.Join(", ", p.Choices ?? Array.Empty<string>())}");
                        return choice;

                    case StudioParameterKind.Integer:
                        if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                        {
                            throw new SnippetValidationException(p.Name, $"{p.Label} must be a whole number");
                        }
                        if ((p.Min.HasValue && number < p.Min.Value) || (p.Max.HasValue && number > p.Max.Value))
                        {
                            throw new SnippetValidationException(p.Name, RangeMessage(p));
                        }
                        return number.ToString(CultureInfo.InvariantCulture);

                    case StudioParameterKind.Number:
                        if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
                            || amount <= 0)
                        {
                            throw new SnippetValidationException(p.Name, $"{p.Label} must be a number greater than 0");
                        }
                        var dot = value.IndexOf('.');
                        if (dot >= 0 && value.Length - dot - 1 > 6) throw new SnippetValidationException(p.Name, $"{p.Label} can have at most 6 decimals");
                        return amount.ToString("0.######", CultureInfo.InvariantCulture);

                    default:
                        return value;
                }
            }

            private static string RangeMessage(StudioSnippetParameter p)
            {
                if (p.Min.HasValue && p.Max.HasValue) return $"{p.Label} must be between {p.Min.Value} and {p.Max.Value}";
                return p.Min.HasValue ? $"{p.Label} must be {p.Min.Value} or more" : $"{p.Label} must be {p.Max} or less";
            }
        }

        private static string BuildArchitectureNode(string keyword, Form form, string? code, string containerField)
        {
            var id = form.Get("id");
            EnsureUnique(id, code, ArchitectureDeclaration(id));
            var container = form.Get(containerField);
            if (container.Length > 0 && string.Equals(container, id, StringComparison.Ordinal))
            {
                throw new SnippetValidationException(containerField, "A group can't contain itself");
            }
            var label = form.Get("label").Replace('[', '(').Replace(']', ')');
            return $"{keyword} {id}({form.Get("icon")})[{label}]" + (container.Length > 0 ? $" in {container}" : string.Empty);
        }

        private static string BuildJunction(Form form, string? code)
        {
            var id = form.Get("id");
            EnsureUnique(id, code, ArchitectureDeclaration(id));
            var group = form.Get("group");
            return $"junction {id}" + (group.Length > 0 ? $" in {group}" : string.Empty);
        }

        private static string BuildKanbanColumn(Form form, string? code)
        {
            var id = form.Get("id");
            EnsureUnique(id, code, KanbanDeclaration(id));
            return $"{id}[{KanbanTitle(form.Get("title"))}]";
        }

        private static string BuildKanbanCard(Form form, string? code)
        {
            var id = form.Get("id");
            EnsureUnique(id, code, KanbanDeclaration(id));

            var metadata = new List<string>();
            var ticket = form.Get("ticket");
            if (ticket.Length > 0)
            {
                if (!TicketPattern.IsMatch(ticket)) throw new SnippetValidationException("ticket", TicketMessage);
                metadata.Add($"ticket: {ticket}");
            }
            var assigned = form.Get("assigned");
            if (assigned.Length > 0) metadata.Add($"assigned: '{KanbanMetadataValue(assigned)}'");
            var priority = form.Get("priority");
            if (priority.Length > 0) metadata.Add($"priority: '{priority}'");

            var card = $"  {id}[{KanbanTitle(form.Get("title"))}]";
            return metadata.Count == 0 ? card : card + "@{ " + string.Join(", ", metadata) + " }";
        }

        private static string KanbanTitle(string title) => title.Replace('[', '(').Replace(']', ')');

        private static string KanbanMetadataValue(string value) =>
            value.Replace('\'', '’').Replace('{', '(').Replace('}', ')');

        private static string BuildPacketRange(Form form, string? code)
        {
            var startText = form.Get("start");
            var start = startText.Length > 0 ? int.Parse(startText, CultureInfo.InvariantCulture) : ComputePacketNextBit(code);
            var bits = int.Parse(form.Get("bits"), CultureInfo.InvariantCulture);
            var label = form.Get("label").Replace('"', '\'');
            var end = (long)start + bits - 1;
            return bits == 1 ? $"{start}: \"{label}\"" : $"{start}-{end.ToString(CultureInfo.InvariantCulture)}: \"{label}\"";
        }

        private static string BuildBlock(Form form, string? code)
        {
            var id = form.Get("id");
            EnsureUnique(id, code, BlockDeclaration(id));
            var shape = BlockShapeDelimiters.First(s => s.Name == form.Get("shape"));
            var label = form.Get("label").Replace('"', '\'');
            var width = form.Get("width");
            return $"{id}{shape.Open}\"{label}\"{shape.Close}" + (width.Length > 0 ? ":" + width : string.Empty);
        }

        private static string BuildBlockArrow(Form form)
        {
            var label = form.Get("label").Replace('"', '\'');
            return label.Length == 0
                ? $"{form.Get("from")} --> {form.Get("to")}"
                : $"{form.Get("from")} -- \"{label}\" --> {form.Get("to")}";
        }

        private static string BuildTimelinePeriod(Form form)
        {
            var period = TimelineText(form, "period");
            var events = form.Get("events")
                .Split(';')
                .Select(e => e.Trim())
                .Where(e => e.Length > 0)
                .ToList();
            if (events.Count == 0) throw new SnippetValidationException("events", "Add at least one event");
            foreach (var e in events) CheckTimelineText(e, "events", "Events");
            return period + " : " + string.Join(" : ", events);
        }

        private static string TimelineText(Form form, string field)
        {
            var value = form.Get(field);
            CheckTimelineText(value, field, char.ToUpperInvariant(field[0]) + field.Substring(1));
            return value;
        }

        private static void CheckTimelineText(string value, string field, string label)
        {
            if (value.Contains(':') || value.Contains('#')) throw new SnippetValidationException(field, $"{label} can't contain ':' or '#'");
        }

        /// <summary>A sankey CSV field: quoted (with <c>"</c> doubled) when it contains <c>,</c> or <c>"</c>.</summary>
        internal static string CsvField(string value) =>
            value.Contains(',') || value.Contains('"') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

        private static void EnsureUnique(string id, string? code, Regex declaration)
        {
            if (string.IsNullOrEmpty(code)) return;
            foreach (var line in MarkdownFenceScanner.SplitLines(code))
            {
                if (declaration.IsMatch(line)) throw new SnippetValidationException("id", $"'{id}' already exists in this diagram");
            }
        }

        private static Regex ArchitectureDeclaration(string id) =>
            new(@"^\s*(?:service|group|junction)\s+" + Regex.Escape(id) + @"(?=[\s(\[]|$)", RegexOptions.CultureInvariant, RegexTimeout);

        private static Regex KanbanDeclaration(string id) =>
            new(@"^\s*" + Regex.Escape(id) + @"\s*(?:\[|\(|@\{|$)", RegexOptions.CultureInvariant, RegexTimeout);

        /// <summary>A block id declared on a line (a node token or <c>block:id</c>), ignoring arrow lines.</summary>
        private static Regex BlockDeclaration(string id) =>
            new(@"^(?!.*--)(?:.*\s)?(?:block:)?" + Regex.Escape(id) + @"(?=[\[({>:\s]|$)", RegexOptions.CultureInvariant, RegexTimeout);

        /// <summary>
        /// The next free bit of a packet diagram: the maximum over <c>start[-end]:</c> lines of
        /// <c>(end ?? start) + 1</c>, where <c>+N:</c> lines advance a running counter; 0 when none.
        /// </summary>
        public static int ComputePacketNextBit(string? code)
        {
            if (string.IsNullOrEmpty(code)) return 0;
            try
            {
                long next = 0;
                long best = 0;
                foreach (var line in MarkdownFenceScanner.SplitLines(code))
                {
                    var absolute = PacketAbsoluteLine.Match(line);
                    if (absolute.Success)
                    {
                        if (!long.TryParse(absolute.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var start)) continue;
                        var end = start;
                        if (absolute.Groups[2].Success && long.TryParse(absolute.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedEnd))
                        {
                            end = parsedEnd;
                        }
                        next = end + 1;
                        best = System.Math.Max(best, next);
                        continue;
                    }

                    var relative = PacketRelativeLine.Match(line);
                    if (relative.Success && long.TryParse(relative.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                    {
                        next += count;
                        best = System.Math.Max(best, next);
                    }
                }
                return (int)System.Math.Min(best, int.MaxValue);
            }
            catch (RegexMatchTimeoutException)
            {
                return 0;
            }
        }

        /// <summary>
        /// A minimal diagram: the header keyword of <paramref name="kind"/> and the snippet lines,
        /// indented by 4 spaces (2 for kanban; none for packet and sankey, whose rows are not
        /// indented). Uses LF line endings and ends with a newline.
        /// </summary>
        public static string WrapAsDiagram(StudioDiagramKind kind, string snippetCode)
        {
            var indent = kind switch
            {
                StudioDiagramKind.Packet or StudioDiagramKind.Sankey => string.Empty,
                StudioDiagramKind.Kanban => "  ",
                _ => "    "
            };
            var lines = MarkdownFenceScanner.SplitLines(snippetCode).ToList();
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1])) lines.RemoveAt(lines.Count - 1);
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0])) lines.RemoveAt(0);

            var body = lines.Select(l => string.IsNullOrWhiteSpace(l) ? string.Empty : indent + l);
            return string.Join("\n", new[] { GetHeaderKeyword(kind) }.Concat(body)) + "\n";
        }

        #endregion

        private static string[] SplitQuery(string? query) =>
            (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        private static bool MatchesAll(string[] terms, IEnumerable<string> fields)
        {
            if (terms.Length == 0) return true;
            var list = fields.Where(f => !string.IsNullOrEmpty(f)).ToList();
            return terms.All(term => list.Any(f => f.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }
    }
}
