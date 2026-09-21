using Lightspeed.Core;
using Lightspeed.Files;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The one test that asks the real shell: the interop behind
/// <see cref="WindowsFileOpener.EnumerateStartMenu"/> is nothing a fake
/// can vouch for. What any Windows machine lists is enough to assert
/// on: something, named, with an id, and a packaged app among them.
/// Nothing is launched.</summary>
public sealed class StartMenuTests
{
    [Fact]
    public void TheRealStartMenuIsListedWithNamesAndIds()
    {
        if (!OperatingSystem.IsWindows())
            return;
        IReadOnlyList<StartMenuEntry> entries = Array.Empty<StartMenuEntry>();
        var thread = new Thread(() => entries = new WindowsFileOpener().EnumerateStartMenu());
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.NotEmpty(entries);
        Assert.All(entries, entry =>
        {
            Assert.NotEqual("", entry.Name);
            Assert.NotEqual("", entry.AppId);
        });
        Assert.Contains(entries, entry => entry.AppId.Contains('!'));
        Assert.Contains(entries, entry => entry.IsProgram);
    }
}
