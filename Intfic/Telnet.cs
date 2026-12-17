using System.Text;

namespace Lightspeed.Intfic;

/// <summary>A passive Telnet client: options start disabled and we only
/// answer requests. No outstanding requests means no crossed negotiations.
/// Parser state, including UTF-8 and terminal escapes, spans socket reads.</summary>
internal sealed class Telnet(Action<byte[]> send, Action<string> line, Action<bool> echo)
{
    private enum State { Text, Command, Option, Sub, SubCommand }
    private State _state;
    private byte _verb;
    private readonly bool[] _local = new bool[256], _remote = new bool[256];
    private readonly List<byte> _sub = new();
    private bool _subOverflow;
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _text = new();
    private int _ansi;
    private bool _afterCr;

    public void Feed(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            switch (_state)
            {
                case State.Text:
                    if (b == 255) _state = State.Command;
                    else Decode(b);
                    break;
                case State.Command:
                    _state = State.Text;
                    if (b == 255) Decode(b);
                    else if (b is 251 or 252 or 253 or 254) { _verb = b; _state = State.Option; }
                    else if (b == 250) { _sub.Clear(); _subOverflow = false; _state = State.Sub; }
                    else if (b == 249 || (b == 239 && _remote[25])) Flush();
                    break;
                case State.Option:
                    Negotiate(_verb, b);
                    _state = State.Text;
                    break;
                case State.Sub:
                    if (b == 255) _state = State.SubCommand;
                    else SubByte(b);
                    break;
                case State.SubCommand:
                    if (b == 240) { Subnegotiation(); _state = State.Text; }
                    else { if (b == 255) SubByte(b); _state = State.Sub; }
                    break;
            }
        }
    }

    private void SubByte(byte b)
    {
        if (_sub.Count < 1024) _sub.Add(b);
        else _subOverflow = true;
    }

    private void Negotiate(byte verb, byte option)
    {
        if (verb == 251)
        {
            if (option is 1 or 3 or 25)
            {
                if (!_remote[option])
                {
                    _remote[option] = true;
                    send([255, 253, option]);
                    if (option == 1) echo(true);
                }
            }
            else send([255, 254, option]);
        }
        else if (verb == 252 && _remote[option])
        {
            _remote[option] = false;
            send([255, 254, option]);
            if (option == 1) echo(false);
        }
        else if (verb == 253)
        {
            if (option is 3 or 24 or 31)
            {
                if (!_local[option])
                {
                    _local[option] = true;
                    send([255, 251, option]);
                    if (option == 31) send([255, 250, 31, 0, 220, 0, 50, 255, 240]);
                }
            }
            else send([255, 252, option]);
        }
        else if (verb == 254 && _local[option])
        {
            _local[option] = false;
            send([255, 252, option]);
        }
    }

    private void Subnegotiation()
    {
        if (!_subOverflow && _sub.Count == 2 && _sub[0] == 24 && _sub[1] == 1 && _local[24])
            send([255, 250, 24, 0, .. Encoding.ASCII.GetBytes("LIGHTSPEED"), 255, 240]);
    }

    internal static byte[] EncodeLine(string text)
    {
        // A submission is one line: the console enters a pasted block line
        // by line, so a break here can only be stray, and is a space.
        var bytes = Encoding.UTF8.GetBytes(text.Replace("\r", "").Replace("\n", " ") + "\r\n");
        var escaped = new List<byte>(bytes.Length);
        foreach (var b in bytes)
        {
            escaped.Add(b);
            if (b == 255) escaped.Add(b);
        }
        return escaped.ToArray();
    }

    private void Decode(byte b)
    {
        Span<byte> bytes = stackalloc byte[1] { b };
        Span<char> chars = stackalloc char[2];
        var count = _decoder.GetChars(bytes, chars, flush: false);
        foreach (var c in chars[..count]) Character(c);
    }

    private void Character(char c)
    {
        // CSI, OSC and string controls are consumed before ConsolePane sees
        // them; its regex cannot retain an escape split across reads.
        if (_ansi != 0)
        {
            switch (_ansi)
            {
                case 1: _ansi = c switch { '[' => 2, ']' => 3, 'P' or '^' or '_' => 4, >= ' ' and <= '/' => 6, _ => 0 }; break;
                case 2: if (c is >= '@' and <= '~') _ansi = 0; break;
                case 3: case 4: if (c == '\a') _ansi = 0; else if (c == '\x1b') _ansi = 5; break;
                case 5: _ansi = c == '\\' ? 0 : 4; break;
                case 6: if (c is >= '0' and <= '~') _ansi = 0; break;
            }
            return;
        }
        if (c == '\x1b') { _ansi = 1; return; }
        if (_afterCr)
        {
            _afterCr = false;
            if (c is '\n' or '\0') return;
        }
        if (c == '\r') { Flush(); _afterCr = true; }
        else if (c == '\n') Flush();
        else if (c == '\b') { if (_text.Length > 0) _text.Length--; }
        else if (!char.IsControl(c) || c == '\t')
        {
            _text.Append(c);
            if (_text.Length >= 65536) Flush();
        }
    }

    /// <summary>Commit a prompt after GA/EOR or a quiet interval. Clearing
    /// the pending text prevents a later newline speaking it twice.</summary>
    public void Flush()
    {
        var value = _text.ToString().TrimEnd();
        _text.Clear();
        if (value.Length != 0) line(value);
    }

    public void Finish()
    {
        Span<char> tail = stackalloc char[2];
        var count = _decoder.GetChars(ReadOnlySpan<byte>.Empty, tail, flush: true);
        foreach (var c in tail[..count]) Character(c);
        Flush();
    }
}
