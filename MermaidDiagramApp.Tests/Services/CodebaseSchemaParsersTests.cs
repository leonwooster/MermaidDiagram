using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Prisma and SQL DDL → ER model.</summary>
public class CodebaseSchemaParsersTests
{
    private static ErModel Prisma(string schema)
    {
        var model = new ErModel();
        CodebaseSchemaParsers.AddPrismaModels(model, CodebaseSchemaParsers.ParsePrisma(schema).Models);
        return model;
    }

    private static ErModel Sql(params string[] files)
    {
        var model = new ErModel();
        CodebaseSchemaParsers.AddSqlTables(model, files.Select(CodebaseSchemaParsers.ParseSql));
        return model;
    }

    private static ErAttribute Attribute(ErModel model, string entity, string name) =>
        model.Entities.Single(e => e.Name == entity).Attributes.Single(a => a.Name == name);

    [Fact]
    public void Prisma_OneToMany_FromTheSideHoldingFields()
    {
        var model = Prisma("""
            model User {
              id    Int    @id
              posts Post[]
            }
            model Post {
              id       Int  @id
              author   User @relation(fields: [authorId], references: [id])
              authorId Int
            }
            """);

        var relation = Assert.Single(model.Relationships);
        Assert.Equal(new ErRelationship("User", "Post", "||--o{", "author"), relation);
        Assert.Equal("FK", Attribute(model, "Post", "authorId").Keys);
        Assert.DoesNotContain(model.Entities.Single(e => e.Name == "User").Attributes, a => a.Name == "posts");
        Assert.Equal(2, model.PrismaModelCount);
    }

    [Theory]
    [InlineData("profile Profile?", "||--o|")]
    [InlineData("profile Profile", "||--||")]
    public void Prisma_OneToOne_CardinalityFromBackField(string backField, string expected)
    {
        var model = Prisma($$"""
            model User {
              id Int @id
              {{backField}}
            }
            model Profile {
              id     Int  @id
              user   User @relation(fields: [userId], references: [id])
              userId Int  @unique
            }
            """);

        Assert.Equal(expected, Assert.Single(model.Relationships).Cardinality);
        Assert.Equal("FK, UK", Attribute(model, "Profile", "userId").Keys);
    }

    [Fact]
    public void Prisma_CompositeIdAndScalarTypeMapping()
    {
        var model = Prisma("""
            enum Role { USER ADMIN }
            model PostTag {
              postId  Int
              tagId   Int
              created DateTime @default(now())
              score   Float
              meta    Json?
              big     BigInt
              role    Role
              blob    Bytes
              flag    Boolean
              price   Decimal
              @@id([postId, tagId])
            }
            """);

        var entity = Assert.Single(model.Entities);
        Assert.Equal("PK", Attribute(model, "PostTag", "postId").Keys);
        Assert.Equal("PK", Attribute(model, "PostTag", "tagId").Keys);
        Assert.Equal(
            new[] { "int", "int", "datetime", "float", "json", "bigint", "string", "bytes", "boolean", "decimal" },
            entity.Attributes.Select(a => a.Type));
    }

