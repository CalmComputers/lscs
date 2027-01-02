namespace Lightspeed.Intfic;

/// <summary>An instruction Inform 6 can assemble, after "@".</summary>
/// <param name="From">The first version of the Z-machine with it in this
/// form, and the last. Versions 7 and 8 have what version 5 has.</param>
/// <param name="Takes">Its operands, in order. One that can be left out
/// ends in "?". One that starts with "&gt;" is a variable it puts a result
/// in, which in the Z-machine is written after an arrow, and one that
/// starts with "?" is a label it branches to.</param>
internal sealed record Opcode(string Name, int From, int To, string[] Takes, string About)
{
    public static IReadOnlyList<Opcode> ZMachine { get; } = Read(Z, versions: true);
    public static IReadOnlyList<Opcode> Glulx { get; } = Read(G, versions: false);

    /// <summary>Those of one format, by name.</summary>
    public static IEnumerable<Opcode> Of(bool glulx, int version)
    {
        if (glulx) return Glulx;
        if (version > 6) version = 5;
        return ZMachine.Where(o => o.From <= version && version <= o.To);
    }

    public static Opcode? Find(string name, bool glulx, int version) => Of(glulx, version).FirstOrDefault(o => o.Name == name);

    /// <summary>A line for each: its name, for the Z-machine its versions,
    /// what it takes, and after a bar what it does.</summary>
    private static List<Opcode> Read(string table, bool versions) => [.. table.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line =>
    {
        var bar = line.IndexOf(" | ", StringComparison.Ordinal);
        var words = line[..bar].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var range = versions ? words[1].Split('-') : ["0", ""];
        return new Opcode(words[0], int.Parse(range[0]), range is [_, { Length: > 0 } to] ? int.Parse(to) : 9, words[(versions ? 2 : 1)..], line[(bar + 3)..]);
    })];

    // By the Z-Machine Standards Document 1.1, under Inform's names.
    private const string Z = """
        je 3- a b c? d? ?label | Branch if the first value equals any of the others.
        jl 3- a b ?label | Branch if the first value is less than the second.
        jg 3- a b ?label | Branch if the first value is greater than the second.
        jz 3- value ?label | Branch if a value is zero.
        jin 3- object parent ?label | Branch if an object is directly in another.
        test 3- bits flags ?label | Branch if all of the flags are set in the bits.
        test_attr 3- object attribute ?label | Branch if an object has an attribute.
        dec_chk 3- variable value ?label | Take 1 from a variable, and branch if it is now less than the value.
        inc_chk 3- variable value ?label | Add 1 to a variable, and branch if it is now greater than the value.
        check_arg_count 5- number ?label | Branch if this routine was called with at least this many arguments.
        jump 3- label | Go to a label.
        or 3- a b >result | Bitwise or.
        and 3- a b >result | Bitwise and.
        not 3-4 value >result | Bitwise not: every bit is reversed.
        not 5- value >result | Bitwise not: every bit is reversed.
        add 3- a b >result | Add two values.
        sub 3- a b >result | Take the second value from the first.
        mul 3- a b >result | Multiply two values.
        div 3- a b >result | Divide the first value by the second, signed.
        mod 3- a b >result | The remainder of dividing the first value by the second, signed.
        log_shift 5- value places >result | Shift a value left by a number of places, or right if that is negative, filling with zeros.
        art_shift 5- value places >result | Shift a value left by a number of places, or right if that is negative, keeping its sign.
        inc 3- variable | Add 1 to a variable.
        dec 3- variable | Take 1 from a variable.
        random 3- range >result | A random number from 1 to the range. A negative range seeds the generator with it, and 0 makes it unpredictable again.
        store 3- variable value | Give a variable a value.
        load 3- variable >result | Read a variable.
        loadw 3- array index >result | Read a word of an array.
        loadb 3- array index >result | Read a byte of an array.
        storew 3- array index value | Write a word of an array.
        storeb 3- array index value | Write a byte of an array.
        push 3- value | Put a value on the stack.
        pull 3-5 variable | Take a value off the stack, into a variable.
        pull 6-6 stack? >result | Take a value off the stack, or off a stack of your own.
        pop 3-4 | Take a value off the stack and discard it.
        pop_stack 6-6 count stack? | Discard values from the stack, or from a stack of your own.
        push_stack 6-6 value stack ?label | Put a value on a stack of your own, and branch if there was room.
        insert_obj 3- object destination | Move an object, to be the first thing in the destination.
        remove_obj 3- object | Take an object out of what it is in.
        set_attr 3- object attribute | Give an object an attribute.
        clear_attr 3- object attribute | Take an attribute from an object.
        get_sibling 3- object >result ?label | The next object in the same place. Branch if there is one.
        get_child 3- object >result ?label | The first object in an object. Branch if there is one.
        get_parent 3- object >result | What an object is in.
        get_prop 3- object property >result | The value of an object's property, or its default. The property is one or two bytes long.
        get_prop_addr 3- object property >result | The address of an object's property, or 0 if it has none.
        get_prop_len 3- address >result | How many bytes long the property at an address is.
        get_next_prop 3- object property >result | The number of the property after this one, or of the first if this is 0.
        put_prop 3- object property value | Set an object's property, which it must have.
        call 3- routine argument? argument? argument? >result | Call a routine, and keep what it returns.
        call_vs 4- routine argument? argument? argument? >result | Call a routine with up to 3 arguments, and keep what it returns.
        call_vs2 4- routine argument? argument? argument? argument? argument? argument? argument? >result | Call a routine with up to 7 arguments, and keep what it returns.
        call_1s 4- routine >result | Call a routine with no arguments, and keep what it returns.
        call_2s 4- routine argument >result | Call a routine with one argument, and keep what it returns.
        call_vn 5- routine argument? argument? argument? | Call a routine with up to 3 arguments, and discard what it returns.
        call_vn2 5- routine argument? argument? argument? argument? argument? argument? argument? | Call a routine with up to 7 arguments, and discard what it returns.
        call_1n 5- routine | Call a routine with no arguments, and discard what it returns.
        call_2n 5- routine argument | Call a routine with one argument, and discard what it returns.
        ret 3- value | Return a value from this routine.
        rtrue 3- | Return true from this routine.
        rfalse 3- | Return false from this routine.
        ret_popped 3- | Return the value on top of the stack.
        catch 5- >result | Remember this routine's place in the calls, for throw to come back to.
        throw 5- value frame | Return a value from the routine that caught this frame, however deep in calls this is.
        print 3- text | Print the text that is in quotation marks here.
        print_ret 3- text | Print the text that is in quotation marks here and a new line, and return true.
        print_addr 3- address | Print the encoded text at a byte address, such as a dictionary word.
        print_paddr 3- string | Print a string.
        print_obj 3- object | Print an object's short name.
        print_num 3- number | Print a signed number.
        print_char 3- character | Print a ZSCII character.
        print_unicode 5- character | Print a Unicode character.
        check_unicode 5- character >result | Whether a Unicode character can be printed, 1, and typed, 2, or both, 3.
        print_table 5- text width height? skip? | Print a rectangle of text from an array, leaving out so many characters between its lines.
        print_form 6-6 table | Print a table of lines, each with its length before it.
        new_line 3- | Print a new line.
        sread 3-3 text parse | Read a line from the player into the text array, and its words into the parse array.
        sread 4-4 text parse time? routine? | Read a line from the player into the text array, and its words into the parse array. The routine is called each time so many tenths of a second pass.
        aread 5- text parse? time? routine? >key | Read a line from the player into the text array, and its words into the parse array. The routine is called each time so many tenths of a second pass. The result is the key that ended the line.
        read_char 4- device time? routine? >key | Wait for the player to press a key. The device is always 1. The routine is called each time so many tenths of a second pass.
        tokenise 5- text parse dictionary? flag? | Find the words of a text array, in the game's dictionary or another, and put them in a parse array.
        encode_text 5- text length from coded | Encode text as a dictionary word is.
        scan_table 4- value table length form? >result ?label | Find a value in a table, and branch if it is there. The result is its address, or 0.
        copy_table 5- from to size | Copy bytes from one array to another. If "to" is 0, the first is filled with zeros.
        split_window 3- lines | Give the upper window so many lines, or none.
        set_window 3- window | Print in another window: 0 for the lower, 1 for the upper.
        erase_window 4- window | Clear a window, or with -1 clear the whole screen and close the upper window.
        erase_line 4- value | With 1, clear from the cursor to the end of its line.
        set_cursor 4- line column window? | Move the cursor in the upper window. Both count from 1. Only version 6 has the window.
        get_cursor 4- array | Put the cursor's line and column in the first two words of an array.
        set_text_style 4- style | 0 is roman, 1 reverse, 2 bold, 4 italic, and 8 fixed width.
        set_colour 5- foreground background window? | Change the colours of text, by number: 1 is the default, and 2 to 9 are black to white. Only version 6 has the window.
        set_true_colour 5- foreground background window? | Change the colours of text, each given as 15 bits. Only version 6 has the window.
        set_font 5- font >result | Change the font: 1 is normal, 3 is graphics, and 4 is fixed width. The result is the font before, or 0 if there is no such font.
        buffer_mode 4- flag | Whether words are kept whole at the end of a line: 1 for yes, 0 for no.
        buffer_screen 6-6 mode >result | Whether the screen may be drawn late: 1 for yes, 0 for no, and -1 to draw it now.
        output_stream 3- stream table? width? | Turn an output stream on, or off with its number below zero: 1 is the screen, 2 the transcript, 3 an array, and 4 a record of commands. Only version 6 has the width.
        input_stream 3- stream | Where commands are read from: 0 is the keyboard, and 1 a file.
        sound_effect 3- number? effect? volume? routine? | Play a sound. The effect is 1 to prepare it, 2 to start, 3 to stop, and 4 to unload. Sounds 1 and 2 are a high and a low beep.
        show_status 3-3 | Draw the status line again.
        save 3-3 ?label | Save the game, and branch if that worked.
        save 4-4 >result | Save the game. The result is 0 if that failed, 1 if it worked, and 2 when the game has just been restored to here.
        save 5- table? bytes? name? >result | Save the game, or an array to a file. The result is 0 if that failed, 1 if it worked, and 2 when the game has just been restored to here.
        restore 3-3 ?label | Restore a saved game.
        restore 4-4 >result | Restore a saved game. The result is 0 if that failed.
        restore 5- table? bytes? name? >result | Restore a saved game, or an array from a file. The result is 0 if that failed.
        save_undo 5- >result | Save the game in memory. The result is 0 if that failed, 1 if it worked, 2 when it has just been restored to here, and -1 if the interpreter can't.
        restore_undo 5- >result | Go back to what save_undo kept. The result is 0 if that failed.
        restart 3- | Start the game again.
        quit 3- | End the game at once.
        verify 3- ?label | Branch if the game's file is undamaged.
        piracy 5- ?label | Branch if the game is genuine, which every interpreter says it is.
        nop 3- | Do nothing.
        draw_picture 6-6 picture line? column? | Draw a picture.
        picture_data 6-6 picture array ?label | Put a picture's height and width in an array, and branch if there is such a picture.
        erase_picture 6-6 picture line? column? | Clear the place a picture would be drawn in.
        picture_table 6-6 table | Say which pictures are about to be needed.
        set_margins 6-6 left right window? | Set the margins of a window.
        move_window 6-6 window line column | Move a window on the screen.
        window_size 6-6 window height width | Change the size of a window.
        window_style 6-6 window flags operation? | Change a window's wrapping, scrolling, transcript, and buffering.
        get_wind_prop 6-6 window number >result | Read one of a window's properties.
        put_wind_prop 6-6 window number value | Write one of a window's properties.
        scroll_window 6-6 window pixels | Scroll a window up, or down if that is negative.
        read_mouse 6-6 array | Put the mouse's position, buttons, and menu choice in an array.
        mouse_window 6-6 window | Keep the mouse in one window, or let it out with -1.
        make_menu 6-6 number table ?label | Add a menu, or remove it if the table is 0, and branch if that worked.
        """;

    // By the Glulx specification 3.1.3.
    private const string G = """
        nop | Do nothing.
        add a b >result | Add two values.
        sub a b >result | Take the second value from the first.
        mul a b >result | Multiply two values.
        div a b >result | Divide the first value by the second, signed.
        mod a b >result | The remainder of dividing the first value by the second, signed.
        neg value >result | A value with its sign changed.
        bitand a b >result | Bitwise and.
        bitor a b >result | Bitwise or.
        bitxor a b >result | Bitwise exclusive or.
        bitnot value >result | Bitwise not: every bit is reversed.
        shiftl value places >result | Shift a value left, filling with zeros.
        sshiftr value places >result | Shift a value right, keeping its sign.
        ushiftr value places >result | Shift a value right, filling with zeros.
        jump ?label | Go to a label.
        jz value ?label | Branch if a value is zero.
        jnz value ?label | Branch if a value is not zero.
        jeq a b ?label | Branch if two values are equal.
        jne a b ?label | Branch if two values are not equal.
        jlt a b ?label | Branch if the first value is less than the second, signed.
        jge a b ?label | Branch if the first value is at least the second, signed.
        jgt a b ?label | Branch if the first value is greater than the second, signed.
        jle a b ?label | Branch if the first value is at most the second, signed.
        jltu a b ?label | Branch if the first value is less than the second, unsigned.
        jgeu a b ?label | Branch if the first value is at least the second, unsigned.
        jgtu a b ?label | Branch if the first value is greater than the second, unsigned.
        jleu a b ?label | Branch if the first value is at most the second, unsigned.
        jumpabs address | Go to an address.
        call routine count >result | Call a routine with so many arguments from the stack, the first on top.
        callf routine >result | Call a routine with no arguments.
        callfi routine argument >result | Call a routine with one argument.
        callfii routine argument argument >result | Call a routine with two arguments.
        callfiii routine argument argument argument >result | Call a routine with three arguments.
        tailcall routine count | Call a routine with so many arguments from the stack, and return what it returns.
        return value | Return a value from this routine.
        catch >token ?label | Keep this place in the calls for throw to come back to, and branch.
        throw value token | Go back to the catch that gave a token, which then stores the value and doesn't branch.
        copy value >result | Copy a value.
        copys value >result | Copy a 16-bit value.
        copyb value >result | Copy an 8-bit value.
        sexs value >result | Extend the sign of a 16-bit value to 32 bits.
        sexb value >result | Extend the sign of an 8-bit value to 32 bits.
        aload array index >result | Read a 32-bit word of an array.
        aloads array index >result | Read a 16-bit value from an array.
        aloadb array index >result | Read a byte of an array.
        aloadbit address bit >result | Read one bit, counted from an address.
        astore array index value | Write a 32-bit word of an array.
        astores array index value | Write a 16-bit value in an array.
        astoreb array index value | Write a byte of an array.
        astorebit address bit value | Write one bit, counted from an address.
        push value | Put a value on the stack.
        pull >result | Take a value off the stack.
        stkcount >result | How many values this routine has on the stack.
        stkpeek position >result | Read a value on the stack and leave it there. The top is 0.
        stkswap | Swap the top two values on the stack.
        stkroll count places | Rotate the top values on the stack, upward, or downward if the places are negative.
        stkcopy count | Put copies of the top values on the stack.
        streamchar character | Print a Latin-1 character.
        streamunichar character | Print a Unicode character.
        streamnum number | Print a signed number.
        streamstr string | Print a string.
        getstringtbl >result | The address of the table that strings are decoded with.
        setstringtbl address | Change the table that strings are decoded with.
        getiosys >system >rock | Which output system is in use, and its rock.
        setiosys system rock | Change where printing goes: 0 is nowhere, 1 a routine, which is the rock, and 2 Glk.
        glk selector count >result | Call a Glk function by its number, with so many arguments from the stack, the first on top.
        gestalt selector value >result | Ask what the interpreter can do.
        random range >result | A random number from 0 to one less than the range. With a negative range it is from just above that to 0, and with 0 it is any number.
        setrandom seed | Make random numbers repeat from a seed, or with 0 make them unpredictable.
        getmemsize >result | How many bytes of memory there are.
        setmemsize size >result | Change how much memory there is. The result is 0 if that worked.
        mzero count address | Fill memory with zeros.
        mcopy count from to | Copy bytes from one address to another.
        malloc size >address | Take a block of memory from the heap. The result is 0 if that failed.
        mfree address | Give back a block of memory from the heap.
        linearsearch key keysize start structsize count keyoffset options >result | Search an array of structures from the start.
        binarysearch key keysize start structsize count keyoffset options >result | Search an array of structures that is in order of their keys.
        linkedsearch key keysize start keyoffset nextoffset options >result | Search a linked list of structures.
        save stream >result | Save the game to a Glk stream. The result is 0 if that worked, 1 if it failed, and -1 when the game has just been restored to here.
        restore stream >result | Restore a game from a Glk stream. The result is 1 if that failed.
        saveundo >result | Save the game in memory. The result is 0 if that worked, 1 if it failed, and -1 when it has just been restored to here.
        restoreundo >result | Go back to what saveundo kept. The result is 1 if that failed.
        hasundo >result | Whether there is anything to undo: 0 if there is, 1 if not.
        discardundo | Forget the last thing that saveundo kept.
        protect address length | Keep a stretch of memory as it is through restart, restore, and undo.
        restart | Start the game again.
        quit | End the game at once.
        verify >result | Whether the game's file is undamaged: 0 if it is.
        debugtrap value | Stop in the interpreter's debugger, if it has one.
        accelfunc number routine | Have the interpreter do the work of one of the library's routines, by its number.
        accelparam number value | Tell the interpreter a value that accelerated routines need.
        numtof number >result | A number as a float.
        ftonumz float >result | A float as a number, rounded towards zero.
        ftonumn float >result | A float as a number, rounded to the nearest.
        ceil float >result | A float rounded up.
        floor float >result | A float rounded down.
        fadd a b >result | Add two floats.
        fsub a b >result | Take the second float from the first.
        fmul a b >result | Multiply two floats.
        fdiv a b >result | Divide the first float by the second.
        fmod a b >remainder >quotient | Divide the first float by the second, for the remainder and the whole quotient.
        sqrt float >result | The square root of a float.
        exp float >result | e to the power of a float.
        log float >result | The natural logarithm of a float.
        pow a b >result | The first float to the power of the second.
        sin float >result | The sine of an angle in radians.
        cos float >result | The cosine of an angle in radians.
        tan float >result | The tangent of an angle in radians.
        asin float >result | The angle, in radians, with this sine.
        acos float >result | The angle, in radians, with this cosine.
        atan float >result | The angle, in radians, with this tangent.
        atan2 y x >result | The angle, in radians, of a point from the origin.
        jfeq a b tolerance ?label | Branch if two floats are within a tolerance of each other.
        jfne a b tolerance ?label | Branch if two floats are not within a tolerance of each other.
        jflt a b ?label | Branch if the first float is less than the second.
        jfle a b ?label | Branch if the first float is at most the second.
        jfgt a b ?label | Branch if the first float is greater than the second.
        jfge a b ?label | Branch if the first float is at least the second.
        jisnan float ?label | Branch if a float is not a number.
        jisinf float ?label | Branch if a float is infinite.
        dload address >low >high | Read a double from memory.
        dstore address high low | Write a double to memory.
        numtod number >low >high | A number as a double.
        dtonumz high low >result | A double as a number, rounded towards zero.
        dtonumn high low >result | A double as a number, rounded to the nearest.
        ftod float >low >high | A float as a double.
        dtof high low >result | A double as a float.
        dceil high low >low >high | A double rounded up.
        dfloor high low >low >high | A double rounded down.
        dadd high low high low >low >high | Add two doubles.
        dsub high low high low >low >high | Take the second double from the first.
        dmul high low high low >low >high | Multiply two doubles.
        ddiv high low high low >low >high | Divide the first double by the second.
        dmodr high low high low >low >high | The remainder of dividing the first double by the second.
        dmodq high low high low >low >high | The whole quotient of dividing the first double by the second.
        dsqrt high low >low >high | The square root of a double.
        dexp high low >low >high | e to the power of a double.
        dlog high low >low >high | The natural logarithm of a double.
        dpow high low high low >low >high | The first double to the power of the second.
        dsin high low >low >high | The sine of an angle in radians.
        dcos high low >low >high | The cosine of an angle in radians.
        dtan high low >low >high | The tangent of an angle in radians.
        dasin high low >low >high | The angle, in radians, with this sine.
        dacos high low >low >high | The angle, in radians, with this cosine.
        datan high low >low >high | The angle, in radians, with this tangent.
        datan2 high low high low >low >high | The angle, in radians, of a point from the origin. The first double is y, and the second x.
        jdeq high low high low high low ?label | Branch if two doubles are within a tolerance, the third, of each other.
        jdne high low high low high low ?label | Branch if two doubles are not within a tolerance, the third, of each other.
        jdlt high low high low ?label | Branch if the first double is less than the second.
        jdle high low high low ?label | Branch if the first double is at most the second.
        jdgt high low high low ?label | Branch if the first double is greater than the second.
        jdge high low high low ?label | Branch if the first double is at least the second.
        jdisnan high low ?label | Branch if a double is not a number.
        jdisinf high low ?label | Branch if a double is infinite.
        """;
}
