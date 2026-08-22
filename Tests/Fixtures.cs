using System.Reflection;
using System.Reflection.Emit;
using Lightspeed.Core;
using Srui;

namespace Lightspeed.Tests;

/// <summary>The shapes of entry an emitted fixture assembly can carry.</summary>
public enum EntryShape
{
    /// <summary>Contributes no programs: refused.</summary>
    Empty,

    NoDefaultConstructor,

    /// <summary>Throws from <see cref="IProgramEntry.Programs"/>.</summary>
    Throws,

    /// <summary>Contributes <see cref="FixturePrograms.Tagged"/> with the
    /// emit's tag: a real program, whose tag says which build answered.</summary>
    Tagged,
}

/// <summary>What a <see cref="EntryShape.Tagged"/> fixture calls back
/// into. The emitted assembly references this one by name, which the
/// loader resolves from the default context like any assembly already
/// loaded there.</summary>
public static class FixturePrograms
{
    public const string Name = "Fixture";

    public static IEnumerable<ProgramDefinition> Tagged(string tag) => new[]
    {
        new ProgramDefinition
        {
            Name = Name,
            Tagline = tag,
            Build = context => _ = new ListBox(context.App, tag, Array.Empty<string>()),
        },
    };
}

/// <summary>
/// Program assemblies emitted at test time with
/// <see cref="PersistedAssemblyBuilder"/>: ones that are wrong in
/// specific ways, for the refusals, and ones that differ only by a tag,
/// for proving that a reload runs the bits that were installed rather
/// than the ones that were loaded before.
/// </summary>
public static class EmittedPrograms
{
    /// <summary>An assembly carrying an <see cref="IProgramEntry"/> of
    /// the given shape, stamped (or not) with the given contract
    /// version (null: the attribute's default), saved as
    /// <c>&lt;directory&gt;\&lt;name&gt;.dll</c>.</summary>
    public static string Emit(string directory, string name, bool stamped = true,
        int? contractVersion = null, EntryShape shape = EntryShape.Empty, string tag = "")
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
        var module = builder.DefineDynamicModule(name);
        var entry = module.DefineType(
            "Fixture.Entry", TypeAttributes.Public | TypeAttributes.Class,
            typeof(object), new[] { typeof(IProgramEntry) });
        if (shape == EntryShape.NoDefaultConstructor)
        {
            var ctor = entry.DefineConstructor(
                MethodAttributes.Public, CallingConventions.Standard, new[] { typeof(int) });
            var il = ctor.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
            il.Emit(OpCodes.Ret);
        }
        else
        {
            entry.DefineDefaultConstructor(MethodAttributes.Public);
        }
        var programs = entry.DefineMethod(
            nameof(IProgramEntry.Programs),
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig
                | MethodAttributes.NewSlot | MethodAttributes.Final,
            typeof(IEnumerable<ProgramDefinition>), new[] { typeof(ProgramServices) });
        var body = programs.GetILGenerator();
        switch (shape)
        {
            case EntryShape.Throws:
                body.Emit(OpCodes.Ldstr, "fixture refused");
                body.Emit(OpCodes.Newobj,
                    typeof(InvalidOperationException).GetConstructor(new[] { typeof(string) })!);
                body.Emit(OpCodes.Throw);
                break;
            case EntryShape.Tagged:
                body.Emit(OpCodes.Ldstr, tag);
                body.Emit(OpCodes.Call,
                    typeof(FixturePrograms).GetMethod(nameof(FixturePrograms.Tagged))!);
                body.Emit(OpCodes.Ret);
                break;
            default:
                body.Emit(OpCodes.Call,
                    typeof(Array).GetMethod(nameof(Array.Empty))!.MakeGenericMethod(typeof(ProgramDefinition)));
                body.Emit(OpCodes.Ret);
                break;
        }
        entry.DefineMethodOverride(programs, typeof(IProgramEntry).GetMethod(nameof(IProgramEntry.Programs))!);
        var entryType = entry.CreateType();
        if (stamped)
        {
            var attributeCtor = typeof(ProgramAssemblyAttribute).GetConstructor(new[] { typeof(Type) })!;
            var versionProperty = typeof(ProgramAssemblyAttribute)
                .GetProperty(nameof(ProgramAssemblyAttribute.ContractVersion))!;
            builder.SetCustomAttribute(contractVersion is { } version
                ? new CustomAttributeBuilder(
                    attributeCtor, new object[] { entryType },
                    new[] { versionProperty }, new object[] { version })
                : new CustomAttributeBuilder(attributeCtor, new object[] { entryType }));
        }
        var path = Path.Combine(directory, name + ".dll");
        builder.Save(path);
        return path;
    }
}
