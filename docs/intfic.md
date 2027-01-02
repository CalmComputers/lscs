# Intfic

Intfic plays text worlds, and makes them: section 9 is the game
creator, for Inform 7, Inform 6, TADS 3, Dialog, CalmDialog, and CalmAdventure. The worlds are of two kinds: a story file, played by an
interpreter on this machine, and a MUD, reached over Telnet. Each
instance is one world with its own transcript and input, and we switch
between worlds through Lightspeed's task switcher. Opening a story file
(`.z1` to `.z8`, `.zblorb`, `.zlb`, `.ulx`, `.gblorb`, `.glb`,
`.blorb`, `.blb`, TADS's `.gam` and `.t3`, Dialog's `.aastory`, and
CalmAdventure's `.cax`) plays it; opening a `.mud` world file connects to it;
opening an Inform 7 project or extension (`.i7x`), an Inform 6 source (`.inf`), a TADS 3 project or
source (`.t3m`, `.t`), a Dialog source (`.dg`), a CalmDialog source (`.cd`), or a CalmAdventure source
(`.cas`) opens it in the game creator.
Launching Intfic by name opens an empty console, where the palette's
Connect, Open, and the "IDE:" command for each language are the ways on.

## 1. Worlds

What is running is an `IWorld` (`World.cs`): `StoryWorld` or
`MudWorld`. It reports to its instance through `IWorldHost` - the
world's own lines, which triggers see; the client's notices
("Connecting...", "The story has ended."), which they do not; an echo of
the reader's command, written into the transcript and not spoken; the
status line; what the input is for (a line, a password, one key, or
nothing); and a file to be named. The instance owns the console, the
dialogs, sounds, and buffers, and nothing of the world's transport.

## 2. Stories

A story is played by an interpreter in a process of its own, linked
against RemGlk, which reports the story's windows as JSON on its output
and reads input as JSON (`StoryProcess.cs`, `StoryWorld.cs`; the
protocol is `Intfic\native\remglk\docs.html`). Bocfel plays Z-code and
Git plays Glulx (`glulx-git.exe`, since `git.exe` is something else); a
`.blorb` is played by whichever its executable chunk names. tadsr, Gargoyle's Glk port of TADS, plays TADS 2 and TADS 3.
It is the one that is not MIT-licensed: it is GPL 2, and a program of its
own. They are built from source in `Intfic\native` and ship
beside the assembly in `interpreters\`; `native\PATCHES.md` says what
was changed and why.

Git is the fast Glulx interpreter: it translates a story's code into a form
of its own as it runs. We give it 16 megabytes for that and 128 for undo, which
in a game as big as Counterfeit Monkey is about a thousand turns. It uses the
undo memory only as turns are taken (`native\PATCHES.md` has the measurements).
Its saves and those of Glulxe, which we had before it, are interchangeable. It
can't play games made with old versions of Superglus.

aavm plays `.aastory` files, which are for the Å-machine, and is ours
(`native\aamachine\aavm.c`), written to the specification. The Å-machine is
what Dialog was given of its own: where the Z-machine has bytes and routines,
it has the parts of a Prolog, so matching a rule, and going back to try
the next, are instructions. A value is a tagged 16-bit word: an object, a
word of the dictionary, a character, a number to 16383, a list, or a variable
not yet known. It says nothing of a screen. Its output is text in named
divisions with styles, links, and status areas, for the interpreter to show
as it can. aavm has the status area at the top, undo to 200 turns, saves,
which the Dialog Project's own engine can read and it theirs, and
transcripts. It tells a game that it has no links, colours, or alignment, and
shows a picture or a sound as its description. `--seed <number>` fixes its
random numbers; nothing here uses that yet.

CalmAdventure is the exception: a library of our own,
`calmadventure.dll`, that compiles games as well as playing them, and has no
process. `CalmAdventureSession` starts a thread in it with the arguments that
its `ca` program would have, such as `glk <story>`, and passes the same JSON to
and fro. The library never calls us: a world asks it for the next message on
its tick, so a reload of Intfic leaves nothing of ours behind in it. The
library itself is never unloaded, as a game may still be on its way out. There
is no process to kill, so a game or a compile that goes round for ever is told
to stop, and looks for that each time round. A panic in it is the end of that
session and is said, but running out of memory would take Lightspeed with it. It is not in this repository. Building Intfic builds it
with cargo from the checkout beside this one, `..\calmadventure`, so what
ships is whatever is in that checkout. It has no releases of its own.

The Settings screen has a path for each of the five, blank for ours: the
folder the interpreter is in, which Browse picks, or a program by any name,
typed. It is read each time one is started, so a change applies to the next
story or compile, and CalmAdventure's is used to compile as well as to play.
Pointing it at the CalmAdventure checkout's `target\release` runs what cargo
last built there, without building Intfic again. A library that isn't ours is
loaded from a copy in the temporary folder, so cargo can write over it, and
one that has been written over is loaded afresh the next time it is needed. A path with nothing at it is an error rather than a return to ours.

The story's text is read as lines into the transcript and spoken. The
last line of each turn is said too, unless it is a bare `>`: a prompt
that asks something ("What is your name?") is heard, the bare one is
not. The command entered is echoed into the transcript as `> look`,
unspoken, as the reader typed it.

Ctrl+I, Status Line, reads the status line: where we are, the score,
the turns, with the runs of spaces that lay it out on screen read as
pauses. It is not spoken as it changes, since it changes every turn.

When the story wants one key rather than a command - "press any key",
a menu - every key goes to it as it is pressed, and Enter, the arrows,
Escape, Backspace, and the function keys go by name. Tab still moves to
the transcript unless the console's keys are locked (section 4), and Intfic's own commands keep their keys. While a key
is wanted, the lines of the story's upper window that change are said,
which is how a menu's cursor is heard to move. The Inform 6 library marks
the choice with a ">" in front of it, so a move rewrites two lines, the
marker off one and onto the next: lines are compared without the marker,
and when it is all that moved, only the choice it landed on is said,
without it.

A text window beside the story's own is a pane, and is said after the
story's text. TADS 3 draws its menus in one - hints, instructions - and
draws the whole of it again at every key, so what is said is the choice the
cursor is on, and on a page, the lines after those already heard: the next
hint, not the ones before it. A pane that goes out of view is said again
when it comes back.

Saving, restoring, and a transcript are the story's own commands; the
file is named in Lightspeed's file dialogs, in the story's folder until
a save has been made somewhere else. A story with a timer gets its
ticks.

A story's sounds and music are played by us, not by its interpreter, which
only reports them (`StorySounds.cs`; section 7 has the volumes):

- Z-code and Glulx have the sounds of their blorb, by number, on Glk's
  channels. A story that isn't a blorb has the `.blb` or `.blorb` of its name
  beside it, if it is Z-code. A sound that loops, or is 30 seconds or longer,
  is music, unless it is an AIFF, which Blorb keeps for effects.
- TADS has SOUND tags, with HTML TADS's four layers, each playing one sound at
  a time and queueing the rest. BACKGROUND is music and the others are
  effects. A sound is a resource in the game or its `.3r0` or `.rs0` files, or
  else a file in the story's folder.
- CalmAdventure has `play sound` and `play music`, of files in the story's
  folder, or beside its source when it is played from the game creator.

They can be MP3, WAV, FLAC, Ogg, or Opus, and an uncompressed AIFF, which is
turned into a WAV first (`SoundFiles.cs`). MIDI and MOD are not played. What is
inside a story is written to a temporary folder as it is needed, and deleted
with the instance. A game's last sound effect is heard out after it ends, and
everything else stops.

When the story ends, or its interpreter stops, it is said; Restart
Story, in the palette, starts it again from the beginning. Closing the
instance ends the interpreter.

## 3. Connecting to a MUD

Intfic connects to MUDs over Telnet. Run Connect and enter the host,
port, and MUD name, then activate Connect. A host with several addresses
is tried on each of them, a quarter of a second apart, and the first to
answer is kept. Each instance has its own connection and transcript. We
switch between worlds through Lightspeed's task switcher.

Connect, Disconnect, Reconnect, and Edit World are available in the command
palette. Connect works anywhere: in an instance with something in it already,
its fields start blank and the MUD opens in an instance of its own, its
details carried in the launch argument. Reconnect uses the current world's
details. Disconnect leaves the transcript available for
review. Closing an instance closes its connection.

Edit World opens the same fields under a connection that stays as it is. Its
changes apply from the next connect, and are written at once when the world
has a file.

Login commands are sent as soon as the world connects, one command a line,
blank lines skipped. They are never echoed into the transcript or kept in
command history.

Reconnect automatically makes a dropped connection again. The drop is said
once, "Disconnected. Reconnecting.", and the attempts are silent until one
lands with "Connected." and the login commands are sent again. The first
attempt is three seconds after the drop and each wait is twice the last, up
to a minute. A first connect that fails is not retried, since a wrong address
would be retried for ever. The Disconnect command calls a waiting reconnection
off. A world that closes the connection because we asked it to, by `@quit`,
cannot be told from a drop: disconnect from our side instead.

## 4. Playing

Enter sends the input, including an empty line to a MUD. Up and Down recall previous
commands. Tab moves between input and output. While reviewing output,
typing, Backspace, and Enter operate the input without moving focus.

Alt and a letter goes straight to a part of the window: Alt+I the input,
Alt+O the output, Alt+S the source and Alt+F the list of its files when
there is a game being written, and in the debug tools (9.5) Alt+C the Information Changer, Alt+M the Mock
Command Parser, and Alt+E the Executor. Those three pop the tools up if they
are packed away.

Ctrl+Shift+Space, Lock Keys, says "Lock" or "Release", as in Terminal. The
console's input and the source each have a lock, and the command is for the
one the user is in: the source's in a source or the list of files, the
console's anywhere else. While the console is locked, Tab and
Shift+Tab don't leave its input, and Tab goes to a story that is waiting for
a key. While the source is, they indent in it (9), and names can be offered
(9.6). Only those keys change, so Alt and a letter, Alt and the arrows, and
every command work as before, and a lock can be left on. A game's files share
the source's (`KeyLock`). The locks are only saved with "Remember locked keys" on (off by
default), under which a new instance starts with each as Lock Keys last
left it. The console's is separate
from `ConsolePane.RawMode`, which stories turn on and off.

Ctrl+Enter, Auto Retype, is off until it is turned on, and is then kept in
the settings for every world. While it is on, Enter with nothing typed sends
the last command again, and the Executor keeps its line. A blank line can't
be sent to a world then, except at a password. A command sent privately is
never the one repeated, since it isn't in the history.

Incoming lines are spoken through Lightspeed's ordinary speech handling,
and are still spoken while another task is in front. "Output window still
speaks new text when in other tabs" on the Settings screen turns that off;
it applies at once to worlds already running. Only a world's lines come through, never its focus
or typing echo.

Ctrl+Shift+Enter, Send Privately, sends the current input without keeping
it in command history or echoing it into the transcript. This is useful
for login commands containing a password, such as Utopia's
`connect <name> <password>`. Typing still uses the ordinary typing echo;
this command governs retention of the submission, not speech while editing.

When a server negotiates remote echo, which is how a password prompt
arrives, the input becomes a password field until the server relinquishes
echo: typing and review speak a star per character, copying is refused,
and we omit local transcript echo and command history. Submitted input
cannot be recovered through Undo. A draft entered under remote echo is
discarded when that mode ends or the connection closes.

## 5. World files

Ctrl+S saves connection details to a `.mud` file. The first save opens the
file picker with the MUD name as the suggested filename. Subsequent saves
use the same path. Ctrl+Shift+S opens Save As. A filename without a dot gets
the `.mud` extension.

Opening a world file connects immediately. Ctrl+O opens a world file, a
story, or a project: in the same instance when that has nothing in it, and
otherwise in one of its own, leaving the current world running. World
files contain only the name, host, port, sound folder, music and effects volumes, login commands, the
reconnection choice, the world's aliases and triggers, and format version;
they do not contain command history or transcripts.
Saving a world does not save game state.

The login commands are stored as typed. A password in them is in the world
file as plain text, readable by anyone the file is given to.

## 6. Protocol

We use UTF-8 over TCP with Nagle disabled. The streaming Telnet parser
supports remote echo, suppress-go-ahead, terminal type, window size, and
end-of-record negotiation. GA and negotiated EOR delimit prompts; a quiet
interval also releases text without a newline. ANSI formatting and terminal
control strings are stripped from the line transcript.

Unsupported options are refused. Compression, TLS, GMCP, MXP, MSP, and
scripting are not implemented.

## 7. Sounds and buffers

WolfMOO2 sends a client three kinds of line that are acted on and never shown
or spoken (`ClientMessage.cs`). They are recognised on every world, by how
the line opens.

`<<play<<name<<pan<<volume` plays a file from the world's sound folder. Pan
is -100 for hard left to 100 for hard right. Volume is 0 to 100 and is the
share of full volume, so the server's default of 50 is half. The name is a
path inside the folder with either slash; one that leaves the folder is
ignored, and so is a sound the folder lacks, since packs are often partial.
Sounds play whether or not the world is the task in front.

Sound Folder, in the palette, chooses the folder. It is part of the world
file: written at once when the world has a file, and with the first save
otherwise. A world that asks for a sound with no folder set says so once.
On WolfMOO2, `sounds on` starts the messages.

`<<music<<name` loops a track from the sound folder as the world's music,
in place of the one before. The track already playing is left to play on,
so a world may send it again freely, as WolfMOO2 does on each connect; an
empty name, `<<music<<`, is silence, and so is a track the pack lacks. The
music outlives a dropped connection that is being made again, and stops
when the world is disconnected.

There are three volumes, and each key moves one by a tenth: Ctrl+F9 and
Ctrl+F10 the master, over everything; F9 and F10 the music; Shift+F9 and
Shift+F10 the effects, which are all other sounds. The music starts at half
and the others at full. The master is one setting for all of Intfic. A MUD's
other two are part of its world file, written at once as the sound folder is,
and stories share two of their own. A story that wants a key never gets these.

`<<buffer<<name<<text` files a line under a named buffer: a channel files
what is said on it under its own name. Ctrl+B, Buffers, opens them as tabs,
one per buffer in the order each was first written, on the buffer written
last. Tab reaches that buffer's lines, oldest first with the cursor on the
newest. A buffer keeps its last 500 lines, for as long as the instance is
open, across reconnects. A line arriving while the dialog is open joins its
list without moving the cursor.

## 8. Aliases and triggers

An alias is a command typed that sends something else; a trigger is a
line from the world that is acted on. The commands for them, in the
palette, list them: Enter edits one, Delete removes it, Add makes one
(`Rules.cs`). Aliases have a list each, Local Aliases for this world's
and Global Aliases for every world's; Triggers is one list, this world's
first, where a trigger's "Every world" box says which it is. Where a local
and a global one both match, the local one is used.

A pattern is a wildcard pattern by default: `*` is any text, the
pattern is the whole line, and case is ignored, so `k *` matches
"k orc". "Regular expression" reads it as a .NET regular expression
instead, found anywhere in the line, as written. `%1` to `%9` in what a
rule sends or shows are what the stars or the groups matched, `%0` the
whole match, and `%%` a percent sign. A pattern that takes more than
50 milliseconds on a line has not matched it.

An alias's Sends is one command a line. What an alias or a trigger
sends waits until the world takes a line: a MUD takes them all at
once, a story one a turn, so a two-command alias on a story spends two
turns. What they send is not run through the aliases again. The
transcript keeps what was typed.

A trigger says the line as it is, keeps it unspoken in the transcript,
hides it, or says a replacement in its place; and may also file it
under a buffer (Ctrl+B), play a sound - a file inside the world's sound
folder, or the story's own folder, or a whole path - and send commands.
Only the first trigger that matches a line acts on it, and the world's
own come before the ones for every world, so where both match, the
world's wins. Triggers see the world's own lines only, never Intfic's
notices or the echo of a command. Triggers may send twenty commands a
second; past that they are dropped and it is said once, which is what
stops a trigger that sets itself off.

Where they are kept: the ones for every world in Intfic's settings
document; a MUD's in its `.mud` file, written at once when it has one
and with the first save otherwise, as the sound folder is; a story's in
the profile's `data\intfic\stories\`, under the story's ID
(`StoryId.cs`). For Z-code, Glulx, and TADS that is the IFID as the Treaty of
Babel has it, so a `.z5` and the `.zblorb` that wraps it share a set. The
treaty does not cover the other two: an Å-machine story without a UUID goes
by its release, serial number, and checksum, and a CalmAdventure story by
the checksum of the file. Rules cannot be reordered yet: a new one goes last.

## 9. The game creator

"IDE: Inform 7", "IDE: Inform 6", "IDE: TADS 3", "IDE: Dialog", "IDE: CalmDialog", and "IDE: CalmAdventure", in the palette, put a source
box beside the console (`GameEditor.cs`). It opens in the instance it was
asked for in when that has nothing in it, and in one of its own otherwise.
Opening a `.inform` folder or the `story.ni` inside one opens the project
there too, and compiles nothing until asked. A `.ni` in no project becomes
the text of a new one.

What differs between the languages is a `GameLanguage`
(`GameLanguage.cs`): where a source is kept, its settings, its outline,
its templates, and the words that describe them. The rest of this section
is Inform 7 where it names one; 9.2 is what Inform 6 does otherwise,
9.3 TADS 3, 9.4 CalmAdventure, 9.7 Dialog and CalmDialog, 9.8 Inform 7's extensions, and
9.9 its games of several files.

A new game starts from a template (`GameTemplate`): a dialog with no title
opens over the empty box, the list of the language's templates first and
then the project's settings, as F7 has them. Enter creates the game; Escape
leaves the first template, which is in the box already. The library is the
template's, not a setting, because a game written for one does not compile
on another. Each language has the usual one, and one with no library at
all - guess the number, which reads a line for itself and so shows how
that is done in a language with nothing above it, or in CalmAdventure a
random number (section 9.4). A template's name says
what it is in a few words, since the list is the whole of the dialog: a
description would be read out on every opening. The formats follow the
template under the cursor, since PunyInform makes no Glulx. No template has
comments: a new game is the author's from its first line. A title is
required, except in CalmAdventure, where nothing needs one.

The box has Editor's commands and keys: Ctrl+S, Ctrl+Shift+S, Ctrl+O,
Ctrl+F, F3, Ctrl+G; and Ctrl+J, Smart Jump, a filter list of the headings
that opens on the one the cursor is under. Tab goes round the source, the console's input, and its output. Inform's indentation is tabs,
so Enter keeps the line's and adds one after a colon, Enter on a line of
only tabs clears it, and Ctrl+] and Ctrl+[ add and remove one. The number
of tabs is said when one of these changes it, whatever Settings' "Report
indentation" is, and counts as heard, so the next line at that depth does
not report it again. Its tone plays with the words, when tones are on. A
source indented with spaces gets spaces from all of these, as many as its
blocks most often go in by (`SourceBox.Step`). Several selected lines are
indented as one edit.

In the languages with braces, Enter adds one after an opening brace, and a
closing brace typed first on its line goes to the indentation of the line
its opening brace is on (`GameLanguage.Opened`). In TADS 3 Enter also adds
one after an object's first line, and the semicolon that ends the object,
first on its line, goes back to the margin; in a block it stays where it is.
At the end of a longer line, the Enter after it goes back.
Inform 6 is laid out as our templates are: Enter adds one after a
directive's first line, a line that begins with `with`, an open bracket, and
a label such as `Take:`, and goes back to the directive's own after the
semicolon that ends it (`GameLanguage.Ended`). A closing bracket goes to the
line that opened it, a label to the one before it in its block, and `has`,
at the space after it, to its object's `with`.
Braces and semicolons in strings and comments don't count. The move is an
edit of its own, so one undo takes it back and leaves the character. A line
Enter makes and its indentation are one edit.

While the source's keys are locked, Tab and Shift+Tab indent and outdent the
line, from anywhere in it, or the selected lines. Past the start of the text in an
Inform 7 table Tab types a tab instead, since tabs separate its columns
(`GameLanguage.InTable`).

Shift+Enter, locked or not, makes a new line below the cursor's and doesn't
break the one it was pressed in. It is End and then Enter, with the same
indentation (`SourceBox.NextLine`), except that it keeps the line's
indentation with "Autoindent" off. Ctrl+Shift+Enter swaps it
with Enter, and says "Alternate newline mode" or "Normal newline mode"; that is
kept in the settings (`AlternateNewline`).

Up, Down, and Home land at a line's text, after its
indentation, and Shift+Up and Shift+Down from there select whole lines
(SRUI's `EditBox.SkipIndentation`). Up and Down back to the line they set
out from, with nothing else done in between, land where the cursor was on it.
A line of nothing but its indentation reads as "blank". "Autoindent" on the Settings screen, on by default, turns off what Enter and closing braces do here, in every
language and at once in a box already open: Enter is then a line break and
nothing else, and Ctrl+] and Ctrl+[ stay. A new game's template then has no
indentation either (`GameTemplate.Unindented`). In Inform 7 it means
something, so the Basic Inform template has a second version, with `begin`
and `end` for its blocks, and in Dialog, whose second version has each rule
on one line.

F5, Run, saves, compiles, and when the build works moves to the console
and plays the result in place of the build before. It works from the
console too, and while the game wants a key. A build that fails leaves
the user where they were and the old game loaded, and opens a box of its
errors, one after another; closing it lands on the first
one's line, and F8 and Shift+F8 step through them. An error finds its line
by that line's text, so editing above it does not lose it. F8, and F7 below,
work from the console too, so after a run that had warnings, which leaves the
user there, F8 goes straight to the first.

A run of an Inform 7 game for Glulx has the project's sounds, though it is not
a release: we make a blorb of the story and the sounds in `manifest.plist`,
which the compiler writes at every build. Inform 7 plays none on the
Z-machine. Nothing here puts sounds in an Inform 6 game.

Ogg, MP3, and AIFF go in as they are. A WAV goes in as an AIFF, in a run and in
an export (`SoundFiles.Aiff`), because interpreters don't agree on a chunk type
for WAV, and ours and Parchment's leave out a sound of a type they don't know
without a word. So a WAV has an effect's volume, even one that loops. A
compressed WAV stops the build and is named.

Inform's own phrase plays one sound, once. Background Music by CalmComputers is
our extension for a track that loops under the effects, in
`Intfic\native\informlib`, which `build-inform.ps1` puts in the compiler's
library. It has a sound channel of its own, because Inform stops its two after
an undo, and it finds out what is really playing from the channel's rock, which
an undo doesn't change. The example in its documentation is the test.

In every language a game may be several files, and before the
source box comes a list of them: an SRUI tab
control under another role, with a box per file, and the box of the file
under the cursor is the one that shows. Enter or Tab goes to it;
Ctrl+Page Down and Ctrl+Page Up go to the next file's and the last's from
anywhere. Find, Go To Line, and Smart Jump are of the file in view. An error
names its file, and F8 goes there. Ctrl+N makes a file and puts it in the
game, Add Existing File, in the palette, does the same for one that is there,
and Delete on the list takes one out and leaves it on disk.

The list is worked out from the sources at each save (`GameLanguage.Survey`),
from the text in the boxes. A file that is named and is nowhere is created
at a save, and at F5 or F6 when that saves or writes a draft, and it is
said: "Created maze.h." It has to be in the game's folder or one inside it,
end as that language's files do, and not have the name of one in the
library. Nor is one created for a file in a subfolder that names one from the
main folder without the `../` it needs, since an empty file would hide that
mistake. Conditional compilation is not looked at. When a game is first
saved, a file made this way that nobody has typed in gives way to one of
its name that is already there.

TADS, Dialog, and CalmDialog have a project file (`ListingLanguage`; 9.3, 9.7). In Inform 6 and CalmAdventure the main source
is the project (`IncludingLanguage`, `GameFiles.cs`). It is first in the
list, and the others are what it includes and what those do, in the order
they are read. Ctrl+N and Add Existing File put a line in the main source,
after the last file it includes, and Delete takes out every line that
includes the file. A new game may share its folder with others, so files
that nothing includes are not listed, and a Save As or first save that
would write over another game's file asks first. Save As in the same folder
leaves both games using the same files; to another folder, it copies them.
Inform 7 is an `IncludingLanguage` too, with its files kept elsewhere (9.9).

"Start games quietly" on the Settings screen, off by default, leaves out
"Compiling" and the console's own announcement, so that the first thing
heard is the game. The focus moves as before, and a build with errors or
warnings still says them.

A game that has not been saved is not asked for a name: Run and Export
write it as a project called Untitled in a folder of its own under
`data\intfic\drafts\`, with its builds in the same folder, and compile that.
A draft is not a save. The game still counts as unsaved, closing still asks
when something has been typed, and nothing of the draft goes in the recent
files. The first save of an Inform 7 game takes the draft's `uuid.txt` with
it, so what was exported and any local aliases stay the same game's. A
draft goes when it has not been built for a week, swept as the next one is
made.

Shift+F5, Run and Replay, sends the new build everything the last session
was sent, keys included, and speaks only the answer to the last. It stops,
and says so, when the game wants a key where it had a command or the other
way about. A run that is sent nothing does not replace the session.

F6, Export, makes a release: the format is the project's, and the testing
commands are left out unless the project keeps them. F7, Project Settings,
edits the title and author, which are the source's first line and so an
edit of it, and the settings, which are kept in the project's
`Settings.plist` under the Inform apps' own names.

An Inform 7 game can also be exported as a web page (`WebPage.cs`): one `.html`
with the game's `.gblorb` and a player in it, which needs no server and loads
nothing. The player is Parchment, with only its Glulx interpreter, fetched by
`native\get-parchment.ps1` into `native\parchment`. Saved games are kept in the
browser under the game's IFID. A game with sounds starts at a Play button,
since browsers are silent until something is pressed; one without starts at
once. The choice is in `Settings.plist` as `LightspeedWebPage`, and counts only
while the project is for Glulx with a blorb. The tests check what is in the
page, and nothing here runs it, so try one in a browser after moving to a new
Parchment. The other languages don't have this yet.

Inform 7's other template is Basic Inform alone: no rooms, no things, and
no parser, the game being the phrase "To begin". Basic Inform cannot read
a line, so its guess the number has a phrase written in Inform 6, which
calls the architecture kits' `VM_ReadKeyboard` and reads the buffer as each
machine lays it out. The compiler is told `-basic`, and the choice is kept
in `Settings.plist` as `LightspeedBasicInform`, beside our testing-commands
key. Inform 7 can also be told by the project's metadata
(`<name>.materials\project_metadata.json`, needing BasicInformKit and not
CommandParserKit), but that file holds the game's title, and the compiler
refuses a project whose title no longer matches it, so a rename would break
the build.

### 9.1 The compiler

It is our fork of Inform 7 (`..\inform7`, whose `fork\README.md` covers
building it) with its Inform 6 and inblorb, in `Intfic\native\inform`.
`native\build-inform.ps1` brings them from that checkout; run it and
commit what it writes after changing the compiler. `GameCompiler.cs`
runs them. It always passes `-no-index`: Inform's own index is web pages, a
third of a small build, and nothing here shows them. A test build passes
`-index-data` as well, which is the fork's: the same facts as JSON, in no
time worth measuring (9.10). A small game takes about a second and a half.

`phrases.txt`, beside the compiler, is what Inform's manual says of each
phrase, for F1. `native\build-phrasebook.ps1` makes it, and
`build-inform.ps1` runs that.

The compiler's library travels as one zip, unpacked to
`data\intfic\inform\` on the first build. It cannot be used where it is
installed: the compiler rebuilds any kit whose source looks newer than its
binary and writes it into the library, and a changed file in an installed
program is refused at the next start. So we unpack it and set the times.

inblorb reads its paths from a file the compiler writes in Latin-1. A
blorb export therefore fails for a project whose path has characters
outside the system's code page, and says so; `.ulx` and `.z8` do not.

### 9.2 Inform 6

A game is an `.inf` file and any of its own that it includes. The compiler
looks for them all from the main file's folder, whichever file has the line:
`Include "x"` is `x.h`, and `Include ">x"` is `x.inf`. A new one goes in
before the `Include` of the library's grammar, which has to be last, and not
inside an `#Ifdef`. The compiler is the Inform 6 that Inform 7 uses. The standard
library, 6.12.8, is in `Intfic\native\inform6lib`, fetched by
`native\get-inform6lib.ps1`, which names the release; the compiler only
reads it, so it is used where it is installed.

The settings are in the source. Inform 6 reads `!%` lines at the top of a
file as switches, over any on its command line, so F7 edits those: `-v8`,
`-v5`, or `-G` for the format, and `-D` to keep the debugging verbs in an
export. A run always adds `-D`, and an export drops strict checking; we pass
nothing about the format. The title and headline are the `Story` and
`Headline` constants. A change of any of these is one edit, which one undo
takes back. There is no switch for fixed random numbers: the library's own
debugging verb, `random`, does it, and a replay sends it again.

The other templates are PunyInform (`Intfic\native\punyinform`, fetched by
`native\get-punyinform.ps1`), a library for the Z-machine alone, small and
quick on old computers, which makes version 3 games; and no library, a
`Main` routine that reads with the `read` statement. PunyInform is MIT, and
needs Inform 6.44 or later. Its `parser.h` and `grammar.h` have the standard
library's names, so it is a folder of its own, and a source that includes
`globals.h` or `puny.h` is compiled with that folder on its include path in
place of the standard library's (`Inform6Language.IsPuny`). Such a source
is offered version 5, 8, and 3, and no Glulx.

Builds go to `data\intfic\builds\`, a folder for each source, since a story
beside the source may be one the author keeps. The story's ID is its release,
serial number, and checksum, so a local alias or trigger made while testing
lasts until the source next changes.

A build that works may have warnings. They are counted aloud, and F8 steps
through them as it does errors. Among an object's properties Inform 6 gives
the line of an earlier statement, so we look from there for the source it
quotes under the error.

A source that is not UTF-8 is read as Latin-1, as Inform 6 did for most of
its life, and saved as it was found, unless something is typed into it that
Latin-1 does not have. The compiler is told `-Cu` for a UTF-8 one.

A game can use a library of the author's. One beside the source is found
before ours, and is in the list like any other file. One in a folder is named
in the header: `!% ++include_path=mylib` looks there first, and
`+include_path=` there alone. `Inform6Language.IncludePath` reads those lines
as the compiler does, for completion and for knowing which files are the
library's and not to be created. Open Library File, F8, and Save As treat it
as TADS's (9.3).

### 9.3 TADS 3

A game is a project file, the `.t3m` makefile t3make and TADS Workbench
use, and the sources it lists (`TadsProject.cs`). Opening either kind opens
the game; a `.t` that nothing lists gets a project of its own name beside it
when it is first saved. TADS 2 plays but cannot be written: its `.t` files
would go to the wrong compiler.

The list has the game's sources in the order they are linked, any that these
include, the headers it includes or has in its folder, and the project file
last.

Ctrl+N makes a file, opening with the `#include` lines of the first. Add
Existing File takes a source or a `.tl` library. On the list, Alt+Up and
Alt+Down move a file, which matters when it modifies what another defines.
All of these are edits of the project file's text, saved with the rest. It
can be edited by hand too, which is how to change the library or the
compiler's options, and the list follows it at each save. Headers are not in
a project file, so the ones in the folder are all listed.

`TadsProject.Survey` works the list out, following `#include` from file to
file as t3make does: beside the file that has the line, then in the `-I`
folders. What it creates is an `#include` in quotes of a `.t` or `.h`, or a
`-source` in the project file, and nothing for a name in angle brackets.

The first save makes a folder of the name given, with `<name>.t3m` and the
first source in it: `main.t`, or `start.t` on adv3Lite, which has a
`main.t` of its own that a game's would collide with. Save As copies the sources, headers, and
any library in the folder to another such
folder, but not what `-res` names.

F7 edits the title and byline, in whichever source has `versionInfo`. There
is no format to choose and adv3 has no testing commands to keep. A source
is read and saved in the character set its `#charset` names, and in UTF-8
when it names none.

The compiler is the real one, Michael Roberts' t3make 3.1.3, with adv3 and the
rest of its library, in `Intfic\native\t3make`; `native\build-t3make.ps1`
fetches FrobTADS, builds it, and writes that folder. It is under TADS's
freeware licence and not the GPL (`native\PATCHES.md`): it stays a program
of its own, and whoever sells a copy of Lightspeed has to take it out.

`TadsCompiler.cs` passes the project file's options on t3make's command line
rather than the file, leaving out the ones that say where things go, so a
build writes nothing among the author's files. Builds go to
`data\intfic\builds\`, as Inform 6's do. A run is compiled for debugging,
which puts the file and line in a running game's errors and leaves out its
resources; with no IFID in it, its story ID is a checksum, as Inform 6's
is. An export has both the other way about. `GameInfo.txt`, which the
library's start-up code writes when the compiler runs it, is made in the
builds folder and bundled from there; a game with no library writes none,
and its project file names none. A first build compiles all of adv3, in about two
seconds; later ones only what changed.

The templates are adv3, Eric Eve's adv3Lite, and no library, a game that
is its own `main()` (`TadsLibrary`: what the project file defines and the
libraries it lists). adv3Lite 2.2.3.3 is in `Intfic\native\tadslib\adv3Lite`,
fetched by `native\get-adv3lite.ps1` with its English and its extensions;
it is MIT, so it lives apart from t3make's folder, which is not, and which
`build-t3make.ps1` replaces whole. `native\tadslib` is t3make's user library
folder (`T3_USERLIBDIR`), so a project file names it as
`-lib adv3Lite/adv3Lite`, with `-D LANGUAGE=english`, and its sources
include `<tads.h>` and `<advlite.h>`. Eric Eve's own games say `-lib adv3Lite`,
and name its extensions the same way, so a project that names an adv3Lite
library also has its folder and its `extensions` searched. An error in its files is told as one
in adv3's is, with the file's name, since there is nothing to go to. A
source with no project gets one on the library it includes.
The no-library template defines a `GameID` class of its own, so that the
title and byline have the `versionInfo` F7 edits.

A game can use a library of the author's in place of ours. t3make looks in
the project's folder first, then in the `-Fs` ones, then where ours are, so
`adv3\` in the game's folder is what `-lib adv3/adv3` means, and deleting it
goes back to ours. There is no screen of compiler options: the project file
is that. What the editor does about it:

- **Customize Library**, in the palette, makes that copy
  (`TadsProject.Customized`). Names that only our folders answer to, such as
  `-lib adv3Lite` and `-source fueled`, are written out in full, so that they
  mean the copy. A folder of that name that is there already is left alone.
- **Open Library File** lists the files of a library that is the author's.
  One that is opened joins the list of files until Delete takes it out
  (`SourceFile.Library`), as does one with an error in it that F8 goes to.
  Opening one from outside opens the game it belongs to.
- **Add Existing File**, given a `.tl` with a source of the same name as one
  in a library the game has, offers to replace that library, since the
  compiler takes only one source of a name.
- **Save As** takes the library along if it is in the game's folder, all of
  it, and names it in full if it is not.

### 9.4 CalmAdventure

Our own language, in very early pre-alpha, which the command's description
says. A game is a `.cas` file and any of its own that it uses, `.cai` by
custom, each looked for from the folder of the file with the `use`. The
library's names, which are not files to create, come from CalmAdventure's `library`,
asked once for each window at the first save; if it can't be loaded, nothing is
created. An error names a file without its folder, so when two have the same
name it is only told, and F8 has nowhere to go. `calmadventure.dll` (section 2) compiles it to a `.cax`, and the standard
library is inside that. A `.cax` plays only on the version of
CalmAdventure that made it, or one with the same format; any other says so.

The settings are lines of the source, and F7 edits them: `story title is`,
`story author is`, and `the dice are fixed`, which makes chance the same at
every run. A line that is not there yet goes in after the last `use`, or
at the end of a game with none, which has to define what the line needs. An
export is built with `--release`, which leaves the fixed dice out. There
are no testing commands, and one format.

There are three templates: the standard library; the mini standard library,
which has commands, undo, and the like but no rooms, as guess the number;
and no library, not even the kernel, a game that defines the few words it
needs and prints a random number. That one defines what the settings' lines
need too, so that F7 works on it, though it never prints a title. None of
them has a title or an author until F7 or the user gives it one. A title
that is made blank in F7 takes its line with it.

Ctrl+J lists the lines at the margin that make an object, a rule, or a
definition. Everything in the language is a pattern, so a game may make
objects in ways of its own that this does not know. Open Standard Library, in
the palette, writes the library's files to `data\intfic\calmadventure\library\`
and opens that folder, to read.

Builds go where Inform 6's do, and a local alias or trigger made while
testing likewise lasts until the source next changes.

Compile Image, in the palette, asks for a library of the user's own
(`.cai`) and runs `ca image` on it, which puts an image beside it that a
game beginning with that library starts from. `ca` brings the image up to
date itself when the library changes, and the command does nothing to one
that is up to date. The two standard libraries have theirs inside the DLL,
so an unchanged copy of either gets none. What is wrong with a library goes in
the console, where it can be read back.

### 9.5 Debug tools

Ctrl+D pops up the debug tools for a CalmAdventure game, or a CalmDialog,
Z-machine, or Glulx one (below), or packs them away (`DebugTools.cs`). They are after the console in the tab order, and before
the source. They work on any `.cax`, not only one being written. For an Inform
7 game the same key has the index (9.10).

- **Information Changer**, a tree. At the root are the Variable Pile (they
  are all global), the classes, with each inside the one it is a subclass
  of and each object inside its class, and the Pattern Pile. A line
  is a name, a type, and a value: "health, number, 20".
  Whatever a line refers to is inside it, so a lamp is in the contents of
  the desk that is the location of the lamp, for ever.
- **Opcode Log**, a tree of the last turn: each pattern that was deployed,
  and what it returned. Inside one are its holes, what it deployed itself, and its
  opcodes. The words are defined at the top of `ca`'s `docs\design.md`.
- **Mock Command Parser**, an edit box: Enter says how the game would read the line,
  and Readings, a tree after it, has the details, with what else fitted and
  why it lost, and what nearly fitted.
- **Executor**, an edit box: Enter runs the line in the game. Group, a list
  after it, has every group there is, and the line is read with the patterns
  of the one chosen. Until it is changed that is the first, which is always
  `phrase + declaration`, whether or not `ca` lists it: anything source can
  have in it, so a new object or a `def` as well as ordinary code
  (`phrase`). What the
  line prints goes to the console. What it returned is in Returned, a
  read-only box after the list that is there only when there is something in
  it, and is announced if nothing was printed. A line that changes something
  is a turn that `undo` takes back, and one that goes wrong changes nothing.
  The box is cleared once a line has run, unless Auto Retype is on (section
  4); one that goes wrong stays, to be put right.
  It is not in the Opcode Log, which is only for what the player typed.

Typing in any of the trees goes to the closest line that begins that way,
opened or not, as in CalmSynth: beside the cursor, then inside, then further
out. `ca` does the looking (`find`), since most of the tree isn't here. In
the middle of a turn, when it can't, only the lines beside the cursor count.

Enter in the Information Changer opens a dialog with the value and its type.
The type is Automatic until it is changed, and then `ca` works it out from
what is typed. An object is chosen from a list; a list has a line for each
item. A change goes through the story's own setters, so rules about it
run, and it is a turn that `undo` takes back.

A build made with the tools up has `--debug`, which keeps every pattern. In
any other, the Information Changer's description says that the Pattern Pile
might be incomplete, and the Executor's that it can't run ordinary code:
`phrase` is left out of such a build, and so is out of the list. `phrase +
declaration` is still there, and `ca` says why it can't run anything.

All of the answers are `ca`'s, in messages of our own beside RemGlk's: a
`debug` with an ID, answered by one with the same ID (its `docs\design.md`
and `src\debug.rs`). They are not inputs, so `StoryWorld.Debug` neither waits
for an update nor sends a generation. `ca` answers only between turns, and
gives an error in the middle of one, when the game has asked the player
something. The settings can name a library whose answers are laid out
differently: one that can't be read is said, and nothing else comes of it.

`DebugTree` never holds more than the way to the cursor. A node comes with
how many are inside it, and has that many blank ones until the cursor
reaches it, when they are asked for; so the count is heard, and Right works
at once. After each turn the nodes on the way to the cursor are asked for
again and matched by key, so that the cursor stays where it was. If its node has gone, it
goes to the next one along.

A Z-machine or Glulx game has the Information Changer alone, whether it is
being written or only played. Our Bocfel and Git answer
(`native\inspect\inspect.hpp`), and have to say first that they
can, since the settings can name one that isn't ours. For an Inform 7 game
Ctrl+D has it after the index. At the root are:

- **Memory**. For the Z-machine, it is of the most that the version allows. Dynamic memory, static
  memory, and code and text add up to all of it, and the first two have their
  tables inside them. Readable memory is the first two together, of the 64 KB
  that an address can reach, which is what a big game runs out of. Then how much
  has changed since the start, the two stacks, now and at their most, and undo.
  The stacks' limits and undo are Bocfel's, not the game's.
  Glulx has no limit. Its parts are read-only memory, writable memory, what
  starts as zeros, what the game has added, and the heap, with how much of that is
  used, the largest free block, and each block in use. The stack's limit is the
  game's own. Undo and translated code are Git's, and outside the game's
  memory. Inform 7 has a heap of its own, in an array, and only asks Glulx for
  more when that is full, so it has a line too.
- **Variables**. Without names (below), these are the 240 globals of the
  Z-machine, by number, and Glulx has none to find. To version 3, the first three
  are the location, and the score and turns or the time.
- **Objects**, each in whatever it is in. Inside one are what it holds, its
  properties, its attributes, and its size. How many there are is not in the
  format, so they are taken to end where the first one's properties begin.
  Glulx itself has no objects, so what is shown is how Inform lays them out. A
  game made with anything else, such as Dialog, has none.
- **Arrays**, only with names. A long one is in groups of a hundred.

A percentage is of what the line is inside, or of its limit, if it says one;
for variables, objects, and an object's size it is of the whole story file.

A game that was compiled here has its source's names for everything, since a
build to play is made with Inform 6's `-k`. `GameNames.cs` takes what is needed
from the debug file, which is some 16 MB for an Inform 7 game, and keeps it
beside the build as `.names`. The interpreter is told of that once it says that
it can be asked, and uses it only if the story begins as the file says. The
memory has then the compiler's own account of what is in it. Inform 7's names are
made readable ("I_brass_lantern_U1"), and as its variables are all in one array,
theirs come from comments in `auto.inf`. Arrays that it only numbers, a thousand
or more, are not listed. `-k` and the reading of it add about 0.4 seconds to an
Inform 7 build, and next to nothing to an Inform 6 one. It changes nothing in the
story, and an exported one is made without it.

Otherwise names are only what the story has, so properties and attributes are numbers.
A value in Glulx that is the address of an object, a word, or text is shown as
that, since it could hardly be anything else. In the Z-machine it is only a
number, so it needs to be somewhere that an object belongs: `location`, or `n_to`.
With names, one can be typed for the value of a variable, a property, or an array.
A property of several words that are all addresses in the dictionary is shown
as those words, quoted, and can be typed like that; so is Inform's property 1,
which is always `name`. A property can't change its length. Enter on an object
moves it. In Glulx, what is in read-only memory can't be changed. All of these write straight to memory: no rule of the game's runs, and
`undo` takes back the turn before along with the change.

CalmDialog has the same tools, from its own evaluator, `dgserve`, which plays a
game from its source and answers the same messages (its `src\inspect.c`). With
the tools up, F5 compiles the game as usual, to find what is wrong with it, and
then plays a `.cdrun`: a file of the evaluator's arguments, with the story's ID at
the top, for its aliases. So the tools have to be up before F5, and after Ctrl+D
on a game that is a Glulx one we say so. What is exported is always Glulx.
What is different:

- The Information Changer has the variables and flags, and the objects, each in
  whatever it is in. In an object are its variables, the flags that are true,
  and what it holds, then `traits`, which can't change, and `not set`.
- The Opcode Log is the Query Log: each query with how it came out, and the
  line of the rule that answered it.
- The Mock Command Parser gives the actions the library would consider, and
  which it thinks are unlikely.
- The Executor takes a query, whose answers are what it returned, or anything
  that could be in a rule. There are no groups.
- A game can't save or restore, and has no resources. When a source file is saved
  while it plays, it takes up the changes at the next command, as it stands.

### 9.6 Completion

Shift+Space, in Inform 6, TADS 3, Dialog, CalmDialog, and CalmAdventure, lists the names that can go at the
cursor, each with what it is and where it is from: "location, global variable
in parser.h", "contType, inherited property of Container in extras.t". A name
from the file in view has no file. The list is filtered by what has been
typed of the name, which Backspace takes back, and matches names only, not
descriptions. Enter puts the name in, in place of the word at the cursor.

In a string or a comment Shift+Space is a space, since Shift is often still
down between two capitals. The code in a TADS string's `<<...>>` is code. The
TADS project file has no completion.

Everything is offered nearly everywhere, and what fits the place comes first
(`Completer.Context`): an object's own and inherited properties in its body,
attributes after `has` and `give`, classes after `lamp:`, actions in
`dobjFor(` and at the start of a rule in `before`, local variables in a
routine, and in TADS the object's own properties right after those and the
keywords. Only after a full stop is the rest left out, and there the object's
own properties are first when it is `self` or an object we know. A property that several
classes define is said to be of the one the others are made from.

Among properties as likely, the object's own are first, then the others by how
often the libraries give them a value, and then by how near the class is that has them
(`CompletionItem.Order`). The game's own don't count towards that, or the order
would change while it is written. Where a property is being given a value, those
the body has already are after all the others (`CompletionContext.Naming`).
A body is known by its `Scope`, since two unnamed objects have
no name to tell them apart. In TADS `object: Thing { }` in a value or in code is
an object like any other, `lexicalParent.` is the one around it, and `gDobj.` in
`dobjFor` is the object itself. An Inform 6 object made by `Object` has no class,
so its attributes say which of the library's properties suit it, and one with a
way out of it is a room (`Inform6Completer.Suited`).

`Completion.cs` has what the languages share, and `Inform6Completer.cs` and
`TadsCompleter.cs` a parser each, which wants only names. They ignore
conditional compilation, expand no macros but adv3's `Define...` ones, and
take a definition at the margin as a new start, so that a brace left open
costs one object and not the rest of the file. The libraries are the ones the
game would be compiled with: what an Inform 6 source includes, and what a
TADS project file lists. They are read when the editor opens, on a worker,
and once for each change on disk; the game's own files are read from their
boxes at each press. With adv3 that is about 5,000 names in 20 milliseconds.

CalmAdventure is asked instead (`CalmAdventureCompleter.cs`), since only it
can say what a line means: its `docs\design.md`, under Completion. It is sent
every file of the game as it is in its box, and answers with names, which the
library and the game describe themselves, and the words of patterns. What can't go at the cursor comes last, and is
never offered unasked. A name of several words can have begun before the word
at the cursor (`CompletionItem.Back`), and goes on being offered after the space. It keeps the game it read, so only a
change outside the statement with the cursor in it has to be read again.
Reading a game runs its lines, so one that takes more than three seconds is
stopped, and isn't asked about for half a minute.

"Autocomplete in lock mode" on the Settings screen, off by default, offers
the same names unasked while the source's keys are locked (`Suggestions.cs`). From
the third character of a word, the best name that begins with it is said,
without the part already typed. The focus stays in the source. Up and Down
go through the names, each said whole with what it is; Tab puts one in; Enter is still a new line. Backspace into any word offers the rest of
it. Escape ends it for that word, until fewer than three characters of it are
left. A word that is a whole name closes the list, so that the
arrows are for lines again, and typing more opens it; Tab still finishes a
whole name that is called. Nothing is offered in
a string or a comment, inside a word, for a number, or for the name of
something being defined (`Completer.Offer`). The names are looked up once
for each word, then narrowed.

Tab puts parentheses after a function, with the cursor between them if it
takes anything. It says what to type and where the cursor is, in every language:
"min, inside autoparen", or "after autoparen" when there is nothing to type
(`Insertion.Place`). Inform 7 has "autobracket" and "autocolon" too, and a
parenthesis that was there already is a "paren". A name with nothing after it is
said, so that Tab is never silent. The comment above its definition
(`FileSymbols.Above`) is for F1. A closing parenthesis typed over the one put in goes
past it, and so does Tab right before it. `Completer.Calling` says what is called: in TADS functions, and
methods and macros that take something, but nothing after `&`; in Inform 6
routines, in code, but not in `print (name)`, and after a full stop
properties that are routines and take something. Enter in the Shift+Space list
does the same, locked or not, but leaves the name to the line that is read as
the list closes.

Parameters are said and not read out as written (`Completer.Parameters`):
TADS's `radix?` is "optional radix", and `...` "any number of values". Inform 6
writes a routine's parameters and its local variables alike; they are taken to
stop at the first that the code gives a value before it reads it, so one that
is never used may be said as a parameter.

The same setting and lock have a call say what goes in it (`Completer.Wanted`):
the first parameter when an opening parenthesis is typed, or the cursor moves in between
two with nothing in them, and the next one after a comma. The call may be over
several lines. In TADS `new Fuse(` is its constructor, and `inherited(` the
method it is in. A call still open is closed for the parser
(`TadsCompleter.Closed`), or it would hide what is defined below it.

F1 opens a read-only box about the name at the cursor and the call around it,
with the whole comment above each (`Completer.Explain`), locked or not and
whatever the setting. While a name is offered it is about that one, which is
still offered after; in the Shift+Space list, about the one selected. In Dialog
it is about an object, or the innermost predicate that is a known one. On a local
variable it says only that.

With neither there, it looks along the line, ahead and then behind, then along
the next line, and then the one before (`Completer.Nearest`), passing over
strings, comments, keywords, and local variables. So from inside `desc = "..."`
it is about `desc`. Past that it says "Nothing to explain". The box's own help
is Shift+F1, which SRUI has for every widget.

Inform 7's is at the end of this section.

In Inform 6 assembly language, only opcodes are offered after `@`, and each is
said with its operands: "read_char, opcode, takes device, optional time, optional
routine, arrow key". "Arrow" and "question mark" are the `->` and `?` it is
written with; Glulx has no arrows. They are those of the Z-machine version or
Glulx that the game is compiled for, or that an `#Ifdef TARGET_GLULX` or
`TARGET_ZCODE` around the cursor is for (`Inform6Completer.AssemblyAt`). Tab
puts a space after one and says its first operand, and a space typed after that
says the next. F1 says what it does, and which operand the cursor is at.
What fits the operand is first: variables and `sp` after an arrow, and nothing
else; labels after `?`, with `rtrue` and `rfalse` in the Z-machine; attributes,
properties, or routines where one goes. Labels are offered after `jump` too.
The opcodes are a table, `Inform6Opcodes.cs`; `IntficAssemblyTests` has the
compiler assemble each as it is described there.

Dialog (`DialogCompleter.cs`) offers three things by place. After `#`,
objects. After `$`, the variables of the rule around the cursor, which is from
one line at the margin to the next. Inside an open parenthesis, predicates,
whole: a name there is a phrase with its arguments among the words. Outside
parentheses is prose, where Shift+Space is a space.

A predicate is known by what heads a rule, what `(interface ...)` or
`(global variable ...)` declares, and what `(now)` sets; a query alone defines
nothing. What the compiler itself defines is a list in the completer, and is
said to be an "intrinsic". Its declarations, such as `(global variable ...)`,
are another, offered only at the margin. A place is named as
the interface names it, else as the first rule that does, else `$`. What is
typed matches any run of a name's words, the last in part, with arguments
where the name has places: `(#door is cl` finds `($Obj is closed)`. Choosing
it replaces from the parenthesis, keeps the arguments written, and selects the
first place still to be filled, so that typing replaces it. Unasked, it is
offered from three letters of the words, or `#` or `$` and two characters, and
the whole predicate is said. The game's own predicates come before the
library's and the intrinsics. Objects that make sense come before the others:
those which the sources have in the same place of the same predicate, and those
with a trait of one of them (`DialogCompleter.Likely`), so `(* is #in #` has the
rooms first, and one that was only just written is among them. Traits that the
library gives by a rule are not followed.

Inform 7 (`InformCompleter.cs`) has two sources of names. One is the index of
the last build that worked (9.10, `InformNames.cs`): objects, kinds, values,
variables, properties, adjectives, tables, relations, actions, rulebooks,
activities, and named rules, and every phrase that is not deprecated. The
other is the game's files as they are now (`InformSource.cs`), so a name is
one as soon as the sentence after it is begun, before any build. Until the
first build works, the index is that of a game with nothing in it, which has
Inform's own names and phrases (`GameIndex.Standard`). It comes with Intfic,
one for the Standard Rules and one for Basic Inform alone, made by
`native\build-standard-index.ps1`. Other extensions' names wait for the build.

Only Inform can really read Inform, so `InformSource` knows the usual sentences
that give something a name and passes over the rest. It takes each sentence
that is not in a rule, finds its verb, and reads what is on either side: "X is
a kind of", "is a room", "is in", "varies", "is an action applying to"; "In the
Hall is X"; "can be X or Y"; "has a number called X"; "To ...:"; "this is the X
rule"; a table's title and columns, which are offered as "X entry". A sentence
may say what something is, where it is, or only that it is; the one that says
the most is believed, and the narrower of two kinds. "The sink" is the vast
marble sink if there is one.

The two are put together by what is kept of the source at each build, in
`names.txt` beside the index (`InformRecord`):

- a name that was in the source then and is not now has been taken out or
  changed, and is not offered;
- one that was in the source and not in the index was never a name, so a wrong
  guess lasts only until a build that works;
- one that is in both is the index's, unless the source now says that it is
  something else.

A name in the index that the source was never seen to give, such as "Bob's
nose", stays until the next build. The sentence the cursor is in gives none,
since they may be half written. An extension's examples each have their own.

On 184 of Inform's own test games it finds 95% of the names Inform has for what
is in the source, and 99% of what it finds are names; on 175 others, looked
at only once it was written, 97% and 99% (1 January 2027). It reads a megabyte
in about a tenth of a second.

The names of the rule around the cursor come first (`InformSource.Locals`):
what a phrase is given, `let`, `repeat with`, and "(called the victim)". They
are not in the index at all. One lasts until a line indented less than where
it was made, and is not one inside its own value.

A name there is several words with nothing to mark the first. So what is typed
is all since the last punctuation, and each name is matched with as many of
the last words of that as go to it; the one that takes the most is first. A
phrase's places take any words: `increase the oil of the lamp b` finds
`increase (a stored value) by (value)`, and Tab keeps what is written, puts in
the rest, and selects the first place still to be filled. Where a phrase has
words to choose from (`in/from`) it goes in with the first, or the one typed.

Phrases that do something are offered only at the start of a line of a rule,
those that decide a value anywhere in a rule, and text substitutions only
inside the square brackets of a text, which Tab closes. A rule is a paragraph with
a colon, or one that starts like a rule and has a comma. Prose, comments,
headings, Inform 6 inclusions, and an extension's documentation outside its
examples have nothing. Unasked, a name needs three letters of its last word,
or fewer after another word of it, and the commonest words ask for nothing. An
action or a rulebook isn't offered for the first word of a sentence, or
"Instead" would always be about the Instead rulebook.

F1 is about the longest name the word at the cursor is in, or else the phrase
around it, with what the manual says and the section that is from.

### 9.7 Dialog

Dialog is Linus Åkesson's language, kept now by the Dialog Project, whose
version 1 this is. A game is a `dialog.json` and the sources it lists
(`DialogProject.cs`). Dialog has no project file of its own, only an order of
files on the compiler's command line; this is the one the Dialog Project's
extension for VS Code uses, so a game goes between the two. `sources` has
four groups, and each name in one is a file, or a folder whose `.dg` files are
all meant:

- `main`, the game.
- `test`, for that extension's test runner. We list them and never compile
  them.
- `debug`, compiled in when a game is run here, and in an export that keeps
  the testing commands. A new game has `stddebug.dg`.
- `library`, last, because the first rule that fits is the one used.

A name like `x.z8.dg` is for that format alone. The format is that of the
first of the `exports`, and `includeDebug` there is F7's testing commands.
Changes are edits of the text (`JsonPlace.cs`), and leave comments and
anything we do not know of. While the text is not JSON the list stays as it
was; a project like that can't be opened, and it says which line is wrong.

A game's folder has its name, and so does its first source: `Cave\Cave.dg`,
beside `Cave\dialog.json`. Save As renames both. Lightspeed opens `.dg` files
with Intfic but not `.json`, so the source is what goes in the recent files,
and opening any source opens the project above it that lists it. A `.dg` in
none becomes the text of a new game.

A new game has its own copy of the library in `lib\`, which is in the list to
be read and changed. This is what the Dialog manual advises, and it means a
new Intfic changes nothing in a game already begun. To move one to a newer
library, put the new `stdlib.dg` over the old.

Ctrl+N makes a source in the main folder, if there is one, or else beside the
project, after the last main one. Alt+Up and Alt+Down move files that are
listed by name, within their group. A file that is there because of its folder
can't be moved or taken out here.

F7 edits the title and author, which are the rules `(story title)` and
`(story author)`, with what Dialog would read as code escaped. The formats
are the Å-machine (section 2), the first; the Z-machine in a blorb, with the
game's details and `cover.png`, if that is beside the project; and version 8
of the Z-machine. Version 5 is offered only to a project that asks for it:
it holds half as much, and Dialog needs more of it than most. Dialog does not
make version 3. A blorb has to have a `(story ifid)`, so every template has
one of its own. An `.aastory` goes on a web page with `aambundle`, one of the
Dialog Project's tools, which we do not have.

`DialogCompiler.cs` runs dialogc, from `native\dialog`
(`native\build-dialog.ps1`), with the project's `dialogcOptions` and then
ours. Its builds go where Inform 6's do. It warns that there is no library,
which a game without one is not told.

Ctrl+J lists the objects, where a line begins with a `#`, and the rules that
are not about one, which are the ones with no `*` in their heads. Several
rules one after another with the same words are listed once.

There are three templates: the standard library, and guess the number with
the library and without it. With it, a number is a command, and the library
does the reading, the refusing, and the end of the game. Neither counts the
guesses, as the other languages' games do: adding 1 to a global variable
takes three lines in Dialog, and would hide the rest.

CalmDialog is our fork of it (`..\calmdialog`), with expressions, compound
assignment, and numbers below zero, and only Glulx to compile to. All of this
section is true of it but for what follows (`CalmDialogLanguage.cs`, which is a
`DialogLanguage`). Its sources end in `.cd`, and its project file is
`calmdialog.json`, with Dialog's layout: the name is what tells
`GameCompiler` which compiler to run, so a folder can have a game in each. The
Dialog Project's extension doesn't read it.

The formats are a `.gblorb`, the first, with the game's details, its resources,
and `cover.png`; and a `.ulx`. A blorb has to have an IFID, so a loose `.cd`
with none starts as a `.ulx`, and a few lines to try something out run at once.
Both have the IFID in the story itself, so a game keeps its aliases and
triggers from one build, or one format, to the next.

CalmDialog is private. `native\build-calmdialog.ps1` makes `native\calmdialog`
from the checkout beside this one: run it on each machine, and after a change
there. It makes the evaluator too, for the debug tools (9.5). Git ignores the folder, and a published Intfic leaves it out. An Intfic
without the compiler has no "IDE: CalmDialog", and doesn't open `.cd` files
(`CalmDialogLanguage.IsHere`); its tests are skipped. The compiler
writes an Inform 6 program, and our `inform6.exe` makes the story from that,
both in the build folder.

Its templates count the guesses, with `(guesses += 1)`. In completion,
what such a line changes is a predicate and the sum is not, and F1 in a
calculation is about the comparison (`DialogCompleter.Plain`).

### 9.8 Inform 7 extensions

An extension is one `.i7x` file, and the third of Inform 7's templates makes
one (`InformExtension.cs`). It is a `GameLanguage` of its own,
`Inform7ExtensionLanguage`, with Inform 7's launch argument. Two languages with
the same argument share an editor and a command, so the editor goes from one to
the other when the template is chosen, or when Ctrl+O opens the other kind.
Its list of files has only itself in it. `GameTemplate.Language` says that a template is in
another language than the list it is in.

An extension is not a game, so F5 tries it in one of the examples from its
documentation: the one the cursor is in, or else the last one run, or the
first. The source of an example is what Inform would paste from it: the text
a tab in after `*:` (or the older `{*}`), and after any `{**}`. An example with
no such mark is only to be read, and isn't run. If the one chosen doesn't
include the extension, we add that; if there are none, it is an empty room.

The game is a project called Test among the extension's builds, with a copy
of the extension in its materials. Inform takes that copy over any other, even
a newer version that is installed. An extension that is in a game's materials
finds the others there, by `-nest`. Errors in either file are put on the
extension's own lines, since the example is part of it
(`GameCompiler.Problems`).

F6 is Install Extension. For all of your games, it copies the file to
`Documents\Inform\Extensions\<author>\<title>.i7x`, where the Inform apps
install them too and where every compile here looks; for one game, to that
game's materials. It asks before it replaces one. F7 has only the title and author, and both are required. A change
of either is made where the extension begins, where it ends, and where its
examples include it. There is nowhere in an extension to keep other settings:
it is tried in Glulx, unless its first line says "(for Z-machine only)" or the
like, and an example that needs fixed random numbers can seed the generator
itself.

Ctrl+J lists the documentation's chapters, sections, and examples after the
headings. Enter on a blank line in an example starts the next paragraph a tab
in (`GameLanguage.Margin`). With Autoindent off, the template has no example.

An extension may also be a folder, `Lamps-v1.i7xd`, with Inform 6 kits and
the like beside its source. Opening the `.i7x` in its `Source` folder works,
and F5 and F6 then copy the whole folder. The folder itself can't be opened,
there is no template for one, and examples in its `Examples` folder aren't
found.

### 9.9 Inform 7 games of several files

A game's files are its story, then the parts of it that are in files of
their own, and the extensions that belong to it alone. All but the story are
in the materials folder beside the project (`Inform7Language`):

- `Cave.inform\Source\story.ni`, listed as "story.ni".
- `Cave.materials\Source\kitchen.i7`, listed as "kitchen.i7". A heading
  brings it in: `Part 1 - Kitchen (see "kitchen.i7")`. The compiler also takes
  it without the quotes or the brackets.
- `Cave.materials\Extensions\Viv\Lamps.i7x`, listed as "Lamps by Viv", as
  `Include Lamps by Viv.` names it.

The compiler's rules for a part: the file starts with the same heading,
without the "see"; it has no other heading of that level or a higher one; and
in the story, what follows it needs a heading of that level or higher. So a
new part goes at the end of the story. Its level is that of the story's last
part, or else the highest the story uses, or else Part, which leaves room for
chapters and sections. A part may name parts and include extensions itself.

Ctrl+N with a plain name makes a part, and with one that ends in `.i7x`, an
extension, by the author typed ("Lamps by Viv.i7x") or else the story's. A
part that a heading names is made at the next save, with that heading in it.
An extension never is, since one that isn't in the materials may be the
library's or installed. For the same reason only an extension that is included
is listed. Add Existing File copies a file from elsewhere into the materials,
unless the game has a different one of that name.

An error in one of these files is on its own line there, and F8 goes to it.
Opening a part opens its game; opening an extension opens that alone, to run
its examples (9.8).

An extension is looked for in the game's materials, then in
`Documents\Inform`, then beside the extension being tried (9.8), then in
"Extra Inform 7 extension folders" on the Settings screen
(`IntficSettings.ExtensionFolders`), and in the compiler's library. The first
two win even over a newer version. An extra folder is one with an `Extensions`
folder in it, which is what `-nest` wants; picking the `Extensions` folder
itself lists the one it is in.

### 9.10 The Inform 7 index

Ctrl+D pops up the index of an Inform 7 game or extension, or packs it away,
and Alt+D goes to it (`IndexTree` in `GameIndex.cs`). It is one tree, after the
console:

- **World**: regions, the rooms in them, and what is in those, as the game
  starts, with each room's exits. Everywhere has the backdrops that are, and
  Nowhere what is out of play.
- **Actions**: the game's own, then each extension's in its groups. In one are
  its commands, then its rules by rulebook, in the order Inform follows them.
- **Rules**: every rulebook with something in it, and the activities. Those
  the author has added to are first.
- **Kinds**: each inside the one it is a kind of, with what there is of it.
- **Scenes**: when each begins and ends, and the rules for when it does.

A rule is its name, or when it applies and what it starts with; in it are its
conditions and its responses, by letter. Enter goes to the line something is from. That is in
the source if it is one of the game's files, and follows it if lines have
moved since the build, as a problem's does. Anything else, such as the
Standard Rules, opens in a read-only box.

It is of the last build that worked, kept as `index.json` in the build folder,
so it is there when the game is opened again. A build with problems leaves it
as it was. A new one keeps the cursor on the same thing, or the nearest around
it that is still there. An extension is compiled inside one of its examples, so
its places are put back to the `.i7x` (`GameEditor.Own`).

The compiler writes the file; its format is described at the top of the fork's
`inter\index-module\Chapter 3\Index Data.w`. Inform often has the wrong line
for a named value, so one is only gone to if it is named there
(`GameIndex.Checked`). Relations, tables, and phrases are in the file and not
in the tree; completion uses them.

## 10. Verification

`dotnet test Lightspeed.slnx` includes Intfic protocol, transcript, persistence,
sound, buffer, background speech, login, reconnection, and loopback socket
tests. The network tests use a temporary local listener
and do not depend on public servers. The parser tests split Telnet commands,
UTF-8 characters, and ANSI sequences across reads; the socket tests check
ordered writes, Nagle, remote closure, and cancellation.

`IntficStoryTests` drives `StoryWorld` with a fake interpreter: the
lines, the prompt, the echo, the status line, one key and a menu, a save
and a cancelled restore, a timer, the end and a restart, the choice of
interpreter, and the JSON splitter. One test plays the real Bocfel on a
story, a few turns and a save: the story is not in this repository, so
`INTFIC_STORY` names it, else `C:\admin\zcodegames\Advent.z5`, and on a
machine with neither it returns at once.

Another plays the real tadsr on both versions of Ditch Day, with a save and
TADS 3's hint menu: `ditch.gam` and `ditch3.t3`, from the folder
`INTFIC_TADS` names, else the knowledge base's `fileshare\tads`. Both are in
the `tests` folder of github.com/tads-intfic/tads-runner.

`IntficSoundTests` covers Glk's channels, TADS's layers, CalmAdventure's
sounds, the files they come from, and the volumes, with a fake interpreter;
then the real ones on small stories made with the real compilers. The audio
is a fake throughout. TADS 2 has no compiler here, so only its resource files
are covered, and not a SOUND tag in a real game. The test of what we give Git,
500 turns of undo and a fatal error said after its turn's text, is there too.

`IntficGameEditorTests` drives the game creator with a fake compiler and
interpreter, and once for each language with the real ones: errors, a
game played, and exports.

`IntficExtensionTests` is Inform 7 extensions, all on the real compiler: which
example is run, the lines errors are on, which copy is used, and installing,
to a folder that is not the real one (`InformExtension.Home`).
`IntficInformSourceTests` is the names told of an Inform 7 source without
compiling it, a sentence at a time.
`IntficInformFilesTests` is Inform 7 games of several files, on the real
compiler too: what is found, made, and copied, the errors, and the extra
folders.

`IntficTadsEditorTests` is the same for TADS 3: the project file, the list
and the files in it, and the real t3make and library, down to the line given
by an error in the running game.

`IntficDialogTests` is the same for Dialog, with the real dialogc and aavm: every
format, and a game in a folder with a name outside the system's code page,
with its status line, an undo, a save, and a transcript. The machine itself was
checked by playing the same games on it and on the Dialog Project's engine,
and comparing the text; that is not in the suite. `IntficCalmDialogTests` is
what CalmDialog has of its own, with its real compiler.

`IntficGameFilesTests` is games of several files in Inform 6 and
CalmAdventure: what is found, created, put in, taken out, and copied, then
the real compilers on a file that was created.

`IntficTemplateTests` compiles and plays every template that is not the
usual one with the real compilers and interpreters: Basic Inform on both
machines, PunyInform with version 3, adv3Lite, and each guess the number as
far as a word refused and a number read. `IntficCalmAdventureTests` does
the same for CalmAdventure, with its settings, its outline, its errors, and
a save. `IntficCompletionTests` completes on the real libraries, and checks
that no definition a plain search finds in them is missing.
`IntficDebugToolsTests` plays a small game on the real library and
goes round its trees, changes values and things, tries lines, and compiles an
image. The classes that run real
compilers, and the completion tests, share an xUnit collection, so they run one at a time: together
they starved the suite's real-time tests.

`IntficRulesTests` covers patterns and their captures, the world's
rules before the ones for every world, an alias's commands on a MUD and
a turn at a time on a story, each thing a trigger does, the rate that
holds a trigger setting itself off, the dialog and where each set is
kept, story IDs from a bare story, a blorb, and an IFID, and a world
file with a hand-edited null.
