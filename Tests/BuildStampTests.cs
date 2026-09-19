using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

public sealed class BuildStampTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "lightspeed-stamp-" + Guid.NewGuid().ToString("N"));

    public BuildStampTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Assembly(string name, DateTime written)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "");
        File.SetLastWriteTime(path, written);
    }

    [Fact]
    public void TheStampIsTheNewestMatchingAssembly()
    {
        var older = new DateTime(2026, 9, 18, 9, 5, 0);
        var newer = new DateTime(2026, 9, 19, 14, 32, 0);
        Assembly("Lightspeed.dll", older);
        Assembly("Lightspeed.Core.dll", newer);
        // Not the shell's: a dependency's age says nothing about ours.
        Assembly("Other.dll", newer.AddDays(1));

        Assert.Equal(newer, BuildStamp.Newest(_dir, "Lightspeed*.dll", "Srui*.dll"));
        Assert.Equal(newer.AddDays(1), BuildStamp.OfProgram(_dir));
    }

    [Fact]
    public void NothingToReadIsNoStamp()
    {
        Assert.Null(BuildStamp.Newest(_dir, "*.dll"));
        Assert.Null(BuildStamp.OfProgram(Path.Combine(_dir, "missing")));
        Assert.Null(BuildStamp.OfProgram(null));
    }

    [Fact]
    public void TheWordsAreShortEnoughToBeReadAloud()
    {
        Assert.Equal("19 Sep 14:32", BuildStamp.Format(new DateTime(2026, 9, 19, 14, 32, 58)));
        Assert.Equal("3 Jan 09:05", BuildStamp.Format(new DateTime(2027, 1, 3, 9, 5, 0)));
    }
}
