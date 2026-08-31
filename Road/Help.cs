namespace Lightspeed.Road;

/// <summary>The manual: the overview, an entry per statement, the
/// concept topics, and the recipe book. Reading it never spends a
/// turn. Content lives here so World.cs stays the machinery; every
/// number and wiring in the tricks was run against the engine before
/// it was written down.</summary>
internal static class Help
{
    public static IReadOnlyList<string> For(string topic)
    {
        var key = string.Join(' ', topic.Trim().ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (key.Length == 0)
            return Overview;
        return Entries.TryGetValue(key, out var entry)
            ? entry
            : new[] { "There's no help for that." };
    }

    private static readonly string[] Overview =
    {
        "Statements: look (l), north, east, south, west (n, e, s, w), wait (z),"
            + " dig (d), describe, echo, help (h), make (m), link (li), unlink (u),"
            + " links, pull (pu), press (pr), type (t), collapse (c), copy (co),"
            + " fuse (f), scale (sca), rename (r), know (k), order (o), export,"
            + " import, keep, transcend (tr), scrap (sc).",
        "Anything else is an expression or a definition: 2 + 3, profit = 40 + 2,"
            + " profit > 100, lever1.o.",
        "An alias yields to a name: after s = 0, s is the variable and south"
            + " still walks; scrap s and s walks again.",
        "Closer looks: help and a statement (help collapse), or help expressions,"
            + " help wires, help machines.",
        "help tricks is the recipe book: fourteen contraptions, from a turn"
            + " counter to a prime detector.",
    };

    private static readonly Dictionary<string, string[]> Entries = Build();

    private static Dictionary<string, string[]> Build()
    {
        var entries = new Dictionary<string, string[]>();
        void Add(string[] lines, params string[] keys)
        {
            foreach (var key in keys)
                entries[key] = lines;
        }

        // ── Statements ──

        Add(new[]
        {
            "look (l) - the room: its name, its description, what you perceive,"
                + " and the exits.",
            "look thing - the closer look: a lever's position, a lamp's light, a"
                + " machine's size and wires, each driven wire naming its driver.",
            "look expr - any expression's kind and value: look profit, look 2 + 2.",
        }, "look", "l");

        Add(new[]
        {
            "north, east, south, west (n, e, s, w) - walk. Arriving is a look.",
            "A wall refuses; dig makes the door.",
        }, "north", "n", "east", "e", "south", "s", "west", "w");

        Add(new[]
        {
            "wait (z) - spends the turn and nothing else; the world ticks once.",
            "Signals travel one link per tick, so waiting is how you watch them go.",
        }, "wait", "z");

        Add(new[]
        {
            "dig (d) direction [name] - makes the room on the other side, joined"
                + " both ways, without stepping in.",
            "dig north The Math Room",
        }, "dig", "d");

        Add(new[]
        {
            "describe text - gives this room the description; describe alone"
                + " takes it away.",
        }, "describe");

        Add(new[]
        {
            "echo text - the world says it back.",
        }, "echo");

        Add(new[]
        {
            "help (h) [statement or topic] - this manual. It never spends a turn.",
            "Topics: expressions, wires, machines, tricks.",
        }, "help", "h");

        Add(new[]
        {
            "make (m) kind [name] - mints a thing here: nand, lever, bell, lamp,"
                + " button, panel, gauge.",
            "Left unnamed it numbers itself: make nand is nand1.",
            "The nand computes; the rest are hands, eyes, and ears: pull a lever,"
                + " press a button, type on a panel; a lamp shows a level, a bell"
                + " rings on an edge, a gauge speaks a value.",
        }, "make", "m");

        Add(new[]
        {
            "link (li) a to b - wires a's output to b's first open input. Dotted"
                + " names address wires exactly: link lever1 to adder.ib.",
            "A wire that doesn't exist is created by linking; a wire takes one"
                + " driver; links span rooms; a link copies once per tick.",
        }, "link", "li");

        Add(new[]
        {
            "unlink (u) a from b - takes the wire between them away, whichever"
                + " way it ran.",
        }, "unlink", "u");

        Add(new[]
        {
            "links from x / links to x - every link touching x, one per line.",
        }, "links");

        Add(new[]
        {
            "pull (pu) lever - flips it between off (0) and on (-1), all 64 wires"
                + " as one. In its room only.",
        }, "pull", "pu");

        Add(new[]
        {
            "press (pr) button - the one-tick pulse: o goes to -1 for this turn"
                + " and lets go by the next.",
            "The clock's edge. Pressing again while it's live holds it down.",
        }, "press", "pr");

        Add(new[]
        {
            "type (t) expr on panel - puts the value on the panel's o wire and"
                + " speaks it. Ints only.",
            "type 6 * 7 on panel1",
        }, "type", "t");

        Add(new[]
        {
            "collapse (c) expr [as name] - the expression becomes a machine in"
                + " the room, every operator its real nand network.",
            "Free names are sampled into ports (ia, ib, ...); dotted wires arrive"
                + " pre-linked; literals are baked in.",
            "A lone operator is its general machine: collapse + is the 571-nand"
                + " adder, waiting for two links.",
            "A mask is a width: collapse (x + y) and 255 is the 67-nand 8-bit"
                + " adder - the optimizer sweeps whatever the mask kills.",
        }, "collapse", "c");

        Add(new[]
        {
            "copy (co) machine [as name] - a duplicate, here: the same circuit,"
                + " wires holding what the original's hold, memory included,"
                + " linked to nothing.",
        }, "copy", "co");

        Add(new[]
        {
            "fuse (f) a with b [as name] - welds two machines or nands into one."
                + " Every link between them becomes internal wiring, free of tick"
                + " delay; outside links follow onto the weld.",
            "Inputs are renamed ia onward, outputs oa onward, and both parts'"
                + " outputs are kept. Their state carries: a set latch stays set.",
            "A loop between the parts becomes memory - or an oscillator, which"
                + " hums.",
        }, "fuse", "f");

        Add(new[]
        {
            "scale (sca) machine n - the machine again, n times over: n"
                + " independent replicas in one shell, in place.",
            "Replica wires are numbered - replica 3's first input is ia3, its"
                + " first output oa3. Links follow onto replica 1; every replica"
                + " starts as a copy, memory included.",
        }, "scale", "sca");

        Add(new[]
        {
            "transcend (tr) machine - dismisses it from physical space: in no"
                + " room,"
                + " perceived nowhere, still running, still linked, reached by"
                + " name.",
            "Collapse is the invocation; transcend is the dismissal. scrap still"
                + " takes it.",
        }, "transcend", "tr");

        Add(new[]
        {
            "know (k) machine - reads its behaviour back as logic over its"
                + " inputs,"
                + " one line per output: know on a fused latch says oa = a nand ob.",
            "Constants read as themselves. Arithmetic - bits that don't rhyme -"
                + " and anything too deep is beyond knowing.",
        }, "know", "k");

        Add(new[]
        {
            "rename (r) old to new - a thing or a variable takes the new name,"
                + " and every link follows.",
            "Naming is language, not touch: it works from anywhere, transcended"
                + " machines included.",
        }, "rename", "r");

        Add(new[]
        {
            "order (o) a before b / order a after b - moves a thing in the"
                + " world's running order.",
            "The circuit is indifferent - signals cross links one tick per hop"
                + " regardless - but order decides what speaks first when several"
                + " senses have news in one turn, and how a room lists its"
                + " things.",
        }, "order", "o");

        Add(new[]
        {
            "export machine - writes it to a .rm file through the save dialog:"
                + " circuit, wires, memory. Links stay behind.",
            "Spends no turn; files are outside the world.",
        }, "export");

        Add(new[]
        {
            "import - picks a .rm file, and the machine in it appears here."
                + " Activating a .rm file anywhere does the same.",
        }, "import");

        Add(new[]
        {
            "keep machine [as name] - saves it to your presets, beside the"
                + " built-in ones.",
            "The Presets list (alt p, or tab over) is both shelves together:"
                + " Enter materializes the one under the cursor here, Delete"
                + " removes a kept one.",
        }, "keep", "presets", "preset");

        Add(new[]
        {
            "scrap (sc) name - unmakes a thing or a variable, and every link"
                + " touching it.",
            "Scrapping what took an alias's name (s = 0) gives the alias back"
                + " to its statement.",
        }, "scrap", "sc");

        // ── Topics ──

        Add(new[]
        {
            "Anything that is not a statement is an expression, evaluated,"
                + " spoken, and discarded; name = expr keeps it. Assignment"
                + " samples once.",
            "Kinds: ints, reals, texts (typed in quotes; + joins them), and"
                + " operators themselves - a lone + is a value you can store or"
                + " collapse.",
            "Loosest to tightest: the gate words (nand nor and or xor),"
                + " comparisons (> < >= <= == <>), + -, * /, unary - and not,"
                + " brackets.",
            "Truth is material: a comparison answers -1 - all 64 wires high, so"
                + " the gate words combine answers and not flips them - or 0."
                + " x <> 0 makes that shape from any number.",
            "The gate words are bitwise, 64 wires in parallel, which is why"
                + " 1 nand 1 is -2.",
            "Spaces vanish: net income reaches netincome.",
            "A statement's full word refuses as a name; its alias (s, c, li) is"
                + " free to take, yields while taken, and scrap gives it back.",
        }, "expressions", "expression");

        Add(new[]
        {
            "A thing's wires are named: inputs start with i, outputs with o"
                + " (ia, ib, o, oa1).",
            "Linking creates a wire; reading never does - an unlinked name"
                + " refuses.",
            "One driver per wire, and outputs can't be driven. Reading is free"
                + " anywhere an operand goes: adder.o + 1.",
            "A link copies its source once per tick, so distance is time; links"
                + " span rooms.",
            "Senses are the exception: a link into a bell, gauge, or lamp copies"
                + " after the turn has computed, so observers perceive the"
                + " present. Computation keeps its clock.",
            "An open input can be driven by hand: m.ia = 5 lands the value with"
                + " nothing holding it there. Outputs refuse, and so does a wire"
                + " something already drives.",
            "Variables are placeless wires: link profit to bell1 is legal, and a"
                + " driven variable refuses assignment until unlinked.",
        }, "wires", "wire");

        Add(new[]
        {
            "A machine is a nand network made matter. collapse builds one; look"
                + " counts its gates; link and unlink rewire its ports.",
            "A port holds its sample until something is linked in, and holds the"
                + " last copy when unlinked.",
            "Internal time is free: a machine settles within the tick, however"
                + " deep, and its outputs reach links on the next.",
            "fuse welds two into one, and a loop inside is memory; a loop that"
                + " can't settle hums, once when it starts and once when it"
                + " stops. copy duplicates, scale replicates, transcend dismisses"
                + " to computational space.",
            "Only ints collapse. Reals refuse: their arithmetic is not a circuit.",
        }, "machines", "machine");

        // ── The recipe book ──

        Add(new[]
        {
            "The recipe book. help with a name for the wiring:",
            "turn counter - the world counts its turns.",
            "tally clicker - press to count.",
            "sticky flag - remembers it ever happened.",
            "burning fuse - a bell, three turns later.",
            "glitch - hear a wrong answer happen.",
            "max - there is no if.",
            "difference lamp - equality without comparisons.",
            "ghost machinery - a room that reacts, and nothing is there.",
            "metronome - the simplest oscillator.",
            "garbage - hardware cannot refuse.",
            "squaring desk - type a number, hear its square.",
            "yin-yang - the useless machine.",
            "fibonacci - the sequence, one term per turn.",
            "primes - time is the loop.",
        }, "tricks", "trick");

        Add(new[]
        {
            "x = 0",
            "collapse x + 1 as counter",
            "link counter.o to counter.ia",
            "A machine fed its own output adds one every tick, forever. make"
                + " gauge, link counter to gauge1, and the world counts aloud.",
        }, "turn counter", "counter");

        Add(new[]
        {
            "c = 0",
            "b = 0",
            "collapse c + (b and 1) as tally",
            "link tally.o to tally.ia",
            "make button",
            "link button1 to tally.ib",
            "b and 1 cuts the button's all-ones pulse down to exactly one, for"
                + " exactly one tick: press to count, tally.o to check.",
        }, "tally clicker", "clicker");

        Add(new[]
        {
            "u = 0",
            "v = 0",
            "collapse u or v as sticky",
            "link sticky.o to sticky.ia",
            "Whatever you link into ib: once it goes nonzero, the output feeds"
                + " itself forever. A lamp on sticky stays lit if profit ever"
                + " crossed the line, even for one tick. Scrap it to forget.",
        }, "sticky flag", "sticky");

        Add(new[]
        {
            "a = 0",
            "collapse a as d1",
            "collapse a as d2",
            "collapse a as d3",
            "make button",
            "make bell",
            "link button1 to d1, link d1 to d2, link d2 to d3, link d3 to bell1.",
            "A passthrough is zero nands, but the link into it still costs a"
                + " tick: press, and the bell rings two turns later. Fuse the"
                + " stages together and the delay is gone - welds are free of"
                + " time.",
        }, "burning fuse", "burn");

        Add(new[]
        {
            "a = 1",
            "b = 2",
            "collapse a + b as s1",
            "link a to s1.ia",
            "link b to s1.ib",
            "collapse s1.o + a as s2",
            "link a to s2.ib",
            "make gauge",
            "link s2 to gauge1",
            "Now a = 10: the gauge says 13 in the same breath - the old sum plus"
                + " the new a - and 22 a turn later. That wrong number is a"
                + " propagation hazard, hardware's oldest gremlin. fuse s1 with"
                + " s2 and it can never speak again.",
        }, "glitch");

        Add(new[]
        {
            "a = 7",
            "b = 12",
            "(a > b and a) or (a <= b and b)",
            "Answers 12. A comparison is a mask - all wires or none - so and"
                + " keeps a number and or merges the survivors. Collapse it as"
                + " max and the machine has no if inside, because there is no if"
                + " to have.",
        }, "max");

        Add(new[]
        {
            "a = 5",
            "b = 5",
            "collapse a xor b as same",
            "link a to same.ia",
            "link b to same.ib",
            "make lamp",
            "link same to lamp1",
            "Dark while every bit agrees, lit the moment one differs: an equality"
                + " comparator with no comparison in it.",
        }, "difference lamp");

        Add(new[]
        {
            "Build something that reacts - the alarm, the sticky flag - then"
                + " fuse it into one machine and transcend it.",
            "The room is bare, and the bell still rings. Transcended machines run"
                + " on in computational space, reached only by name; scrap still"
                + " takes one.",
        }, "ghost machinery", "ghost");

        Add(new[]
        {
            "make nand",
            "link nand1 to nand1",
            "An output fed to its own input swings forever. make bell, link nand1"
                + " to bell1: it rings every fourth turn - the loop is two delays"
                + " around, the gate and the wire, so each half of the swing"
                + " lasts two ticks.",
            "Fuse a ring of three nands instead and the loop hums: the same"
                + " swing, compressed inside the weld.",
        }, "metronome");

        Add(new[]
        {
            "5 / 0 refuses: you can't divide by zero. The machine can't refuse"
                + " anything.",
            "collapse / as div",
            "div.o",
            "It answers -1, all 64 wires high - the defined garbage every divider"
                + " answers when the divisor is nothing. Two levels of the world,"
                + " disagreeing on purpose.",
        }, "garbage");

        Add(new[]
        {
            "r = 0",
            "collapse r * r as square",
            "make panel",
            "make gauge",
            "link panel1 to square.ia",
            "link square to gauge1",
            "type 12 on panel1",
            "The gauge answers 144 in the same breath. Every type-in-hear-out"
                + " instrument is this shape: a panel for fingers, a machine for"
                + " thought, a gauge for the answer.",
        }, "squaring desk", "desk");

        Add(new[]
        {
            "a = 42",
            "b = 7",
            "collapse - as ying",
            "collapse + as yang",
            "link a to ying.ia, link b to ying.ib, link ying to yang, link b to"
                + " yang.ib.",
            "fuse ying with yang as useless",
            "One machine, 1209 nands, computing a minus b plus b. useless.ob"
                + " answers exactly what a holds. Perfectly balanced; entirely"
                + " pointless.",
        }, "yin-yang", "yin yang", "yinyang");

        Add(new[]
        {
            "x = 0",
            "y = 1",
            "collapse x + y as fib",
            "link fib.o to fib.ib",
            "link fib.ib to fib.ia",
            "make gauge",
            "link fib to gauge1",
            "Each tick the pair (ia, ib) becomes (ib, o), which is the recurrence"
                + " itself: the gauge counts 8, 13, 21, 34 - the setup turns"
                + " ticked too - one term per turn, for as long as you can wait.",
        }, "fibonacci", "fib");

        Add(new[]
        {
            "A project: the language has no loops, so time is the loop.",
            "d = 1",
            "collapse d + 1 as count",
            "p = 91",
            "collapse p - (p / count.o) * count.o as rem",
            "collapse (rem.o == 0) and (count.o < p) as hit",
            "u = 0",
            "v = 0",
            "collapse u or v as sticky",
            "link sticky.o to sticky.ia",
            "link hit to sticky.ib",
            "make lamp",
            "link sticky to lamp1",
            "link count.o to count.ia",
            "The last link is the ignition - light it last, and no divisor slips"
                + " past while you build. The counter walks candidates, rem takes"
                + " p mod each, and the flag remembers any that fit: the lamp"
                + " lights for 91 (7 times 13) and never for a prime. One divisor"
                + " per turn, watched.",
        }, "primes", "prime detector", "prime");

        return entries;
    }
}
