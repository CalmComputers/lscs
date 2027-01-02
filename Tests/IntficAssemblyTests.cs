using System.Diagnostics;
using System.Text;
using Lightspeed.Intfic;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Assembly language in an Inform 6 source: what is offered, and
/// that our list of opcodes is the compiler's.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficAssemblyTests
{
    private static readonly Completer Inform = new Inform6Language().Completer;

    private static CompletionRequest Request(string marked, string header = "!% -v5\n")
    {
        marked = header + "Global score;\nArray buf -> 10;\nAttribute lit;\nProperty size;\nObject Lamp with size 3, has lit;\n[ Foo a b; return a + b; ];\n[ Main x loc;\n  .top;\n  "
            + marked + "\n  .done;\n];\n[ Below y; ];\n";
        var at = marked.IndexOf('|');
        return new([new("Source", null, marked.Remove(at, 1))], 0, at, null, null);
    }

    private static List<CompletionItem> At(string marked, string header = "!% -v5\n") => Inform.Complete(Request(marked, header));
    private static string? Said(List<CompletionItem> items, string name) => items.Find(i => i.Name == name)?.Value;

    [Theory]
    [InlineData("@|;")]
    [InlineData("@|")]
    [InlineData("x = 1; @rea|;")]
    public void AfterAnAtSignThereAreOnlyOpcodes(string marked)
    {
        var items = At(marked);
        Assert.All(items, i => Assert.Equal(SymbolKind.Opcode, i.Kind));
        Assert.Equal("read_char, opcode, takes device, optional time, optional routine, arrow key", Said(items, "read_char"));
        Assert.Equal("jz, opcode, takes value, question mark label", Said(items, "jz"));
        Assert.Equal("quit, opcode", Said(items, "quit"));
    }

    [Fact]
    public void TheOpcodesAreThoseOfWhatItIsCompiledFor()
    {
        Assert.Null(Said(At("@|"), "draw_picture"));
        Assert.NotNull(Said(At("@|", "!% -v6\n"), "draw_picture"));
        Assert.NotNull(Said(At("@|", "!% -v8\n"), "aread"));
        Assert.Null(Said(At("@|", "!% -v3\n"), "aread"));
        Assert.Equal("glk, opcode, takes selector, count, result", Said(At("@|", "!% -G\n"), "glk"));
        Assert.Null(Said(At("@|"), "glk"));
        // Or of the one that this part of the source is for.
        Assert.NotNull(Said(At("#Ifdef TARGET_GLULX; @|"), "glk"));
        Assert.Null(Said(At("#Ifdef TARGET_GLULX; x = 1; #Ifnot; @|"), "glk"));
        Assert.NotNull(Said(At("#Ifndef TARGET_ZCODE; #Ifdef DEBUG; @|"), "glk"));
        Assert.Null(Said(At("#Ifdef TARGET_GLULX; x = 1; #Endif; @|"), "glk"));
    }

    [Fact]
    public void WhatFitsTheOperandIsFirst()
    {
        var store = At("@add x 1 -> |;");
        Assert.Equal(["loc", "sp", "x"], store.Where(i => i.Rank == 0).Select(i => i.Name));
        Assert.Equal("sp, top of the stack", Said(store, "sp"));
        Assert.NotNull(Said(store, "score"));
        Assert.Null(Said(store, "buf"));
        Assert.Null(Said(store, "Foo"));

        var branch = At("@jz x ?~|;");
        Assert.Equal(["done", "rfalse", "rtrue", "top"], branch.Select(i => i.Name).Order());
        Assert.Equal("done, label", Said(branch, "done"));
        Assert.Equal(["done", "top"], At("@jump |;").Select(i => i.Name));
        Assert.Equal(["done", "top"], At("jump |;").Select(i => i.Name));
        Assert.Equal(["done", "top"], At("@jump ?|;", "!% -G\n").Select(i => i.Name));

        Assert.Equal("lit", At("@test_attr Lamp |;")[0].Name);
        Assert.Contains(At("@get_prop Lamp |;"), i => i is { Name: "size", Rank: <= 1 });
        // A routine is a value here, and not called.
        var routine = At("@call_vs |;")[0];
        Assert.Equal(("Below", null), (routine.Name, routine.Call));
        Assert.Null(Said(At("@add |;"), "while"));
        // After it, all is as it was.
        Assert.NotNull(Said(At("@add x 1 -> x; |"), "while"));
        Assert.NotNull(At("@add x 1 -> x; |").Find(i => i.Name == "Foo")!.Call);
    }

    [Fact]
    public void ABracketedOperandDoesNotEndTheRoutine()
    {
        Assert.Equal("loc, local variable", Said(At("@load [x] -> x; |"), "loc"));
        Assert.Equal("Foo, routine, takes a, b", Said(At("@inc [x]; |"), "Foo"));
        Assert.Equal("Below, routine, takes y", Said(At("@inc [x]; |"), "Below"));
    }

    [Theory]
    [InlineData("[ Foo a key; @read_char 1 -> key; return a + key; ];", "a")]
    [InlineData("[ Foo a ret; @glk 1 a ret; return ret; ];", "a")]
    [InlineData("[ Foo a b; @add a b -> a; ];", "a, b")]
    [InlineData("[ Foo a b; @store b 5; return a + b; ];", "a")]
    [InlineData("[ Foo _vararg_count ret; @glk 1 _vararg_count ret; ];", "any number of values")]
    public void AResultIsNotAParameter(string routine, string takes)
    {
        var text = routine + "\n[ Main; ";
        Assert.Equal($"Foo, routine, takes {takes}", Said(Inform.Complete(new([new("Source", null, text)], 0, text.Length, null, null)), "Foo"));
    }

    [Fact]
    public void ANewLabelsNameIsNotAProperty() => Assert.Empty(At("x = 1;\n  .|"));

    [Theory]
    [InlineData("@read_char |;", "device")]
    [InlineData("@read_char 1 |;", "optional time")]
    [InlineData("@add x -1 |;", "arrow result")]
    [InlineData("@add x (1 + 2) |;", "arrow result")]
    [InlineData("@add x -> |;", null)]
    [InlineData("@add x 1 -> sp |;", null)]
    [InlineData("@get_child x -> x |;", "question mark label")]
    [InlineData("@jz x ?done |;", null)]
    [InlineData("@nothing |;", null)]
    [InlineData("x = 1 |;", null)]
    public void ASpaceSaysTheNextOperand(string marked, string? said) => Assert.Equal(said, Inform.Wanted(Request(marked)));

    [Theory]
    [InlineData("@aload x 1 |;", "result")]
    [InlineData("@jeq x #g$self |;", "question mark label")]
    [InlineData("@fadd x $+1.5 |;", "result")]
    public void GlulxHasNoArrow(string marked, string said) => Assert.Equal(said, Inform.Wanted(Request(marked, "!% -G\n")));

    [Fact]
    public void F1ExplainsTheOpcode()
    {
        Assert.Equal("inc, opcode, takes variable\nAdd 1 to a variable.", Inform.Explain(Request("@in|c x;")));
        Assert.Equal("inc, opcode, takes variable\nNow at: variable\nAdd 1 to a variable.", Inform.Explain(Request("@inc x|;")));
        Assert.Equal("score, global variable\n\ninc, opcode, takes variable\nNow at: variable\nAdd 1 to a variable.", Inform.Explain(Request("@inc sco|re;")));
        Assert.Equal("inc, opcode, takes variable\nAdd 1 to a variable.", Inform.Nearest(Request("| @inc x;")));
    }

    /// <summary>Every opcode, with all it is said to take, compiles.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(0)]
    public void TheCompilerTakesEachOpcodeAsItIsDescribed(int version)
    {
        var glulx = version == 0;
        var code = new StringBuilder("Attribute lit;\nProperty size;\nObject Lamp with size 3, has lit;\n[ Foo a; return a; ];\n[ Main x;\n  .done;\n");
        foreach (var opcode in Opcode.Of(glulx, version))
        {
            code.Append($"  if (x) @{opcode.Name}");
            foreach (var takes in opcode.Takes)
                if (takes != "window?" || version == 6)
                    code.Append(takes.TrimEnd('?') switch
                    {
                        ['>', ..] => glulx ? " x" : " -> x", ['?', ..] => " ?done", "label" => " done", "variable" => " x", "text" when opcode.Name.StartsWith("print") && opcode.Name != "print_table" => " \"hi\"",
                        "object" or "parent" or "destination" => " Lamp", "attribute" => " lit", "property" => " size", "routine" => " Foo", _ => " 1",
                    });
            code.Append(";\n");
        }
        code.Append("];\n");
        var folder = Directory.CreateTempSubdirectory("intfic-asm").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.inf"), code.ToString());
            using var compiler = Process.Start(new ProcessStartInfo(Path.Combine(GameCompiler.InformTools, "inform6.exe"), [glulx ? "-wG" : $"-wv{version}", "a.inf", "a.out"])
                { WorkingDirectory = folder, RedirectStandardOutput = true, CreateNoWindow = true })!;
            var said = compiler.StandardOutput.ReadToEnd();
            compiler.WaitForExit();
            Assert.DoesNotContain("rror", said);
            Assert.True(File.Exists(Path.Combine(folder, "a.out")), said);
        }
        finally { Directory.Delete(folder, true); }
    }
}
