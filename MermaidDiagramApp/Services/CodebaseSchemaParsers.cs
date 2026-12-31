using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary>An ER entity: a Prisma model or SQL table. <see cref="Name"/> is the original (unsanitized) name.</summary>
internal sealed class ErEntity
{
    public ErEntity(string name)
    {
        Name = name;
    }

    public string Name { get; }
    public List<ErAttribute> Attributes { get; } = new();
}

/// <summary>An attribute row: raw type, name and "PK" / "FK" / "UK" keys (comma-joined, may be empty).</summary>
internal sealed record ErAttribute(string Type, string Name, string Keys);

/// <summary><c>Parent Cardinality Child : "Label"</c>, e.g. <c>User ||--o{ Post : "author"</c>.</summary>
internal sealed record ErRelationship(string Parent, string Child, string Cardinality, string Label);

/// <summary>Everything the ER emitter draws.</summary>
internal sealed class ErModel
{
    public List<ErEntity> Entities { get; } = new();
    public List<ErRelationship> Relationships { get; } = new();
    public int PrismaModelCount { get; set; }
    public int SqlTableCount { get; set; }
}

internal sealed record PrismaFieldDecl(string Name, string Type, bool IsList, bool IsOptional, string Attributes);

internal sealed record PrismaModelDecl(string Name, IReadOnlyList<PrismaFieldDecl> Fields, IReadOnlyList<string> BlockAttributes);

internal sealed record PrismaParseResult(IReadOnlyList<PrismaModelDecl> Models, IReadOnlyList<string> Enums);

internal sealed record SqlColumnDecl(string Name, string Type);

internal sealed record SqlForeignKey(string Table, IReadOnlyList<string> Columns, string ReferencedTable);

internal sealed class SqlTableDecl
{
    public SqlTableDecl(string name)
    {
        Name = name;
    }

    /// <summary>Unquoted, schema-qualified as written ("public.users").</summary>
    public string Name { get; }
    public List<SqlColumnDecl> Columns { get; } = new();
    public List<string> PrimaryKey { get; } = new();
    public List<string> UniqueColumns { get; } = new();
    public List<SqlForeignKey> ForeignKeys { get; } = new();
}

/// <summary>What one .sql file declares: tables plus <c>ALTER TABLE … ADD FOREIGN KEY</c> constraints.</summary>
internal sealed class SqlSchemaFragment
{
    public List<SqlTableDecl> Tables { get; } = new();
    public List<SqlForeignKey> AlterForeignKeys { get; } = new();
}

