using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>C#, TS/JS and Python type extraction, the blanking lexers and type-model relations.</summary>
public class CodebaseTypeParsersTests
{
    private static ParsedType Single(IReadOnlyList<ParsedType> types, string fullName) => types.Single(t => t.FullName == fullName);

    private static TypeModel Model(params (string Path, string Text)[] files) =>
        CodebaseTypeParsers.BuildTypeModel(files.Select(f => CodebaseSourceFile.Parse(f.Path, CodebaseSourceFile.Classify(f.Path), f.Text)));

    private static string KeyOf(TypeModel model, string displayName) =>
        model.Types.Concat(model.ExternalTypes).Single(t => t.DisplayName == displayName).Key;

    // ------------------------------------------------------------------ Lexers

    [Fact]
    public void BlankCSharp_KeepsLengthAndLineBreaks_AndBlanksCommentsAndStrings()
    {
        const string code = "var s = \"class Fake\"; // class Comment\n/* class Block */ class Real { }\nvar v = @\"x \"\"class\"\" y\";";

        var blanked = CodebaseLexers.BlankCSharp(code);

        Assert.Equal(code.Length, blanked.Length);
        Assert.Equal(code.Count(c => c == '\n'), blanked.Count(c => c == '\n'));
        Assert.DoesNotContain("Fake", blanked);
        Assert.DoesNotContain("Comment", blanked);
        Assert.DoesNotContain("Block", blanked);
        Assert.Contains("class Real", blanked);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(blanked, "class").Count);
    }

    [Fact]
    public void BlankCSharp_RawAndInterpolatedStrings()
    {
        const string code = "var a = \"\"\"\n class Raw {\n\"\"\"; var b = $\"{x} class Interp\"; class Ok {}";

        var blanked = CodebaseLexers.BlankCSharp(code);

        Assert.DoesNotContain("Raw", blanked);
        Assert.DoesNotContain("Interp", blanked);
        Assert.Contains("class Ok", blanked);
    }

    [Fact]
    public void BlankJavaScript_TemplateAndRegexFreeStrings()
    {
        const string code = "const t = `class Tpl ${x}`; const s = 'class Single'; // class C\nclass Real {}";

        var blanked = CodebaseLexers.BlankJavaScript(code);

        Assert.Equal(code.Length, blanked.Length);
        Assert.DoesNotContain("Tpl", blanked);
        Assert.DoesNotContain("Single", blanked);
        Assert.Contains("class Real", blanked);
    }

    [Fact]
    public void BlankPython_TripleQuotedStringsAndComments()
    {
        const string code = "\"\"\"\nclass Doc:\n\"\"\"\n# class Comment:\nclass Real:\n    pass\n";

        var blanked = CodebaseLexers.BlankPython(code);

        Assert.Equal(code.Length, blanked.Length);
        Assert.DoesNotContain("Doc", blanked);
        Assert.DoesNotContain("Comment", blanked);
        Assert.Contains("class Real:", blanked);
    }

    // ------------------------------------------------------------------ C#

    [Fact]
    public void CSharp_ClassWithBasesAndMembers()
    {
        var types = CodebaseTypeParsers.ParseCSharp("""
            namespace Shop.Core
            {
                public class Order : Entity, IAggregate
                {
                    public int Id { get; set; }
                    private readonly string _code;
                    protected internal decimal Total => 0m;
                    public void Submit(int count) { }
                    internal static Order Create() => new Order();
                }
            }
            """, "Order.cs");

        var order = Assert.Single(types);
        Assert.Equal("Order", order.Name);
        Assert.Equal("Shop.Core", order.Namespace);
        Assert.Equal(CodeTypeKind.Class, order.Kind);
        Assert.Equal(new[] { "Entity", "IAggregate" }, order.Bases.Select(b => b.Name));
        Assert.Contains(order.Members, m => m.Name == "Id" && m.Kind == CodeMemberKind.Property && m.Visibility == '+' && m.Type == "int");
        Assert.Contains(order.Members, m => m.Name == "_code" && m.Kind == CodeMemberKind.Field && m.Visibility == '-');
        Assert.Contains(order.Members, m => m.Name == "Submit" && m.Kind == CodeMemberKind.Method && m.Visibility == '+');
        Assert.Contains(order.Members, m => m.Name == "Create" && m.Kind == CodeMemberKind.Method && m.Visibility == '~');
    }

    [Fact]
    public void CSharp_FileScopedNamespace_GenericsAndConstraints()
    {
        var types = CodebaseTypeParsers.ParseCSharp("""
            namespace Shop.Data;

            public interface IRepository<TEntity, TKey> where TEntity : class
            {
                TEntity Find(TKey id);
            }
            """, "Repo.cs");

        var repo = Assert.Single(types);
        Assert.Equal("Shop.Data", repo.Namespace);
        Assert.Equal(CodeTypeKind.Interface, repo.Kind);
        Assert.Equal(new[] { "TEntity", "TKey" }, repo.GenericParameters);
        Assert.Empty(repo.Bases);
        // Interface members default to public.
        Assert.Contains(repo.Members, m => m.Name == "Find" && m.Visibility == '+');
    }

    [Fact]
    public void CSharp_RecordsWithPrimaryConstructors()
    {
        var types = CodebaseTypeParsers.ParseCSharp("""
            public record Money(decimal Amount, string Currency);
            public record struct Point(int X, int Y);
            public sealed record class Customer(string Name) : Person(Name);
            """, "Records.cs");

        Assert.Equal(CodeTypeKind.Record, Single(types, "Money").Kind);
        Assert.Contains(Single(types, "Money").Members, m => m.Name == "Amount" && m.Type == "decimal");
        Assert.Equal(CodeTypeKind.Record, Single(types, "Point").Kind);
        Assert.Equal("Person", Assert.Single(Single(types, "Customer").Bases).Name);
    }

    [Fact]
    public void CSharp_NestedTypesUseOuterDotInner()
    {
        var types = CodebaseTypeParsers.ParseCSharp("""
            public class Outer
            {
                public class Inner
                {
                    public enum Level { Low, High }
                }
                public int After;
            }
            """, "Nested.cs");

        Assert.Equal(new[] { "Outer", "Outer.Inner", "Outer.Inner.Level" }, types.Select(t => t.FullName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(CodeTypeKind.Enum, Single(types, "Outer.Inner.Level").Kind);
        Assert.Contains(Single(types, "Outer").Members, m => m.Name == "After");
        Assert.DoesNotContain(Single(types, "Outer.Inner").Members, m => m.Name == "After");
    }

    [Fact]
    public void CSharp_EnumValuesAndAbstractClasses()
    {
        var types = CodebaseTypeParsers.ParseCSharp("""
            public enum Status { Draft = 1, Paid, Shipped }
            public abstract class Shape { public abstract double Area(); }
            """, "Misc.cs");

        Assert.Equal(new[] { "Draft", "Paid", "Shipped" }, Single(types, "Status").Members.Select(m => m.Name));
        Assert.All(Single(types, "Status").Members, m => Assert.Equal(CodeMemberKind.EnumValue, m.Kind));
        Assert.True(Single(types, "Shape").IsAbstract);
    }

    [Fact]
    public void CSharp_StringsAndCommentsContainingClassAreIgnored()
    {
        var types = CodebaseTypeParsers.ParseCSharp("""
            // class NotAType {}
            /* public class AlsoNot {} */
            public class Real
            {
                private string _s = "class Fake { }";
                private string _r = @"interface Nope";
            }
            """, "Strings.cs");

        Assert.Equal("Real", Assert.Single(types).Name);
    }

    [Fact]
    public void CSharp_PartialTypesMergeInTheModel()
    {
        var model = Model(
            ("A.cs", "namespace N; public partial class Order : Entity { public int Id { get; set; } }"),
            ("B.cs", "namespace N; public partial class Order : IAuditable { public string Note { get; set; } }"),
            ("E.cs", "namespace N; public class Entity { }"));

        var order = model.Types.Single(t => t.DisplayName == "Order");
        Assert.Equal(new[] { "Id", "Note" }, order.Members.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.Inheritance && r.From == KeyOf(model, "Entity") && r.To == order.Key);
        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.Realization && r.From == "x:IAuditable" && r.To == order.Key);
    }

    [Fact]
    public void CSharp_BaseDeclaredAsInterfaceInScan_IsRealizationEvenWithoutIPrefix()
    {
        var model = Model(
            ("Shape.cs", "public interface Drawable { } public class Circle : Drawable { } public class Base { } public class Square : Base { }"));

        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.Realization && r.From == KeyOf(model, "Drawable") && r.To == KeyOf(model, "Circle"));
        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.Inheritance && r.From == KeyOf(model, "Base") && r.To == KeyOf(model, "Square"));
        Assert.Equal(2, model.InheritanceCount);
    }

    [Fact]
    public void CSharp_AssociationsForSingleAndCollectionMembers()
    {
        var model = Model(("Shop.cs", """
            public class Customer { }
            public class Line { }
            public class Order
            {
                public Customer Buyer { get; set; }
                public List<Line> Lines { get; set; }
                public Line[] Extra;
                public string Name { get; set; }
            }
            """));

        var order = KeyOf(model, "Order");
        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.Association && r.From == order && r.To == KeyOf(model, "Customer") && r.Label == "Buyer");
        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.CollectionAssociation && r.To == KeyOf(model, "Line") && r.Label == "Lines");
        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.CollectionAssociation && r.To == KeyOf(model, "Line") && r.Label == "Extra");
        Assert.DoesNotContain(model.Relations, r => r.Label == "Name");
    }

    [Fact]
    public void CSharp_GenericParameterBaseIsNotDrawn()
    {
        var model = Model(("G.cs", "public class Wrapper<T> : T { }"));

        Assert.Empty(model.Relations);
        Assert.Empty(model.ExternalTypes);
    }

    [Fact]
    public void CSharp_EmptyOrGarbageInput_ReturnsNoTypes()
    {
        Assert.Empty(CodebaseTypeParsers.ParseCSharp(string.Empty, "x.cs"));
        Assert.Empty(CodebaseTypeParsers.ParseCSharp("}}}{{ class", "x.cs"));
        Assert.Empty(CodebaseTypeParsers.ParseCSharp("public class", "x.cs"));
    }

    // ------------------------------------------------------------------ TS / JS

    [Fact]
    public void TypeScript_ClassExtendsAndImplements()
    {
        var types = CodebaseTypeParsers.ParseTypeScript("""
            export abstract class Repo<T> extends Base implements Store, Disposable {
              private items: T[] = [];
              protected name?: string;
              constructor(private readonly db: Db, public label: string) { super(); }
              async find(id: number): Promise<T> { return this.items[id]; }
            }
            """, "repo.ts");

        var repo = Assert.Single(types);
        Assert.True(repo.IsAbstract);
        Assert.Equal(new[] { "T" }, repo.GenericParameters);
        Assert.Contains(repo.Bases, b => b.Name == "Base" && b.IsImplements == false);
        Assert.Contains(repo.Bases, b => b.Name == "Store" && b.IsImplements == true);
        Assert.Contains(repo.Bases, b => b.Name == "Disposable" && b.IsImplements == true);
        Assert.Contains(repo.Members, m => m.Name == "items" && m.Visibility == '-');
        Assert.Contains(repo.Members, m => m.Name == "name" && m.Visibility == '#');
        Assert.Contains(repo.Members, m => m.Name == "db" && m.Visibility == '-' && m.Type == "Db");
        Assert.Contains(repo.Members, m => m.Name == "label" && m.Visibility == '+');
        Assert.Contains(repo.Members, m => m.Name == "find" && m.Kind == CodeMemberKind.Method);
    }

    [Fact]
    public void TypeScript_InterfaceExtendsMany()
    {
        var types = CodebaseTypeParsers.ParseTypeScript("""
            export interface Admin extends User, Auditable {
              role: string;
              grant(perm: string): void;
            }
            """, "admin.ts");

        var admin = Assert.Single(types);
        Assert.Equal(CodeTypeKind.Interface, admin.Kind);
        Assert.Equal(new[] { "User", "Auditable" }, admin.Bases.Select(b => b.Name));
        Assert.Contains(admin.Members, m => m.Name == "role" && m.Type == "string");
        Assert.Contains(admin.Members, m => m.Name == "grant" && m.Kind == CodeMemberKind.Method);
    }

    [Fact]
    public void TypeScript_DecoratorsAndExportDefault()
    {
        var types = CodebaseTypeParsers.ParseTypeScript("""
            @Component({ selector: 'class Fake' })
            export default class AppComponent {
              @Input() title: string;
            }
            """, "app.component.ts");

        var app = Assert.Single(types);
        Assert.Equal("AppComponent", app.Name);
        Assert.Contains(app.Members, m => m.Name == "title");
    }

    [Fact]
    public void JavaScript_PlainClassWithPrivateFieldsAndTemplateStrings()
    {
        var types = CodebaseTypeParsers.ParseTypeScript("""
            const s = `class Fake {}`;
            class Counter extends EventTarget {
              #count = 0;
              increment() { this.#count++; }
            }
            module.exports = Counter;
            """, "counter.js");

        var counter = Assert.Single(types);
        Assert.Equal("Counter", counter.Name);
        Assert.Equal("EventTarget", Assert.Single(counter.Bases).Name);
        Assert.Contains(counter.Members, m => m.Name.TrimStart('#') == "count" && m.Visibility == '-');
        Assert.Contains(counter.Members, m => m.Name == "increment" && m.Kind == CodeMemberKind.Method);
    }

    [Fact]
    public void TypeScript_ExtendsOnlyIsInheritance_ImplementsUnknownIsRealization()
    {
        var model = Model(("a.ts", "export class A extends Base {} export class B implements Contract {}"));

        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.Inheritance && r.From == "x:Base" && r.To == KeyOf(model, "A"));
        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.Realization && r.From == "x:Contract" && r.To == KeyOf(model, "B"));
    }

    // ------------------------------------------------------------------ Python

    [Fact]
    public void Python_ClassesMembersAndInitAttributes()
    {
        var types = CodebaseTypeParsers.ParsePython("""
            class Animal(Base, Mixin):
                kind: str = "x"

                def __init__(self, name):
                    self.name = name
                    self._secret = 1

                def speak(self):
                    pass

                def _hidden(self):
                    pass
            """, "animal.py");

        var animal = Assert.Single(types);
        Assert.Equal(new[] { "Base", "Mixin" }, animal.Bases.Select(b => b.Name));
        Assert.Contains(animal.Members, m => m.Name == "name" && m.Visibility == '+');
        Assert.Contains(animal.Members, m => m.Name == "_secret" && m.Visibility == '-');
        Assert.Contains(animal.Members, m => m.Name == "speak" && m.Kind == CodeMemberKind.Method && m.Visibility == '+');
        Assert.Contains(animal.Members, m => m.Name == "_hidden" && m.Visibility == '-');
    }

    [Fact]
    public void Python_NestedClassesAndDecorators()
    {
        var types = CodebaseTypeParsers.ParsePython("""
            @dataclass
            class Outer:
                class Meta:
                    ordering = ["id"]

                @property
                def size(self):
                    return 1

            def helper():
                class Local:
                    pass
            class After:
                pass
            """, "models.py");

        Assert.Contains(types, t => t.FullName == "Outer");
        Assert.Contains(types, t => t.FullName == "Outer.Meta");
        Assert.Contains(types, t => t.FullName == "After");
        Assert.Contains(Single(types, "Outer").Members, m => m.Name == "size");
        Assert.DoesNotContain(Single(types, "After").Members, m => m.Name == "size");
    }

    [Fact]
    public void Python_AbcAndProtocolAnnotations()
    {
        var types = CodebaseTypeParsers.ParsePython("""
            from abc import ABC
            from typing import Protocol

            class Shape(ABC):
                pass

            class Drawable(Protocol):
                def draw(self): ...
            """, "shapes.py");

        Assert.True(Single(types, "Shape").IsAbstract);
        Assert.Equal(CodeTypeKind.Interface, Single(types, "Drawable").Kind);
    }

    [Fact]
    public void Python_StringsContainingClassAreIgnored()
    {
        var types = CodebaseTypeParsers.ParsePython("x = 'class Fake:'\ny = \"\"\"\nclass Doc:\n\"\"\"\nclass Real:\n    pass\n", "s.py");

        Assert.Equal("Real", Assert.Single(types).Name);
    }

    // ------------------------------------------------------------------ Association unwrapping

    [Theory]
    [InlineData("Order", "Order", false)]
    [InlineData("Order?", "Order", false)]
    [InlineData("List<Order>", "Order", true)]
    [InlineData("IReadOnlyList<Order?>", "Order", true)]
    [InlineData("Order[]", "Order", true)]
    [InlineData("Order | null", "Order", false)]
    [InlineData("list[Order]", "Order", true)]
    [InlineData("Optional[Order]", "Order", false)]
    [InlineData("Shop.Core.Order", "Order", false)]
    public void UnwrapAssociationType_FindsTarget(string type, string expected, bool collection)
    {
        Assert.Equal(expected, CodebaseTypeParsers.UnwrapAssociationType(type, out var isCollection));
        Assert.Equal(collection, isCollection);
    }

    [Theory]
    [InlineData("Dictionary<string, Order>")]
    [InlineData("Order | Customer")]
    [InlineData("Task<Order>")]
    [InlineData("(int, string)")]
    public void UnwrapAssociationType_NoSingleTarget(string type)
    {
        Assert.Null(CodebaseTypeParsers.UnwrapAssociationType(type, out _));
    }

    [Fact]
    public void Model_MixedLanguagesPreferSameLanguageResolution()
    {
        var model = Model(
            ("a.ts", "export class User {}\nexport class Admin extends User {}"),
            ("b.py", "class User:\n    pass\n"));

        var tsUser = model.Types.Single(t => t.DisplayName == "User" && t.Language == "ts");
        Assert.Contains(model.Relations, r => r.Kind == TypeRelationKind.Inheritance && r.From == tsUser.Key && r.To == KeyOf(model, "Admin"));
        Assert.Equal(2, model.Types.Count(t => t.DisplayName == "User"));
    }
}
