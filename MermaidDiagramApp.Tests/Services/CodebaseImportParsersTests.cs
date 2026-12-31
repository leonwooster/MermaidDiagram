using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Import extraction and resolution for the dependency graph (C#, TS/JS, Python).</summary>
public class CodebaseImportParsersTests
{
    private static DependencyModel Graph(bool includeExternal, params (string Path, string Text)[] files)
    {
        var sources = files
            .Where(f => CodebaseSourceFile.Classify(f.Path) != CodebaseSourceKind.None)
            .Select(f => CodebaseSourceFile.Parse(f.Path, CodebaseSourceFile.Classify(f.Path), f.Text));
        return CodebaseImportParsers.BuildDependencyModel(sources, files.Select(f => f.Path).ToList(), includeExternal);
    }

    private static HashSet<string> Files(params string[] paths) => new(paths, StringComparer.Ordinal);

    // ------------------------------------------------------------------ C#

    [Fact]
    public void CSharp_NamespacesAndUsings()
    {
        var imports = CodebaseImportParsers.ParseCSharp("""
            global using System.Linq;
            using Shop.Core;
            using static Shop.Util.Guard;
            using Alias = Shop.Data.Repo;
            // using Commented.Out;
            namespace Shop.Web;
            """);

        Assert.Equal(new[] { "Shop.Web" }, imports.Namespaces);
        Assert.Equal(new[] { "System.Linq", "Shop.Core", "Shop.Util.Guard", "Shop.Data.Repo" }, imports.Usings);
    }

    [Fact]
    public void CSharp_InternalEdgesOnly_UnlessExternalsRequested()
    {
        var files = new[]
        {
            ("Core/A.cs", "namespace Shop.Core { }"),
            ("Data/B.cs", "using System;\nusing Shop.Core;\nnamespace Shop.Data { }"),
            ("Web/C.cs", "using Microsoft.AspNetCore;\nusing Shop.Data;\nusing static Shop.Core.Guard;\nnamespace Shop.Web;"),
        };

        var internalOnly = Graph(false, files);
        Assert.Equal(new[] { ("n:Shop.Data", "n:Shop.Core"), ("n:Shop.Web", "n:Shop.Core"), ("n:Shop.Web", "n:Shop.Data") }, internalOnly.Edges);
        Assert.Equal(3, internalOnly.InternalEdgeCount);
        Assert.DoesNotContain(internalOnly.Nodes, n => n.IsExternal);

        var withExternal = Graph(true, files);
        Assert.Contains(withExternal.Nodes, n => n.IsExternal && n.Label == "System");
        Assert.Contains(withExternal.Nodes, n => n.IsExternal && n.Label == "Microsoft.AspNetCore");
        Assert.Equal(3, withExternal.InternalEdgeCount);
    }

    // ------------------------------------------------------------------ JS / TS

    [Fact]
    public void JavaScript_AllImportForms_LiteralOnly()
    {
        var imports = CodebaseImportParsers.ParseJavaScript("""
            import React from 'react';
            import { a, b } from "./ab";
            import * as ns from './ns';
            import type { T } from './types';
            import './side-effect';
            export { x } from '../x';
            export * from './all';
            const fs = require('fs');
            const lazy = import('./lazy');
            const dyn = require(name);
            const tpl = import(`./tpl-${x}`);
            // import nope from './commented';
            const s = "import fake from './fake'";
            """);

        Assert.Equal(new[] { "react", "./ab", "./ns", "./types", "./side-effect", "../x", "./all", "fs", "./lazy" }, imports.Specifiers);
    }

    [Fact]
    public void JavaScript_ResolvesExtensionsIndexAndParentFolders()
    {
        var files = Files("src/app.ts", "src/util.ts", "src/lib/index.tsx", "shared/api.js", "src/legacy.mjs", "src/data.json");

        Assert.Equal("src/util.ts", CodebaseImportParsers.ResolveJavaScript("src/app.ts", "./util", files));
        Assert.Equal("src/lib/index.tsx", CodebaseImportParsers.ResolveJavaScript("src/app.ts", "./lib", files));
        Assert.Equal("shared/api.js", CodebaseImportParsers.ResolveJavaScript("src/app.ts", "../shared/api", files));
        Assert.Equal("src/legacy.mjs", CodebaseImportParsers.ResolveJavaScript("src/app.ts", "./legacy", files));
        // ESM style: './util.js' resolves to util.ts.
        Assert.Equal("src/util.ts", CodebaseImportParsers.ResolveJavaScript("src/app.ts", "./util.js", files));
        // Non-script files and missing files don't resolve.
        Assert.Null(CodebaseImportParsers.ResolveJavaScript("src/app.ts", "./data.json", files));
        Assert.Null(CodebaseImportParsers.ResolveJavaScript("src/app.ts", "./missing", files));
        Assert.Null(CodebaseImportParsers.ResolveJavaScript("src/app.ts", "react", files));
    }

    [Fact]
    public void JavaScript_SpecifierEscapingTheRootNeverResolves()
    {
        var files = Files("app.ts", "etc/passwd.js");

        Assert.Null(CodebaseImportParsers.ResolveJavaScript("app.ts", "../etc/passwd", files));
        Assert.Null(CodebaseImportParsers.ResolveJavaScript("app.ts", "../../../../etc/passwd", files));
        Assert.Null(CodebaseImportParsers.ResolveJavaScript("app.ts", "/etc/passwd", files));
    }

    [Theory]
    [InlineData("react", "react")]
    [InlineData("lodash/fp", "lodash")]
    [InlineData("@scope/pkg/sub", "@scope/pkg")]
    [InlineData("node:fs", "node:fs")]
    [InlineData("./local", null)]
    [InlineData("../up", null)]
    [InlineData("/abs", null)]
    [InlineData("", null)]
    public void PackageName_BareSpecifiers(string specifier, string? expected)
    {
        Assert.Equal(expected, CodebaseImportParsers.PackageName(specifier));
    }

    [Fact]
    public void JavaScript_GraphDropsSelfEdgesAndDeduplicates()
    {
        var model = Graph(false,
            ("src/a.ts", "import './b'; import { x } from './b'; import './a';"),
            ("src/b.ts", "export const x = 1;"));

        Assert.Equal(new[] { ("f:src/a.ts", "f:src/b.ts") }, model.Edges);
        Assert.Equal(1, model.InternalEdgeCount);
        Assert.Equal(new[] { "src/a", "src/b" }, model.Nodes.Select(n => n.Label));
    }

    [Fact]
    public void JavaScript_ExternalsOnAndOff()
    {
        var files = new[] { ("a.ts", "import React from 'react'; import { x } from '@mui/material/Button'; import './b';"), ("b.ts", "") };

        var off = Graph(false, files);
        Assert.Single(off.Edges);
        Assert.DoesNotContain(off.Nodes, n => n.IsExternal);

        var on = Graph(true, files);
        Assert.Equal(new[] { "@mui/material", "react" }, on.Nodes.Where(n => n.IsExternal).Select(n => n.Label));
        Assert.Equal(1, on.InternalEdgeCount);
        Assert.Equal(3, on.Edges.Count);
    }

    [Fact]
    public void JavaScript_PathAliasesWarn()
    {
        Assert.Contains(CodebaseImportParsers.PathAliasWarning, Graph(false, ("a.ts", "import x from '@/lib/x';")).Warnings);
        Assert.Contains(CodebaseImportParsers.PathAliasWarning,
            Graph(false, ("tsconfig.json", "{ \"compilerOptions\": { \"paths\": { \"@/*\": [\"src/*\"] } } }"), ("a.ts", "")).Warnings);
        Assert.Empty(Graph(false, ("a.ts", "import x from 'react';")).Warnings);
    }

    // ------------------------------------------------------------------ Python

    [Fact]
    public void Python_ImportForms()
    {
        var imports = CodebaseImportParsers.ParsePython("""
            import os, sys
            import pkg.sub as s
            from a.b import c, d as e
            from . import sibling
            from ..pkg import (
                y,
                z,
            )
            # import commented
            x = "import fake"
            """);

        var list = imports.PythonImports;
        Assert.Contains(list, i => i.Module == "os" && i.Level == 0);
        Assert.Contains(list, i => i.Module == "sys" && i.Level == 0);
        Assert.Contains(list, i => i.Module == "pkg.sub" && i.Level == 0);
        Assert.Contains(list, i => i.Module == "a.b" && i.Level == 0 && i.Names.SequenceEqual(new[] { "c", "d" }));
        Assert.Contains(list, i => i.Module == "" && i.Level == 1 && i.Names.SequenceEqual(new[] { "sibling" }));
        Assert.Contains(list, i => i.Module == "pkg" && i.Level == 2 && i.Names.SequenceEqual(new[] { "y", "z" }));
        Assert.DoesNotContain(list, i => i.Module is "commented" or "fake");
        Assert.Equal(6, list.Count);
    }

    [Fact]
    public void Python_ModuleIndex_FromRootAndPackageRoots()
    {
        var index = CodebaseImportParsers.BuildPythonModuleIndex(new[]
        {
            "src/app/__init__.py", "src/app/models.py", "src/app/api/__init__.py", "src/app/api/views.py", "tools/run.py"
        });

        Assert.Equal("src/app/models.py", index["app.models"]);
        Assert.Equal("src/app/models.py", index["src.app.models"]);
        Assert.Equal("src/app/api/views.py", index["app.api.views"]);
        Assert.Equal("src/app/api/__init__.py", index["app.api"]);
        Assert.Equal("tools/run.py", index["tools.run"]);
    }

    [Fact]
    public void Python_ResolvesAbsoluteRelativeAndPackageImports()
    {
        var model = Graph(false,
            ("app/__init__.py", ""),
            ("app/models.py", ""),
            ("app/util.py", ""),
            ("app/api/__init__.py", ""),
            ("app/api/views.py", "from ..models import User\nfrom . import helpers\nfrom app import util\nimport requests\n"),
            ("app/api/helpers.py", ""));

        Assert.Equal(new[]
        {
            ("f:app/api/views.py", "f:app/api/helpers.py"),
            ("f:app/api/views.py", "f:app/models.py"),
            ("f:app/api/views.py", "f:app/util.py"),
        }, model.Edges);
        Assert.Equal(3, model.InternalEdgeCount);
    }

    [Fact]
    public void Python_RelativeImportAboveRootDoesNotResolve()
    {
        var model = Graph(true, ("a.py", "from ...nowhere import x\n"));

        Assert.Empty(model.Edges);
    }

    [Fact]
    public void Python_ExternalsOnlyForAbsoluteImports()
    {
        var model = Graph(true, ("a.py", "import numpy.linalg\nfrom requests import get\n"));

        Assert.Equal(new[] { "numpy", "requests" }, model.Nodes.Where(n => n.IsExternal).Select(n => n.Label));
        Assert.Equal(0, model.InternalEdgeCount);
    }

    [Fact]
    public void FileNode_LabelDropsExtensionAndKeepsFolders()
    {
        var node = CodebaseImportParsers.FileNode("src/lib/util.test.ts");

        Assert.Equal("f:src/lib/util.test.ts", node.Key);
        Assert.Equal("src/lib/util.test", node.Label);
        Assert.Equal(new[] { "src", "lib" }, node.Segments);
        Assert.Equal("Makefile", CodebaseImportParsers.FileNode("Makefile").Label);
        Assert.Equal(".env", CodebaseImportParsers.FileNode(".env").Label);
    }

    [Fact]
    public void Graph_IsIndependentOfSourceOrder()
    {
        var files = new[]
        {
            ("src/a.ts", "import './b'; import './c';"),
            ("src/b.ts", "import './c';"),
            ("src/c.ts", ""),
        };

        var forward = Graph(false, files);
        var reversed = Graph(false, files.Reverse().ToArray());

        Assert.Equal(forward.Edges, reversed.Edges);
        Assert.Equal(forward.Nodes.Select(n => n.Key), reversed.Nodes.Select(n => n.Key));
    }
}
