using Lightspeed.Core;
using Srui;

namespace Lightspeed.Testing;

/// <summary>Program definitions for tests of the shell itself, where
/// what the program does is beside the point.</summary>
public static class TestPrograms
{
    /// <summary>A program that is one empty list named after it -
    /// "Home list", "Timer list" - and nothing else. Spawning it speaks
    /// the name, then the list.</summary>
    public static ProgramDefinition Program(string name) => new()
    {
        Name = name,
        Build = context => _ = new ListBox(context.App, name + " list", Array.Empty<string>()),
    };
}
