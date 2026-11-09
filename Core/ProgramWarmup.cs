using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Lightspeed.Core;

/// <summary>
/// Compiles a loaded program's methods ahead of their first call, on a
/// thread of its own. A method is otherwise compiled on the thread that
/// first calls it, which for anything a key reaches is the app thread
/// every program shares - and a program has no precompiled code to fall
/// back on, since the runtime ignores ReadyToRun in a collectible
/// context (the repository CLAUDE.md, section 4.6). So the first open of
/// a large screen stalled the whole shell for as long as its methods
/// took to compile. Started by the loader for every program it loads,
/// at launch and on a reload alike.
///
/// Only the program's own assembly is prepared: a private dependency is
/// mostly code the program never calls. Open generics cannot be
/// prepared and are left to their first call. Nothing here may run a
/// program's code, so where preparing a method could run a static
/// constructor it is skipped (see <see cref="Prepare"/>).
///
/// The thread holds the assembly, and so its context, until it ends.
/// <see cref="Stop"/> ends it and waits, which is what lets an unload
/// leave nothing of the program referenced.
/// </summary>
internal sealed class ProgramWarmup
{
    private readonly Thread _thread;
    private volatile bool _stop;

    /// <summary>Methods compiled so far.</summary>
    public int Prepared => _prepared;
    private int _prepared;

    /// <summary>Methods the runtime would not compile ahead of time;
    /// their first call decides what that means.</summary>
    public int Failed => _failed;
    private int _failed;

    /// <summary>How long the pass took, once it has ended.</summary>
    public TimeSpan Elapsed { get; private set; }

    /// <summary>True once the pass has ended, finished or stopped.</summary>
    public bool Done => !_thread.IsAlive;

    private ProgramWarmup(Assembly assembly, string name)
    {
        // The closure is the thread's alone: once it ends, nothing here
        // holds the assembly.
        _thread = new Thread(() => Run(assembly))
        {
            IsBackground = true,
            Name = "warmup-" + name,
            // The user's first keys matter more than being ready for
            // the ones after.
            Priority = ThreadPriority.BelowNormal,
        };
    }

    public static ProgramWarmup Start(Assembly assembly, string name)
    {
        var warmup = new ProgramWarmup(assembly, name);
        warmup._thread.Start();
        return warmup;
    }

    /// <summary>End the pass and wait for its thread: one method's
    /// compilation at most.</summary>
    public void Stop()
    {
        _stop = true;
        _thread.Join();
    }

    private void Run(Assembly assembly)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                // A type that will not load is its first caller's
                // error to report, not this pass's.
                types = e.Types.Where(t => t is not null).ToArray()!;
            }
            Prepare(types, () => _stop, () => Interlocked.Increment(ref _prepared),
                () => Interlocked.Increment(ref _failed));
        }
        catch (Exception)
        {
            // Warming is an optimisation. Whatever went wrong will go
            // wrong again, in the open, when the code is really called.
        }
        Elapsed = clock.Elapsed;
    }

    private const BindingFlags Declared = BindingFlags.DeclaredOnly
        | BindingFlags.Instance | BindingFlags.Static
        | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Compile every method of the types that can be compiled
    /// without running anything. A type with a static constructor of
    /// its own (not just field initializers) promises that constructor
    /// runs at the first use of the type and not before; preparing one
    /// of its static methods or constructors can be taken by the
    /// runtime as that first use, so those are left alone and only its
    /// instance methods are prepared. Field initializers alone carry no
    /// such promise.</summary>
    internal static void Prepare(IEnumerable<Type> types, Func<bool> stop, Action prepared,
        Action? failed = null)
    {
        foreach (var type in types)
        {
            if (type.ContainsGenericParameters)
                continue;
            var precise = type.TypeInitializer is not null
                && (type.Attributes & TypeAttributes.BeforeFieldInit) == 0;
            MethodBase[] methods;
            try
            {
                methods = type.GetMethods(Declared).Cast<MethodBase>()
                    .Concat(type.GetConstructors(Declared))
                    .ToArray();
            }
            catch (Exception)
            {
                continue;
            }
            foreach (var method in methods)
            {
                if (stop())
                    return;
                if (method.IsAbstract || method.ContainsGenericParameters)
                    continue;
                if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0
                    || (method.GetMethodImplementationFlags() & MethodImplAttributes.CodeTypeMask)
                        != MethodImplAttributes.IL)
                    continue;
                if (precise && (method.IsStatic || method.IsConstructor))
                    continue;
                try
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    prepared();
                }
                catch (Exception)
                {
                    // This method's own trouble; see Run.
                    failed?.Invoke();
                }
            }
        }
    }
}
