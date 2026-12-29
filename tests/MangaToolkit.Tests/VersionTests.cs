using System.Text.RegularExpressions;

namespace MangaToolkit.Tests;

public sealed class VersionTests
{
    [Fact]
    public void Version_looks_like_semver()
    {
        Assert.Matches(new Regex(@"^\d+\.\d+\.\d+$"), AppVersion.Current);
    }
}
