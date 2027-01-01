// Records what the machine was doing when it stalled: how long NVDA and
// Lightspeed take to answer a message, and which processes were using
// the processor and the disk. A stall with Lightspeed busy is traced.
//
//   dotnet run -c Release --project Tools/Stalls [-- folder [seconds]]
//
// Ctrl+C ends it. Only figures and process names are written down.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Lightspeed.Stalls;

const int SampleMs = 1000;
const int StallMs = 400;
const int TraceEveryMs = 120_000;
const int MostTraces = 15;

var folder = args.Length > 0 ? args[0] : Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".lightspeed", "logs", "stalls");
var seconds = args.Length > 1 ? int.Parse(args[1]) : int.MaxValue;
Directory.CreateDirectory(folder);
var name = $"{DateTime.Now:yyyy-MM-dd HHmmss}";
using var samples = new StreamWriter(Path.Combine(folder, name + ".csv")) { AutoFlush = true };
using var stalls = new StreamWriter(Path.Combine(folder, name + " stalls.txt")) { AutoFlush = true };
samples.WriteLine("time,nvdaMs,lightspeedMs,lateMs,cpu%,dpc%,lsCpu%,lsPrivateMB,lsIoMBps,lsFaultsPerSec,lsThreads,top");

var stopping = false;
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stopping = true;
};

// The recorder has to keep time while everything else is stuck.
Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High;
var nvda = new Pinger(() => Windows.Find("nvda"));
var lightspeed = new Pinger(() => Windows.Find("Lightspeed"));
Say($"Recording to {folder}");

var before = Machine.Look();
var clock = Stopwatch.StartNew();
var due = (long)SampleMs;
var lastTrace = (long)-TraceEveryMs;
var traces = 0;
while (!stopping && clock.Elapsed.TotalSeconds < seconds)
{
    Thread.Sleep((int)Math.Max(1, due - clock.ElapsedMilliseconds));
    var late = clock.ElapsedMilliseconds - due;
    due = clock.ElapsedMilliseconds + SampleMs;

    var now = Machine.Look();
    var use = Machine.Use(before, now);
    var ls = use.FirstOrDefault(u => u.Name.Equals("Lightspeed.exe", StringComparison.OrdinalIgnoreCase));
    var total = now.Busy(before, out var dpc);
    before = now;
    var nvdaMs = nvda.Worst();
    var lsMs = lightspeed.Worst();
    var top = string.Join("; ", use.OrderByDescending(u => u.Cpu).Take(4)
        .Concat(use.OrderByDescending(u => u.IoMBps).Take(2)).DistinctBy(u => u.Id)
        .Select(u => $"{u.Name} {u.Cpu:0}% {u.IoMBps:0}MB/s"));
    samples.WriteLine(FormattableString.Invariant(
        $"{DateTime.Now:HH:mm:ss.fff},{nvdaMs},{lsMs},{late},{total:0},{dpc:0.0},{ls?.Cpu ?? 0:0},{ls?.PrivateMB ?? 0:0},{ls?.IoMBps ?? 0:0.0},{ls?.Faults ?? 0:0},{ls?.Threads ?? 0},{top}"));

    if (nvdaMs < StallMs && lsMs < StallMs && late < StallMs)
        continue;
    Say($"NVDA {nvdaMs} ms, Lightspeed {lsMs} ms, recorder {late} ms late; processor {total:0}%, drivers {dpc:0.0}%; {top}");
    // One core's worth, or its own window stuck: worth seeing inside.
    if (ls is null || (ls.Cpu < 80 && lsMs < StallMs)
        || traces == MostTraces || clock.ElapsedMilliseconds - lastTrace < TraceEveryMs)
        continue;
    lastTrace = clock.ElapsedMilliseconds;
    traces++;
    Trace(ls.Id, Path.Combine(folder, $"{DateTime.Now:yyyy-MM-dd HHmmss}.nettrace"));
}
Say("Stopped");

void Say(string line)
{
    line = $"{DateTime.Now:HH:mm:ss}  {line}";
    Console.WriteLine(line);
    stalls.WriteLine(line);
}

void Trace(int id, string path)
{
    try
    {
        var tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".dotnet", "tools", "dotnet-trace.exe");
        var info = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[]
        {
            "collect", "-p", id.ToString(), "-o", path, "--duration", "00:00:00:10",
            "--profile", "dotnet-sampled-thread-time,gc-verbose",
        })
            info.ArgumentList.Add(arg);
        // Nothing reads its output, and it must not land among ours.
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        var process = Process.Start(info)!;
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        Say($"Tracing Lightspeed for ten seconds: {Path.GetFileName(path)}");
    }
    catch (System.ComponentModel.Win32Exception e)
    {
        Say($"Could not trace: {e.Message}");
    }
}

namespace Lightspeed.Stalls
{
    /// <summary>Asks a program's window for an answer ten times a second,
    /// on a thread of its own, and keeps the longest wait. The message
    /// (WM_NULL) does nothing: an answer means the thread the window
    /// belongs to is taking messages.</summary>
    internal sealed class Pinger
    {
        private readonly Func<nint> _find;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _worst;
        private long _asked = -1;

        public Pinger(Func<nint> find)
        {
            _find = find;
            new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
        }

        /// <summary>The longest wait since the last call, one still
        /// going on included.</summary>
        public long Worst()
        {
            var worst = Interlocked.Exchange(ref _worst, 0);
            var asked = Volatile.Read(ref _asked);
            return asked < 0 ? worst : Math.Max(worst, _clock.ElapsedMilliseconds - asked);
        }

