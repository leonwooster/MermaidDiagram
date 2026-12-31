using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A Mermaid template the user can insert: one of the built-in starters or a custom snippet
    /// saved by the user. <paramref name="Content"/> is raw Mermaid syntax (no Markdown fence).
    /// </summary>
    public sealed record MermaidSnippet(
        string Id,
        string Title,
        string Category,
        string Description,
        string Content,
        bool IsBuiltIn);

    /// <summary>
    /// Built-in Mermaid starter templates plus the user's own snippets, persisted in
    /// <c>snippets.json</c> in the local data folder. Never throws on a missing, unreadable or
    /// corrupt file: the library then holds just the built-ins (an unparseable file is kept as
    /// <c>snippets.json.corrupt</c> so the next save doesn't destroy it).
    /// </summary>
    public sealed class SnippetLibraryService
    {
        public const string FileName = "snippets.json";
        public const string BuiltInIdPrefix = "builtin-";
        public const string CustomIdPrefix = "custom-";
        public const string DefaultCustomCategory = "Custom";

        private const int FileFormatVersion = 1;

        /// <summary>A Markdown code fence opener/closer line (``` or ~~~, optional info string).</summary>
        private static readonly Regex FenceLine = new(@"^[ ]{0,3}(?<fence>`{3,}|~{3,})(?<info>[^`]*)$", RegexOptions.Compiled);

        private readonly object _gate = new();
        private readonly Func<string> _newId;
        private List<MermaidSnippet>? _customSnippets;

        /// <summary>Uses <c>snippets.json</c> in the app's local data folder.</summary>
        public SnippetLibraryService()
            : this(Path.Combine(AppEnvironment.LocalDataPath, FileName))
        {
        }

        /// <summary>
        /// Uses an explicit file, or <c>snippets.json</c> inside an explicit directory (tests point
        /// this at a temp folder). <paramref name="idGenerator"/> makes custom snippet ids predictable.
        /// </summary>
        public SnippetLibraryService(string filePathOrDirectory, Func<string>? idGenerator = null)
        {
            if (string.IsNullOrWhiteSpace(filePathOrDirectory))
            {
                throw new ArgumentException("A snippets file or folder path is required.", nameof(filePathOrDirectory));
            }

            FilePath = Path.GetExtension(filePathOrDirectory).Equals(".json", StringComparison.OrdinalIgnoreCase)
                ? filePathOrDirectory
                : Path.Combine(filePathOrDirectory, FileName);
            _newId = idGenerator ?? (() => CustomIdPrefix + Guid.NewGuid().ToString("N"));
        }

        public string FilePath { get; }

        /// <summary>The eight starter templates, in menu order.</summary>
        public static IReadOnlyList<MermaidSnippet> BuiltInSnippets { get; } = CreateBuiltIns();

        /// <summary>Built-ins first (menu order), then custom snippets in the order they were saved.</summary>
        public IReadOnlyList<MermaidSnippet> GetAllSnippets()
        {
            lock (_gate)
            {
                return BuiltInSnippets.Concat(EnsureLoaded()).ToList();
            }
        }

        /// <summary>The user's saved snippets only.</summary>
        public IReadOnlyList<MermaidSnippet> GetCustomSnippets()
        {
            lock (_gate)
            {
                return EnsureLoaded().ToList();
            }
        }

        /// <summary>
        /// Snippets whose title, category, description or content contains every word of
        /// <paramref name="query"/> (case-insensitive). An empty query returns everything.
        /// </summary>
        public IReadOnlyList<MermaidSnippet> Search(string? query)
        {
            var all = GetAllSnippets();
            var terms = (query ?? string.Empty)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length == 0) return all;

            return all.Where(snippet => terms.All(term => Matches(snippet, term))).ToList();
        }

        /// <summary>
        /// Adds a custom snippet and writes the library to disk. The snippet is kept for this
        /// session even if the write fails. Markdown fences around <paramref name="content"/> are
        /// removed so snippets are always stored as raw Mermaid.
        /// </summary>
        public MermaidSnippet SaveCustomSnippet(string title, string category, string description, string content)
        {
            if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A snippet title is required.", nameof(title));

            var mermaid = StripFence(NormalizeNewLines(content ?? string.Empty)).Trim('\n');
            if (string.IsNullOrWhiteSpace(mermaid)) throw new ArgumentException("Snippet content is required.", nameof(content));

            lock (_gate)
            {
                var custom = EnsureLoaded();
                var snippet = new MermaidSnippet(
                    UniqueId(custom),
                    title.Trim(),
                    string.IsNullOrWhiteSpace(category) ? DefaultCustomCategory : category.Trim(),
                    description?.Trim() ?? string.Empty,
                    mermaid,
                    IsBuiltIn: false);
                custom.Add(snippet);
                Persist(custom);
                return snippet;
            }
        }

        /// <summary>Removes a custom snippet. False for built-ins and unknown ids.</summary>
        public bool DeleteCustomSnippet(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            lock (_gate)
            {
                var custom = EnsureLoaded();
                var index = custom.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
                if (index < 0) return false;

                custom.RemoveAt(index);
                Persist(custom);
                return true;
            }
        }

        /// <summary>Re-reads <c>snippets.json</c> (e.g. after another instance changed it).</summary>
        public void Reload()
        {
            lock (_gate)
            {
                _customSnippets = null;
                EnsureLoaded();
            }
        }

        /// <summary>
        /// Text to insert into the editor: a fenced <c>```mermaid</c> block (with a trailing
        /// newline) for Markdown documents, raw Mermaid for .mmd files. Content that is already
        /// fenced is unwrapped first, so it is never double-fenced. Uses \n line endings.
        /// </summary>
        public static string FormatForInsertion(MermaidSnippet snippet, bool isMarkdownDocument)
        {
            if (snippet == null) throw new ArgumentNullException(nameof(snippet));

            var mermaid = StripFence(NormalizeNewLines(snippet.Content)).Trim('\n');
            if (!isMarkdownDocument) return mermaid + "\n";

            // A fence longer than any backtick run at the start of a content line can't be closed early
            var longestInner = mermaid.Split('\n')
                .Select(line => line.TrimStart(' '))
                .Select(line => line.TakeWhile(c => c == '`').Count())
                .DefaultIfEmpty(0)
                .Max();
            var fence = new string('`', System.Math.Max(3, longestInner + 1));
            return $"{fence}mermaid\n{mermaid}\n{fence}\n";
        }

        /// <summary>
        /// Removes one surrounding Markdown code fence (``` or ~~~, any info string) from
        /// <paramref name="content"/>; returns the text unchanged when it is not fenced.
        /// </summary>
        public static string StripFence(string content)
        {
            if (string.IsNullOrEmpty(content)) return string.Empty;

            var lines = NormalizeNewLines(content).Trim('\n').Split('\n');
            if (lines.Length < 2) return content;

            var open = FenceLine.Match(lines[0].TrimEnd());
            if (!open.Success) return content;

            var openFence = open.Groups["fence"].Value;
            var last = lines[^1].Trim();
            var closes = last.Length >= openFence.Length
                && last.All(c => c == openFence[0]);
            if (!closes) return content;

            return string.Join("\n", lines.Skip(1).Take(lines.Length - 2));
        }

        #region Disk

        private List<MermaidSnippet> EnsureLoaded()
        {
            return _customSnippets ??= LoadFromDisk();
        }

        private List<MermaidSnippet> LoadFromDisk()
        {
            string json;
            try
            {
                if (!File.Exists(FilePath)) return new List<MermaidSnippet>();
                json = File.ReadAllText(FilePath, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
            {
                System.Diagnostics.Debug.WriteLine($"Snippets file unreadable: {ex.Message}");
                return new List<MermaidSnippet>();
            }

            if (TryParse(json, out var snippets)) return snippets;

            BackUpCorruptFile();
            return new List<MermaidSnippet>();
        }

        private bool Persist(IReadOnlyList<MermaidSnippet> custom)
        {
            var tempPath = FilePath + ".tmp";
            try
            {
                var directory = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                File.WriteAllText(tempPath, Serialize(custom), new UTF8Encoding(false));
                File.Move(tempPath, FilePath, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save snippets: {ex.Message}");
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
                return false;
            }
        }

        private void BackUpCorruptFile()
        {
            try
            {
                File.Move(FilePath, FilePath + ".corrupt", overwrite: true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Could not back up corrupt snippets file: {ex.Message}");
            }
        }

        #endregion

        #region JSON

        /// <summary>Serializes custom snippets as <c>{ "version": 1, "snippets": [ ... ] }</c>.</summary>
        internal static string Serialize(IEnumerable<MermaidSnippet> custom)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", FileFormatVersion);
                writer.WriteStartArray("snippets");
                foreach (var snippet in custom.Where(s => !s.IsBuiltIn))
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", snippet.Id);
                    writer.WriteString("title", snippet.Title);
                    writer.WriteString("category", snippet.Category);
                    writer.WriteString("description", snippet.Description);
                    writer.WriteString("content", snippet.Content);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>
        /// Reads custom snippets. Accepts the versioned object or a bare array. Entries without a
        /// title or content are skipped; missing/duplicate/built-in ids are replaced. False only
        /// when the text isn't usable JSON of either shape.
        /// </summary>
        internal static bool TryParse(string? json, out List<MermaidSnippet> snippets)
        {
            snippets = new List<MermaidSnippet>();
            if (string.IsNullOrWhiteSpace(json)) return false;

            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });

                var root = document.RootElement;
                JsonElement items;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    items = root;
                }
                else if (root.ValueKind == JsonValueKind.Object
                    && TryGetProperty(root, "snippets", out items)
                    && items.ValueKind == JsonValueKind.Array)
                {
                    // versioned format
                }
                else
                {
                    return false;
                }

                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    var title = ReadString(item, "title");
                    var content = ReadString(item, "content");
                    if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(content)) continue;

                    var id = ReadString(item, "id");
                    if (string.IsNullOrWhiteSpace(id)
                        || id.StartsWith(BuiltInIdPrefix, StringComparison.Ordinal)
                        || !ids.Add(id))
                    {
                        id = CustomIdPrefix + Guid.NewGuid().ToString("N");
                        ids.Add(id);
                    }

                    var category = ReadString(item, "category");
                    snippets.Add(new MermaidSnippet(
                        id,
                        title.Trim(),
                        string.IsNullOrWhiteSpace(category) ? DefaultCustomCategory : category.Trim(),
                        ReadString(item, "description")?.Trim() ?? string.Empty,
                        NormalizeNewLines(content),
                        IsBuiltIn: false));
                }

                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        private static string? ReadString(JsonElement element, string name) =>
            TryGetProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        #endregion

        private string UniqueId(IReadOnlyCollection<MermaidSnippet> existing)
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                var id = _newId();
                if (!string.IsNullOrWhiteSpace(id)
                    && !id.StartsWith(BuiltInIdPrefix, StringComparison.Ordinal)
                    && existing.All(s => s.Id != id))
                {
                    return id;
                }
            }

            return CustomIdPrefix + Guid.NewGuid().ToString("N");
        }

        private static bool Matches(MermaidSnippet snippet, string term) =>
            snippet.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
            || snippet.Category.Contains(term, StringComparison.OrdinalIgnoreCase)
            || snippet.Description.Contains(term, StringComparison.OrdinalIgnoreCase)
            || snippet.Content.Contains(term, StringComparison.OrdinalIgnoreCase);

        private static string NormalizeNewLines(string text) =>
            text.Replace("\r\n", "\n").Replace('\r', '\n');

        private static IReadOnlyList<MermaidSnippet> CreateBuiltIns() => new[]
        {
            BuiltIn("sequence", "Sequence Diagram", "Interaction",
                "Messages exchanged between participants over time (API calls, auth flows).",
                """
                sequenceDiagram
                    autonumber
                    actor User
                    participant App
                    participant API
                    participant DB as Database
                    User->>App: Sign in
                    App->>API: POST /login
                    API->>DB: Look up user
                    DB-->>API: User record
                    alt Valid credentials
                        API-->>App: 200 OK + token
                        App-->>User: Welcome!
                    else Invalid credentials
                        API-->>App: 401 Unauthorized
                        App-->>User: Show error
                    end
                """),
            BuiltIn("flowchart", "Flowchart", "Process",
                "Steps, decisions and branches of a process or algorithm.",
                """
                flowchart TD
                    Start([Start]) --> Input[/Read input/]
                    Input --> Valid{Is it valid?}
                    Valid -- Yes --> Process[Process data]
                    Valid -- No --> Error[Show error]
                    Error --> Input
                    Process --> Save[(Save to database)]
                    Save --> Done([Done])
                """),
            BuiltIn("erd", "Entity Relationship Diagram (ERD)", "Data",
                "Database tables, their columns and relationships.",
                """
                erDiagram
                    CUSTOMER ||--o{ ORDER : places
                    ORDER ||--|{ ORDER_ITEM : contains
                    PRODUCT ||--o{ ORDER_ITEM : "ordered in"
                    CUSTOMER {
                        int id PK
                        string name
                        string email
                    }
                    ORDER {
                        int id PK
                        int customer_id FK
                        date created_at
                    }
                    ORDER_ITEM {
                        int order_id FK
                        int product_id FK
                        int quantity
                    }
                    PRODUCT {
                        int id PK
                        string name
                        decimal price
                    }
                """),
            BuiltIn("architecture-c4", "Architecture (C4 Context)", "Architecture",
                "C4 system context: people, your system and the external systems it talks to.",
                """
                C4Context
                    title System Context diagram for an Online Store
                    Person(customer, "Customer", "Buys products online")
                    System(store, "Online Store", "Lets customers browse and order products")
                    System_Ext(payments, "Payment Provider", "Processes card payments")
                    System_Ext(email, "Email Service", "Sends order confirmations")
                    Rel(customer, store, "Browses and orders", "HTTPS")
                    Rel(store, payments, "Charges cards", "REST")
                    Rel(store, email, "Sends emails", "SMTP")
                """),
            BuiltIn("gantt", "Gantt Chart", "Planning",
                "Project schedule with sections, tasks, dependencies and milestones.",
                """
                gantt
                    title Project Plan
                    dateFormat YYYY-MM-DD
                    axisFormat %b %d
                    section Design
                        Requirements      :done,    req, 2026-01-05, 5d
                        Mockups           :active,  ui,  after req, 7d
                    section Build
                        Implementation    :         dev, after ui, 14d
                        Testing           :         qa,  after dev, 7d
                    section Release
                        Launch            :milestone, after qa, 0d
                """),
            BuiltIn("state", "State Diagram", "Behavior",
                "States of an object or workflow and the events that move between them.",
                """
                stateDiagram-v2
                    [*] --> Draft
                    Draft --> InReview : submit
                    InReview --> Draft : request changes
                    InReview --> Approved : approve
                    Approved --> Published : publish
                    Published --> Archived : archive
                    Archived --> [*]
                """),
            BuiltIn("mindmap", "Mindmap", "Ideas",
                "Hierarchical brainstorm of ideas around a central topic.",
                """
                mindmap
                  root((Product Launch))
                    Marketing
                      Blog post
                      Social media
                    Engineering
                      Feature freeze
                      Release notes
                    Support
                      FAQ
                      Training
                """),
            BuiltIn("class", "Class Diagram", "Structure",
                "Classes, interfaces, members and their relationships.",
                """
                classDiagram
                    class Animal {
                        <<abstract>>
                        +string Name
                        +int Age
                        +MakeSound() string
                    }
                    class Dog {
                        +Fetch() void
                    }
                    class Cat {
                        +Purr() void
                    }
                    class Owner {
                        +string Name
                        +Adopt(Animal pet) void
                    }
                    Animal <|-- Dog
                    Animal <|-- Cat
                    Owner "1" --> "*" Animal : owns
                """)
        };

        private static MermaidSnippet BuiltIn(string key, string title, string category, string description, string content) =>
            new(BuiltInIdPrefix + key, title, category, description, NormalizeNewLines(content), IsBuiltIn: true);
    }
}
