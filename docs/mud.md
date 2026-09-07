# MUD

## 1. Connecting

MUD connects to text worlds over Telnet. Launch it and enter the host,
port, and MUD name, then activate Connect. A host with several addresses
is tried on each of them, a quarter of a second apart, and the first to
answer is kept. Each instance has its own connection and transcript. We
switch between worlds through Lightspeed's task switcher.

Connect, Disconnect, and Reconnect are available in the command palette.
Connect opens the connection fields when disconnected. Reconnect uses the
current world's details. Disconnect leaves the transcript available for
review. Closing an instance closes its connection.

## 2. Playing

Enter sends the input, including an empty line. Up and Down recall previous
commands. Tab moves between input and output. While reviewing output,
typing, Backspace, and Enter operate the input without moving focus.
Incoming lines are spoken through Lightspeed's ordinary speech handling.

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

## 3. World files

Ctrl+S saves connection details to a `.mud` file. The first save opens the
file picker with the MUD name as the suggested filename. Subsequent saves
use the same path. Ctrl+Shift+S opens Save As. A filename without a dot gets
the `.mud` extension.

Opening a world file connects immediately. Ctrl+O opens a file in another
MUD instance, leaving the current world running. World files contain only
the name, host, port, and format version; they do not contain credentials,
command history, or transcripts. Saving a world does not save game state.

## 4. Protocol

We use UTF-8 over TCP with Nagle disabled. The streaming Telnet parser
supports remote echo, suppress-go-ahead, terminal type, window size, and
end-of-record negotiation. GA and negotiated EOR delimit prompts; a quiet
interval also releases text without a newline. ANSI formatting and terminal
control strings are stripped from the line transcript.

Unsupported options are refused. Compression, TLS, GMCP, MXP, sound
protocols, aliases, triggers, and scripting are not implemented.

## 5. Verification

`dotnet test Lightspeed.slnx` includes MUD protocol, transcript, persistence,
and loopback socket tests. The network tests use a temporary local listener
and do not depend on public servers. The parser tests split Telnet commands,
UTF-8 characters, and ANSI sequences across reads; the socket tests check
ordered writes, Nagle, remote closure, and cancellation.
