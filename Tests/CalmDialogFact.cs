using Lightspeed.Intfic;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>A test that needs CalmDialog's compiler, which is private and
/// not on every machine.</summary>
public sealed class CalmDialogFactAttribute : FactAttribute
{
    internal const string Absent = "CalmDialog is not here (Intfic\\native\\build-calmdialog.ps1)";
    public CalmDialogFactAttribute() => Skip = CalmDialogLanguage.IsHere ? null : Absent;
}

/// <summary>The same, for several cases.</summary>
public sealed class CalmDialogTheoryAttribute : TheoryAttribute
{
    public CalmDialogTheoryAttribute() => Skip = CalmDialogLanguage.IsHere ? null : CalmDialogFactAttribute.Absent;
}