    [Fact]
    public void Prisma_NamedRelationsPairCorrectly_AndImplicitManyToManyIsDrawnOnce()
    {
        var model = Prisma("""
            model User {
              id      Int    @id
              written Post[] @relation("Author")
              edited  Post[] @relation("Editor")
              groups  Group[]
            }
            model Post {
              id       Int   @id
              author   User  @relation("Author", fields: [authorId], references: [id])
              authorId Int
              editor   User? @relation(name: "Editor", fields: [editorId], references: [id])
              editorId Int?
            }
            model Group {
              id    Int    @id
              users User[]
            }
            """);

        Assert.Equal(
            new[] { "User ||--o{ Post : author", "User ||--o{ Post : editor", "Group }o--o{ User : users" },
            model.Relationships.Select(r => $"{r.Parent} {r.Cardinality} {r.Child} : {r.Label}").OrderBy(s => s.Contains("Group")).ThenBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void Prisma_CommentsAndStringsDoNotCreateModels()
    {
        var result = CodebaseSchemaParsers.ParsePrisma("""
            // model Fake {
            /* model AlsoFake { id Int } */
            model Real {
              id   Int    @id
              note String @default("model Nope {")
            }
            """);

        Assert.Equal("Real", Assert.Single(result.Models).Name);
        Assert.Equal(2, result.Models[0].Fields.Count);
    }

    [Fact]
    public void Sql_InlineTableAndAlterForeignKeys()
    {
        var model = Sql(
            """
            CREATE TABLE customers (id INT PRIMARY KEY, email VARCHAR(255) UNIQUE NOT NULL);
            CREATE TABLE orders (
              id INT NOT NULL,
              customer_id INT NOT NULL REFERENCES customers(id),
              PRIMARY KEY (id)
            );
            CREATE TABLE order_lines (
              order_id INT,
              line_no INT,
              sku TEXT,
              CONSTRAINT pk_lines PRIMARY KEY (order_id, line_no),
              CONSTRAINT fk_order FOREIGN KEY (order_id) REFERENCES orders (id)
            );
            """,
            """
            CREATE TABLE products (sku TEXT PRIMARY KEY);
            ALTER TABLE ONLY order_lines ADD CONSTRAINT fk_sku FOREIGN KEY (sku) REFERENCES products (sku);
            """);

        Assert.Equal(4, model.SqlTableCount);
        Assert.Equal(
            new[] { "customers ||--o{ orders : customer_id", "orders ||--o{ order_lines : order_id", "products ||--o{ order_lines : sku" },
            model.Relationships.Select(r => $"{r.Parent} {r.Cardinality} {r.Child} : {r.Label}"));
        Assert.Equal("PK, FK", Attribute(model, "order_lines", "order_id").Keys);
        Assert.Equal("PK", Attribute(model, "order_lines", "line_no").Keys);
        Assert.Equal("FK", Attribute(model, "order_lines", "sku").Keys);
        Assert.Equal("UK", Attribute(model, "customers", "email").Keys);
        Assert.Equal("varchar(255)", Attribute(model, "customers", "email").Type);
    }

    [Fact]
    public void Sql_UniqueOrPrimaryForeignKeyIsOneToOne()
    {
        var model = Sql("""
            CREATE TABLE users (id INT PRIMARY KEY);
            CREATE TABLE profiles (user_id INT PRIMARY KEY REFERENCES users(id));
            CREATE TABLE avatars (id INT PRIMARY KEY, user_id INT UNIQUE, FOREIGN KEY (user_id) REFERENCES users(id));
            """);

        Assert.All(model.Relationships, r => Assert.Equal("||--o|", r.Cardinality));
        Assert.Equal(2, model.Relationships.Count);
    }

    [Fact]
    public void Sql_QuotedAndQualifiedIdentifiers()
    {
        var model = Sql("""
            CREATE TABLE IF NOT EXISTS "public"."Users" ("Id" INT PRIMARY KEY);
            CREATE TABLE `order items` (`user id` INT, FOREIGN KEY (`user id`) REFERENCES "Users"("Id"));
            CREATE TABLE [dbo].[Audit] ([Id] INT, [UserId] INT REFERENCES [public].[Users]([Id]));
            """);

        Assert.Equal(new[] { "public.Users", "order items", "dbo.Audit" }, model.Entities.Select(e => e.Name));
        Assert.Equal(new[] { "public.Users|order items|user id", "public.Users|dbo.Audit|UserId" }, model.Relationships.Select(r => $"{r.Parent}|{r.Child}|{r.Label}"));
    }

    [Fact]
    public void Sql_CommentsStringsAndFunctionBodiesAreIgnored()
    {
        var model = Sql("""
            -- CREATE TABLE fake_one (id INT);
            /* CREATE TABLE fake_two (id INT); */
            CREATE TABLE real_table (id INT, note TEXT DEFAULT 'CREATE TABLE fake_three (x INT)');
            CREATE FUNCTION f() RETURNS void AS $body$ BEGIN CREATE TABLE fake_four (id INT); END; $body$ LANGUAGE plpgsql;
            """);

        Assert.Equal("real_table", Assert.Single(model.Entities).Name);
        Assert.Equal(new[] { "id", "note" }, model.Entities[0].Attributes.Select(a => a.Name));
    }

    [Fact]
    public void Sql_UnknownReferencedTableGivesNoRelationship()
    {
        var model = Sql("CREATE TABLE a (b_id INT REFERENCES b(id)); CREATE TABLE c (id INT);");

        Assert.Empty(model.Relationships);
        Assert.Equal("FK", Attribute(model, "a", "b_id").Keys);
    }

    [Theory]
    [InlineData("varchar(255)", "varchar")]
    [InlineData("double precision", "double_precision")]
    [InlineData("int[]", "int_array")]
    [InlineData("", "string")]
    [InlineData("1bad", "string")]
    public void ErType_IsSanitised(string raw, string expected)
    {
        Assert.Equal(expected, CodebaseMermaidEmitter.ErType(raw));
    }
}
