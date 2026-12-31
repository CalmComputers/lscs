using Lightspeed.Intfic;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The names told of an Inform 7 source without compiling it, and
/// how they go with those of the last build.</summary>
public sealed class IntficInformSourceTests
{
    private static InformSource Read(string source) => new([.. InformExtension.Pieces(source.ReplaceLineEndings("\n"), 0)]);

    private static string Said(IEnumerable<InformItem> items) => string.Join("; ", items.Select(i => i.Value));

    private static string Names(string source) => Said(Read(source).Names.Values.Select(d => d.Item));

    [Theory]
    // Things and rooms, by what they are and by where.
    [InlineData("The Hall is a room.", "Hall, room")]
    [InlineData("The brass lamp is a lit device in the Hall. \"It glows.\" The wick is part of the lamp.", "Hall, object; brass lamp, device; wick, thing")]
    [InlineData("In the Hall is a rope.", "Hall, object; rope, thing")]
    [InlineData("In the Hall is a container.", "Hall, object")]
    [InlineData("On the shelf are a jug, a cup and a bowl of soup.", "shelf, supporter; jug, thing; cup, thing; bowl of soup, thing")]
    [InlineData("North of the Hall is the Garden.", "Hall, room; Garden, room")]
    [InlineData("The iron door is north of the Hall and south of the Yard. It is a door.", "Hall, room; Yard, room; iron door, door")]
    [InlineData("There is a man called Bob.", "Bob, man")]
    [InlineData("A room called The Spot is north of the Hall.", "Hall, room; The Spot, room")]
    [InlineData("Bob is a man. Bob carries a hat and a spoon.", "Bob, man; hat, thing; spoon, thing")]
    [InlineData("The rope and the lamp are in the Hall.", "Hall, object; rope, thing; lamp, thing")]
    [InlineData("The well is a fixed in place container.", "well, container")]
    [InlineData("The glass of water is a cold, drippy thing.", "glass of water, thing")]
    [InlineData("There is a fishing rod in the Hall.", "Hall, object; fishing rod, thing")]
    // One mentioned again by less of its name is not another.
    [InlineData("The vast marble sink is here. The sink is a container.", "vast marble sink, container")]
    [InlineData("The Kitchen Garden is a room. The Kitchen is a room.", "Kitchen Garden, room; Kitchen, room")]
    // The narrower kind is what it is, whichever is first.
    [InlineData("The box is a container. The box is a thing.", "box, container")]
    [InlineData("The box is a thing. The box is a container.", "box, container")]
    // Kinds.
    [InlineData("A rope is a kind of thing. The red rope is a rope.", "rope, kind of thing; red rope, rope")]
    [InlineData("The red rope is a rope. A rope is a kind of thing.", "red rope, rope; rope, kind of thing")]
    [InlineData("A colour is a kind of value. The colours are red, green and blue.", "colour, kind; red, colour; green, colour; blue, colour")]
    [InlineData("An ox (plural oxen) is a kind of animal. Bill and Ben are oxen.", "ox, kind of animal; Bill, ox; Ben, ox")]
    // Properties.
    [InlineData("A thing has a number called weight.", "weight, property")]
    [InlineData("A lamp can be bright or dim.", "bright, property; dim, property")]
    [InlineData("A fruit can be ripe, unripe or rotten.", "ripe, fruit condition; unripe, fruit condition; rotten, fruit condition; fruit condition, kind")]
    [InlineData("Definition: a person is tall rather than short if their height is over 6.", "tall, adjective; short, adjective")]
    // Variables, actions, and rules.
    [InlineData("The glory is a number that varies.", "glory, variable, number")]
    [InlineData("The best list is a list of numbers variable.", "best list, variable, list of numbers")]
    [InlineData("Polishing is an action applying to one thing.", "polishing (something), action")]
    [InlineData("Polishing it with is an action applying to two things.", "polishing (something) with (something), action")]
    [InlineData("Hiding it under is an action applying to one carried thing and one thing.", "hiding (something) under (something), action")]
    [InlineData("Waiting about is an action applying to nothing.", "waiting about, action")]
    [InlineData("Greeting something is an activity on people.", "greeting, activity")]
    [InlineData("The reaction rules is a rulebook.", "reaction rulebook, rulebook")]
    [InlineData("This is the shiny rule: say \"Shiny.\"", "shiny rule, rule")]
    [InlineData("Check taking (this is the no taking rule): say \"No.\"", "no taking rule, rule")]
    [InlineData("Loving relates various people to one person.", "loving relation, relation, various-to-one")]
    [InlineData("Figure of Lamp is the file \"lamp.png\".", "Figure of Lamp, figure name")]
    // Phrases.
    [InlineData("To dim (L - a lamp): now L is unlit.", "dim (lamp), phrase")]
    [InlineData("To decide which number is the weight of (T - a thing): decide on 3.", "weight of (thing), phrase, number")]
    [InlineData("To decide if (T - a thing) is heavy: decide yes.", "if (thing) is heavy, phrase")]
    [InlineData("To say warning: say \"Careful.\"", "warning, text substitution")]
    [InlineData("Table of Hats\nhat\tsize (a number)\n\"bowler\"\t7\n\nThe Hall is a room.", "Hall, room; hat entry, table column; size entry, table column, number; Table of Hats, table")]
    [InlineData("A star is a kind of thing. Some stars are defined by the Table of Stars.\n\nTable of Stars\nstar\tage\nSol\t4\nVega\t1\n", "star, kind of thing; star entry, table column; age entry, table column; Table of Stars, table; Sol, star; Vega, star")]
    // What only looks like one.
    [InlineData("The description of the Hall is \"Grand.\"", "")]
    [InlineData("Instead of taking the lamp, say \"The rope is a thing.\"", "")]
    [InlineData("After jumping: if the lamp is a device, say \"Yes.\"; now the rope is in the Hall.", "")]
    [InlineData("[The lamp is a device.] Include (- The rope is a thing. -).", "")]
    [InlineData("Chapter 1 - The lamp is a device\n\nThe Hall is a room.", "Hall, room")]
    [InlineData("Understand \"lamp\" as a device. Test me with \"take lamp\".", "")]
    [InlineData("The no taking rule is not listed in any rulebook.", "")]
    [InlineData("Every person has a nose. The verb to like means the liking relation.", "")]
    public void ASentenceGivesNames(string source, string said) => Assert.Equal(said, Names(source));