/// <summary>Prisma schema and SQL DDL → <see cref="ErModel"/>. Comments and strings are blanked first.</summary>
internal static class CodebaseSchemaParsers
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    /// <summary>One identifier part: "q", `q`, [q] or bare.</summary>
    private const string IdentPart = @"(?:""[^""\r\n]+""|`[^`\r\n]+`|\[[^\]\r\n]+\]|[A-Za-z_][\w$]*)";
    private const string QualifiedIdent = IdentPart + @"(?:\s*\.\s*" + IdentPart + @")*";

    private static readonly Regex PrismaBlockRegex = new(@"(?m)^[ \t]*(?<kind>model|enum|view|type)\s+(?<name>[A-Za-z_]\w*)\s*\{", Options);
    private static readonly Regex PrismaFieldRegex = new(@"^(?<name>[A-Za-z_]\w*)\s+(?<type>[A-Za-z_][\w.]*)(?<list>\[\])?(?<optional>\?)?\s*(?<attrs>.*)$", Options);
    private static readonly Regex PrismaFieldsListRegex = new(@"\bfields\s*:\s*\[(?<list>[^\]]*)\]", Options);

    private static readonly Regex CreateTableRegex = new(
        @"\bCREATE\s+(?:OR\s+REPLACE\s+)?(?:(?:GLOBAL|LOCAL)\s+)?(?:(?:TEMP|TEMPORARY|UNLOGGED|VIRTUAL)\s+)?TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?(?<name>" + QualifiedIdent + @")\s*\(",
        Options | RegexOptions.IgnoreCase);

    private static readonly Regex AlterForeignKeyRegex = new(
        @"\bALTER\s+TABLE\s+(?:ONLY\s+)?(?:IF\s+EXISTS\s+)?(?<table>" + QualifiedIdent + @")\s+ADD\s+(?:CONSTRAINT\s+" + IdentPart + @"\s+)?FOREIGN\s+KEY\s*\((?<cols>[^)]*)\)\s*REFERENCES\s+(?<ref>" + QualifiedIdent + @")",
        Options | RegexOptions.IgnoreCase);

    private static readonly Regex InlineReferencesRegex = new(@"\bREFERENCES\s+(?<ref>" + QualifiedIdent + @")", Options | RegexOptions.IgnoreCase);
    private static readonly Regex TableForeignKeyRegex = new(@"^FOREIGN\s+KEY\s*\((?<cols>[^)]*)\)\s*REFERENCES\s+(?<ref>" + QualifiedIdent + @")", Options | RegexOptions.IgnoreCase);
    private static readonly Regex TablePrimaryKeyRegex = new(@"^PRIMARY\s+KEY\s*(?:\w+\s*)?\((?<cols>[^)]*)\)", Options | RegexOptions.IgnoreCase);
    private static readonly Regex TableUniqueRegex = new(@"^UNIQUE\s*(?:(?:KEY|INDEX)\s*)?(?:" + IdentPart + @"\s*)?\((?<cols>[^)]*)\)", Options | RegexOptions.IgnoreCase);
    private static readonly Regex ConstraintPrefixRegex = new(@"^CONSTRAINT\s+" + IdentPart + @"\s+", Options | RegexOptions.IgnoreCase);
    private static readonly Regex SkippedTableItemRegex = new(@"^(?:KEY|INDEX|CHECK|EXCLUDE|FULLTEXT|SPATIAL|LIKE|PERIOD)\b", Options | RegexOptions.IgnoreCase);
    private static readonly Regex ColumnRegex = new(@"^(?<name>" + IdentPart + @")\s*(?<type>[A-Za-z_][\w]*(?:\s*\([^)]*\))?(?:\s*\[\s*\])?)?", Options);

    private static readonly Dictionary<string, string> PrismaScalarTypes = new(StringComparer.Ordinal)
    {
        ["String"] = "string",
        ["Int"] = "int",
        ["Float"] = "float",
        ["Boolean"] = "boolean",
        ["DateTime"] = "datetime",
        ["Json"] = "json",
        ["Decimal"] = "decimal",
        ["BigInt"] = "bigint",
        ["Bytes"] = "bytes",
    };

    // ------------------------------------------------------------------ Prisma

    /// <summary><c>model</c> blocks (fields + @@ block attributes) and <c>enum</c> names.</summary>
    public static PrismaParseResult ParsePrisma(string text)
    {
        text ??= string.Empty;
        var blanked = CodebaseLexers.BlankCLike(text);
        var braces = CodebaseLexers.MatchBraces(blanked);
        var models = new List<PrismaModelDecl>();
        var enums = new List<string>();

        foreach (Match m in PrismaBlockRegex.Matches(blanked))
        {
            var kind = m.Groups["kind"].Value;
            var name = m.Groups["name"].Value;
            if (kind == "enum") { enums.Add(name); continue; }
            if (kind != "model") continue;

            var open = m.Index + m.Length - 1;
            var close = braces[open] < 0 ? blanked.Length : braces[open];
            var fields = new List<PrismaFieldDecl>();
            var blockAttributes = new List<string>();
            var lineStart = open + 1;
            while (lineStart < close)
            {
                var lineEnd = blanked.IndexOf('\n', lineStart);
                if (lineEnd < 0 || lineEnd > close) lineEnd = close;
                // Structure from the blanked line, attribute text (relation names) from the original.
                var codeLine = blanked.Substring(lineStart, lineEnd - lineStart).Trim();
                var originalLine = text.Substring(lineStart, lineEnd - lineStart);
                lineStart = lineEnd + 1;

                if (codeLine.Length == 0) continue;
                if (codeLine.StartsWith("@@", StringComparison.Ordinal))
                {
                    blockAttributes.Add(StripLineComment(originalLine).Trim());
                    continue;
                }

                var field = PrismaFieldRegex.Match(codeLine);
                if (!field.Success) continue;
                var attrsOffset = originalLine.Length - originalLine.TrimStart().Length + field.Groups["attrs"].Index;
                var attrs = attrsOffset < originalLine.Length ? StripLineComment(originalLine.Substring(attrsOffset)).Trim() : string.Empty;
                fields.Add(new PrismaFieldDecl(field.Groups["name"].Value, field.Groups["type"].Value, field.Groups["list"].Success, field.Groups["optional"].Success, attrs));
            }

            models.Add(new PrismaModelDecl(name, fields, blockAttributes));
        }

        return new PrismaParseResult(models, enums);
    }

    private static string StripLineComment(string line)
    {
        // Only used on single attribute lines; a "//" inside a quoted relation name is not expected.
        var inString = false;
        for (var i = 0; i < line.Length - 1; i++)
        {
            if (line[i] == '"') inString = !inString;
            if (!inString && line[i] == '/' && line[i + 1] == '/') return line.Substring(0, i);
        }

        return line;
    }

    /// <summary>Entities from models (scalar fields as attributes) and relationships from relation fields.</summary>
    internal static void AddPrismaModels(ErModel model, IReadOnlyList<PrismaModelDecl> declarations)
    {
        var models = new Dictionary<string, PrismaModelDecl>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            if (!models.ContainsKey(declaration.Name)) models[declaration.Name] = declaration;
        }

        model.PrismaModelCount += models.Count;

        foreach (var declaration in models.Values)
        {
            var compositeIds = BlockAttributeColumns(declaration.BlockAttributes, "@@id");
            var singleUniques = BlockAttributeLists(declaration.BlockAttributes, "@@unique").Where(l => l.Count == 1).Select(l => l[0]).ToHashSet(StringComparer.Ordinal);
            var foreignKeys = declaration.Fields
                .SelectMany(f => FieldsList(f.Attributes))
                .ToHashSet(StringComparer.Ordinal);

            var entity = new ErEntity(declaration.Name);
            foreach (var field in declaration.Fields)
            {
                if (models.ContainsKey(field.Type)) continue; // Relation field.
                var keys = new List<string>();
                if (Regex.IsMatch(field.Attributes, @"@id\b") || compositeIds.Contains(field.Name)) keys.Add("PK");
                if (foreignKeys.Contains(field.Name)) keys.Add("FK");
                if (Regex.IsMatch(field.Attributes, @"@unique\b") || singleUniques.Contains(field.Name)) keys.Add("UK");
                var type = PrismaScalarTypes.TryGetValue(field.Type, out var mapped) ? mapped : "string";
                entity.Attributes.Add(new ErAttribute(type, field.Name, string.Join(", ", keys)));
            }

            model.Entities.Add(entity);
        }

        var emitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in models.Values)
        {
            foreach (var field in declaration.Fields)
            {
                if (!models.TryGetValue(field.Type, out var target)) continue;
                var relationName = RelationName(field.Attributes);
                var holdsForeignKey = FieldsList(field.Attributes).Count > 0;
                var back = target.Fields.FirstOrDefault(f =>
                    f.Type == declaration.Name
                    && !(target.Name == declaration.Name && f.Name == field.Name)
                    && RelationName(f.Attributes) == relationName);

                if (holdsForeignKey)
                {
                    // One row per pair and field, from the side that holds @relation(fields: …).
                    var cardinality = back == null || back.IsList ? "||--o{" : back.IsOptional ? "||--o|" : "||--||";
                    if (emitted.Add($"{target.Name}|{declaration.Name}|{field.Name}"))
                    {
                        model.Relationships.Add(new ErRelationship(target.Name, declaration.Name, cardinality, field.Name));
                    }
                }
                else if (field.IsList && back != null && back.IsList && FieldsList(back.Attributes).Count == 0)
                {
                    // Implicit many-to-many: drawn once, from the ordinally smaller (model, field).
                    var mine = declaration.Name + "." + field.Name;
                    var theirs = target.Name + "." + back.Name;
                    if (string.CompareOrdinal(mine, theirs) <= 0 && emitted.Add($"{declaration.Name}|{target.Name}|{field.Name}"))
                    {
                        model.Relationships.Add(new ErRelationship(declaration.Name, target.Name, "}o--o{", field.Name));
                    }
                }
            }
        }
    }

    private static string? RelationName(string attributes)
    {
        var relation = Regex.Match(attributes, @"@relation\s*\((?<args>[^)]*)\)");
        if (!relation.Success) return null;
        var named = Regex.Match(relation.Groups["args"].Value, @"^\s*""(?<name>[^""]*)""|\bname\s*:\s*""(?<name>[^""]*)""");
        return named.Success ? named.Groups["name"].Value : null;
    }

    private static List<string> FieldsList(string attributes)
    {
        var relation = Regex.Match(attributes, @"@relation\s*\((?<args>[^)]*)\)");
        if (!relation.Success) return new List<string>();
        var fields = PrismaFieldsListRegex.Match(relation.Groups["args"].Value);
        return fields.Success ? SplitNames(fields.Groups["list"].Value) : new List<string>();
    }

    private static HashSet<string> BlockAttributeColumns(IEnumerable<string> blockAttributes, string attribute) =>
        BlockAttributeLists(blockAttributes, attribute).SelectMany(l => l).ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<List<string>> BlockAttributeLists(IEnumerable<string> blockAttributes, string attribute)
    {
        foreach (var line in blockAttributes)
        {
            var m = Regex.Match(line, "^" + Regex.Escape(attribute) + @"\s*\(\s*(?:fields\s*:\s*)?\[(?<list>[^\]]*)\]");
            if (m.Success) yield return SplitNames(m.Groups["list"].Value);
        }
    }

    private static List<string> SplitNames(string list) =>
        list.Split(',')
            .Select(s => Regex.Match(s.Trim(), @"^[A-Za-z_]\w*").Value)
            .Where(s => s.Length > 0)
            .ToList();

    // ------------------------------------------------------------------ SQL

    /// <summary>CREATE TABLE (columns, inline and table-level keys) and ALTER TABLE … ADD FOREIGN KEY.</summary>
    public static SqlSchemaFragment ParseSql(string text)
    {
        var blanked = CodebaseLexers.BlankSql(text ?? string.Empty);
        var fragment = new SqlSchemaFragment();

        foreach (Match m in CreateTableRegex.Matches(blanked))
        {
            var open = m.Index + m.Length - 1;
            var close = CodebaseTypeParsers.FindClosing(blanked, open, '(', ')');
            if (close < 0) continue;

            var table = new SqlTableDecl(UnquoteQualified(m.Groups["name"].Value));
            foreach (var rawItem in CodebaseTypeParsers.SplitTopLevel(blanked.Substring(open + 1, close - open - 1), ','))
            {
                ParseTableItem(table, Regex.Replace(rawItem, @"\s+", " ").Trim());
            }

            fragment.Tables.Add(table);
        }

        foreach (Match m in AlterForeignKeyRegex.Matches(blanked))
        {
            var columns = SplitIdentifiers(m.Groups["cols"].Value);
            if (columns.Count == 0) continue;
            fragment.AlterForeignKeys.Add(new SqlForeignKey(UnquoteQualified(m.Groups["table"].Value), columns, UnquoteQualified(m.Groups["ref"].Value)));
        }

        return fragment;
    }

    private static void ParseTableItem(SqlTableDecl table, string item)
    {
        if (item.Length == 0) return;
        item = ConstraintPrefixRegex.Replace(item, string.Empty);

        var pk = TablePrimaryKeyRegex.Match(item);
        if (pk.Success)
        {
            foreach (var key in SplitIdentifiers(pk.Groups["cols"].Value))
            {
                if (!table.PrimaryKey.Contains(key, StringComparer.OrdinalIgnoreCase)) table.PrimaryKey.Add(key);
            }

            return;
        }

        var fk = TableForeignKeyRegex.Match(item);
        if (fk.Success)
        {
            var columns = SplitIdentifiers(fk.Groups["cols"].Value);
            if (columns.Count > 0) table.ForeignKeys.Add(new SqlForeignKey(table.Name, columns, UnquoteQualified(fk.Groups["ref"].Value)));
            return;
        }

        var unique = TableUniqueRegex.Match(item);
        if (unique.Success)
        {
            var columns = SplitIdentifiers(unique.Groups["cols"].Value);
            if (columns.Count == 1) table.UniqueColumns.Add(columns[0]);
            return;
        }

        if (SkippedTableItemRegex.IsMatch(item)) return;

        var column = ColumnRegex.Match(item);
        if (!column.Success) return;
        var name = Unquote(column.Groups["name"].Value);
        var type = column.Groups["type"].Success ? column.Groups["type"].Value : string.Empty;
        // A keyword right after the name means the type was omitted (SQLite).
        if (Regex.IsMatch(type, @"^(?:PRIMARY|NOT|NULL|REFERENCES|UNIQUE|DEFAULT|CHECK|CONSTRAINT)\b", RegexOptions.IgnoreCase)) type = string.Empty;
        table.Columns.Add(new SqlColumnDecl(name, type));

        var rest = item.Substring(column.Length);
        if (Regex.IsMatch(rest, @"\bPRIMARY\s+KEY\b", RegexOptions.IgnoreCase) && !table.PrimaryKey.Contains(name, StringComparer.OrdinalIgnoreCase)) table.PrimaryKey.Add(name);
        if (Regex.IsMatch(rest, @"\bUNIQUE\b", RegexOptions.IgnoreCase)) table.UniqueColumns.Add(name);
        var references = InlineReferencesRegex.Match(rest);
        if (references.Success) table.ForeignKeys.Add(new SqlForeignKey(table.Name, new[] { name }, UnquoteQualified(references.Groups["ref"].Value)));
    }

    /// <summary>Tables as entities and foreign keys as relationships (only between tables found in the scan).</summary>
    internal static void AddSqlTables(ErModel model, IEnumerable<SqlSchemaFragment> fragments)
    {
        var tables = new List<SqlTableDecl>();
        var byName = new Dictionary<string, SqlTableDecl>(StringComparer.OrdinalIgnoreCase);
        var alterKeys = new List<SqlForeignKey>();
        foreach (var fragment in fragments)
        {
            foreach (var table in fragment.Tables)
            {
                if (byName.ContainsKey(table.Name)) continue; // First CREATE wins (later migrations may recreate).
                byName[table.Name] = table;
                tables.Add(table);
            }

            alterKeys.AddRange(fragment.AlterForeignKeys);
        }

        model.SqlTableCount += tables.Count;

        SqlTableDecl? Find(string name)
        {
            if (byName.TryGetValue(name, out var exact)) return exact;
            var last = LastPart(name);
            return tables.FirstOrDefault(t => string.Equals(LastPart(t.Name), last, StringComparison.OrdinalIgnoreCase));
        }

        var foreignKeys = tables.SelectMany(t => t.ForeignKeys).Concat(alterKeys).ToList();
        foreach (var table in tables)
        {
            var fkColumns = foreignKeys.Where(k => Find(k.Table) == table).SelectMany(k => k.Columns).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var entity = new ErEntity(table.Name);
            foreach (var column in table.Columns)
            {
                var keys = new List<string>();
                if (table.PrimaryKey.Contains(column.Name, StringComparer.OrdinalIgnoreCase)) keys.Add("PK");
                if (fkColumns.Contains(column.Name)) keys.Add("FK");
                if (table.UniqueColumns.Contains(column.Name, StringComparer.OrdinalIgnoreCase)) keys.Add("UK");
                entity.Attributes.Add(new ErAttribute(column.Type.Length == 0 ? "string" : column.Type.ToLowerInvariant(), column.Name, string.Join(", ", keys)));
            }

            model.Entities.Add(entity);
        }

        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in foreignKeys)
        {
            var child = Find(key.Table);
            var parent = Find(key.ReferencedTable);
            if (child == null || parent == null) continue;

            // A foreign key that is also unique (or the whole primary key) is one-to-one.
            var isUnique = (key.Columns.Count == 1 && child.UniqueColumns.Contains(key.Columns[0], StringComparer.OrdinalIgnoreCase))
                || (child.PrimaryKey.Count == key.Columns.Count && key.Columns.All(c => child.PrimaryKey.Contains(c, StringComparer.OrdinalIgnoreCase)));
            var label = string.Join(", ", key.Columns);
            if (emitted.Add($"{parent.Name}|{child.Name}|{label}"))
            {
                model.Relationships.Add(new ErRelationship(parent.Name, child.Name, isUnique ? "||--o|" : "||--o{", label));
            }
        }
    }

    /// <summary>Merges every Prisma and SQL source of a scan (in path order) into one model.</summary>
    public static ErModel BuildErModel(IEnumerable<CodebaseSourceFile> sources)
    {
        var list = sources.ToList();
        var model = new ErModel();
        AddPrismaModels(model, list.SelectMany(s => s.PrismaModels).ToList());

        var existing = model.Entities.Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sqlModel = new ErModel();
        AddSqlTables(sqlModel, list.Where(s => s.Sql != null).Select(s => s.Sql!));
        model.SqlTableCount = sqlModel.SqlTableCount;
        model.Entities.AddRange(sqlModel.Entities.Where(e => !existing.Contains(e.Name)));
        model.Relationships.AddRange(sqlModel.Relationships);
        return model;
    }

    private static List<string> SplitIdentifiers(string list) =>
        list.Split(',')
            .Select(s => Regex.Match(s.Trim(), "^" + IdentPart).Value)
            .Where(s => s.Length > 0)
            .Select(Unquote)
            .ToList();

    private static string UnquoteQualified(string name) =>
        string.Join(".", Regex.Matches(name, IdentPart).Select(m => Unquote(m.Value)));

    private static string Unquote(string part)
    {
        if (part.Length >= 2 && ((part[0] == '"' && part[^1] == '"') || (part[0] == '`' && part[^1] == '`') || (part[0] == '[' && part[^1] == ']')))
        {
            return part.Substring(1, part.Length - 2);
        }

        return part;
    }

    private static string LastPart(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name.Substring(dot + 1);
    }
}