        private void Run()
        {
            nint window = 0;
            long looked = -10_000;
            while (true)
            {
                if (!Windows.IsWindow(window))
                {
                    window = 0;
                    if (_clock.ElapsedMilliseconds - looked > 2000)
                    {
                        looked = _clock.ElapsedMilliseconds;
                        window = _find();
                    }
                }
                if (window != 0)
                {
                    var from = _clock.ElapsedMilliseconds;
                    Volatile.Write(ref _asked, from);
                    Windows.SendMessageTimeoutW(window, 0, 0, 0, 0, 30_000, out _);
                    Volatile.Write(ref _asked, -1);
                    var took = _clock.ElapsedMilliseconds - from;
                    if (took > Interlocked.Read(ref _worst))
                        Interlocked.Exchange(ref _worst, took);
                }
                Thread.Sleep(100);
            }
        }
    }

    internal static unsafe class Windows
    {
        /// <summary>A top-level window of the named process, hidden ones
        /// included: NVDA's only one usually is.</summary>
        public static nint Find(string process)
        {
            var ids = Process.GetProcessesByName(process).Select(p => (uint)p.Id).ToHashSet();
            if (ids.Count == 0)
                return 0;
            nint found = 0;
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out var id);
                if (!ids.Contains(id))
                    return true;
                // The main window's thread is the one that matters;
                // a titled window belongs to it in both programs.
                if (GetWindowTextLengthW(window) == 0)
                    return true;
                var text = new char[64];
                fixed (char* buffer = text)
                {
                    var length = GetWindowTextW(window, buffer, text.Length);
                    if (!new string(text, 0, length).StartsWith(process, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                found = window;
                return false;
            }, 0);
            return found;
        }

        private delegate bool EnumProc(nint window, nint state);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc each, nint state);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(nint window, out uint process);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLengthW(nint window);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextW(nint window, char* buffer, int size);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(nint window);

        [DllImport("user32.dll")]
        public static extern nint SendMessageTimeoutW(nint window, uint message, nint wParam, nint lParam,
            uint flags, uint milliseconds, out nint result);
    }

    internal sealed record Used(int Id, string Name, double Cpu, double IoMBps, double PrivateMB, double Faults, int Threads);

    /// <summary>Every process's figures from one system call, which
    /// needs no rights over any of them and costs a millisecond or
    /// two.</summary>
    internal sealed unsafe class Machine
    {
        private readonly record struct Figures(string Name, long Cpu, long Io, long Private, uint Faults, int Threads);

        private readonly Dictionary<int, Figures> _processes = new();
        private long _idle, _kernelAndUser, _dpc;

        public long At { get; } = Stopwatch.GetTimestamp();

        public static Machine Look()
        {
            var result = new Machine();
            var buffer = new byte[2 << 20];
            int needed;
            while (true)
            {
                int status;
                fixed (byte* p = buffer)
                    status = NtQuerySystemInformation(5, p, buffer.Length, out needed);
                if (status == 0)
                    break;
                if (needed <= buffer.Length)
                    return result;
                buffer = new byte[needed + (64 << 10)];
            }
            // SYSTEM_PROCESS_INFORMATION, x64 offsets.
            fixed (byte* start = buffer)
            {
                var at = start;
                while (true)
                {
                    var id = (int)*(long*)(at + 80);
                    var name = *(ushort*)(at + 56) is var length and > 0
                        ? new string(*(char**)(at + 64), 0, length / 2)
                        : "Idle";
                    if (id != 0)
                        result._processes[id] = new Figures(name, *(long*)(at + 40) + *(long*)(at + 48),
                            *(long*)(at + 232) + *(long*)(at + 240), *(long*)(at + 200),
                            *(uint*)(at + 128), *(int*)(at + 4));
                    var next = *(uint*)at;
                    if (next == 0)
                        break;
                    at += next;
                }
            }
            // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION per processor:
            // idle, kernel (idle included), user, DPC, interrupt.
            var processors = new long[6 * Environment.ProcessorCount];
            fixed (long* p = processors)
                _ = NtQuerySystemInformation(8, (byte*)p, processors.Length * sizeof(long), out _);
            for (var i = 0; i < processors.Length; i += 6)
            {
                result._idle += processors[i];
                result._kernelAndUser += processors[i + 1] + processors[i + 2];
                result._dpc += processors[i + 3] + processors[i + 4];
            }
            return result;
        }

        /// <summary>Of one processor for a process, so 300 is three.</summary>
        public static List<Used> Use(Machine before, Machine now)
        {
            var seconds = Stopwatch.GetElapsedTime(before.At, now.At).TotalSeconds;
            var result = new List<Used>();
            foreach (var (id, a) in now._processes)
            {
                var b = before._processes.TryGetValue(id, out var old) && old.Name == a.Name ? old : default;
                result.Add(new Used(id, a.Name, (a.Cpu - b.Cpu) / 1e5 / seconds,
                    (a.Io - b.Io) / 1e6 / seconds, a.Private / 1e6, unchecked(a.Faults - b.Faults) / seconds, a.Threads));
            }
            return result;
        }

        /// <summary>Of the whole machine; the drivers' share apart.</summary>
        public double Busy(Machine before, out double dpc)
        {
            var total = Math.Max(1, _kernelAndUser - before._kernelAndUser);
            dpc = 100.0 * (_dpc - before._dpc) / total;
            return 100.0 - 100.0 * (_idle - before._idle) / total;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int kind, byte* buffer, int size, out int needed);
    }
}