    private static string Locals(string marked)
    {
        marked = marked.ReplaceLineEndings("\n");
        return Said(InformSource.Locals(marked.Replace("|", ""), 0, marked.IndexOf('|')));
    }

    [Theory]
    [InlineData("After jumping:\n\tlet total be 5;\n\tnow |", "total, local variable, number")]
    [InlineData("After jumping:\n\tlet the best list be a list of numbers;\n\t|", "best list, local variable, list of numbers")]
    [InlineData("After jumping: let N be 5; now |", "N, local variable, number")]
    [InlineData("To dim (L - a lamp) by (N - a number): now |", "N, local variable, number; L, local variable, lamp")]
    [InlineData("Instead of taking something (called the prize), now |", "prize, local variable")]
    [InlineData("After jumping:\n\tif a thing (called the prize) is here:\n\t\t|", "prize, local variable, thing")]
    [InlineData("After jumping:\n\trepeat with item running through things:\n\t\tnow |", "item, local variable")]
    [InlineData("After jumping:\n\trepeat with item running through things begin;\n\tnow |", "item, local variable")]
    // It is not one until it is made, or once it is gone.
    [InlineData("After jumping:\n\tlet total be |", "")]
    [InlineData("After jumping:\n\tnow |;\n\tlet total be 5;", "")]
    [InlineData("After jumping:\n\trepeat with item running through things:\n\t\tsay item;\n\tnow |", "")]
    [InlineData("After jumping:\n\trepeat with item running through things:\n\t\tsay item;\n\t|", "")]
    [InlineData("After jumping:\n\tlet total be 5;\n\nAfter waiting: now |", "")]
    [InlineData("After jumping: let total be 5. After waiting: now |", "")]
    public void ARuleHasNamesOfItsOwn(string marked, string said) => Assert.Equal(said, Locals(marked));

    private static readonly Completer Inform = new Inform7Language().Completer;

    /// <summary>The names offered at the "|" that have a word in them.</summary>
    private static string Offered(string marked, string word)
    {
        marked = marked.ReplaceLineEndings("\n");
        return Said(Inform.Offer(new([new("story.ni", null, marked.Replace("|", ""))], 0, marked.IndexOf('|'), null, null)).Cast<InformItem>().Where(i => i.Name.Contains(word)));
    }

    [Fact]
    public void NamesAreThereBeforeAnyBuild()
    {
        const string game = "The Hall is a room. The brass lamp is a device in the Hall.\n\n";
        Assert.Equal("brass lamp, device", Offered(game + "The rug is on the bra|", "bra"));
        Assert.Equal("total, local variable, number", Offered(game + "After jumping:\n\tlet total be 5;\n\tnow tot|", "tot"));
        // In a text too.
        Assert.Equal("total, local variable, number", Offered(game + "After jumping:\n\tlet total be 5;\n\tsay \"[tot|", "tot"));
        // What is being written is not a name yet, there or below.
        Assert.Equal("", Offered(game + "The rug is on the tab|\n\nThe Yard is a room.", "tab"));
        Assert.Equal("brass lamp, device", Inform.Explain(new([new("story.ni", null, game)], 0, game.IndexOf("lamp", StringComparison.Ordinal) + 1, null, null)));
    }

    [Fact]
    public void AnExamplesNamesAreItsOwn()
    {
        const string lamps = """
            Version 1 of Lamps by Viv begins here.

            A lamp is a kind of device.

            Lamps ends here.

            ---- DOCUMENTATION ----

            The rug is a thing.

            Example: * One - The first.

            	*: The Hall is a room. The red lamp is a lamp.

            	|1

            Example: * Two - The second.

            	*: The Yard is a room. The blue lamp is a lamp.

            	|2
            """;
        string At(string place) => Offered(lamps.Replace(place, "|").Replace("|1", "").Replace("|2", ""), "lamp");
        Assert.Equal("lamp, kind of device; red lamp, lamp", At("|1"));
        Assert.Equal("blue lamp, lamp; lamp, kind of device", At("|2"));
        Assert.Equal("lamp, kind of device; red lamp, lamp; blue lamp, lamp", Said(Read(lamps.Replace("|1", "").Replace("|2", "")).Names.Values.Select(d => d.Item).Where(i => i.Name.Contains("lamp"))));
    }

    [Fact]
    public void ARecordIsReadAsItWasSaved()
    {
        var folder = Directory.CreateTempSubdirectory("names").FullName;
        try
        {
            var record = InformRecord.Of(Read("The glory is a number that varies. The lamp is blue."));
            record.Save(InformRecord.In(folder));
            Assert.Equal(record.Names, InformRecord.Load(InformRecord.In(folder))!.Names);
            Assert.Null(InformRecord.Load(Path.Combine(folder, "none")));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
