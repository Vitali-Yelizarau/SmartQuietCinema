using SmartQuietCinema.Maui.WinUI;

namespace SmartQuietCinema.Tests;

/// <summary>Checks how the log names the running build.</summary>
public sealed class BuildIdentityTests
{
    /// <summary>
    /// The commit must be short, a build of uncommitted source code must be recognizable, and a build without Git must work. Prevents an uncommitted build that looks like
    /// a clean commit.
    /// </summary>
    /// <param name="text">What the build has written.</param>
    /// <param name="version">The expected version.</param>
    /// <param name="revision">The expected revision, or null.</param>
    [Theory]
    [InlineData("1.0+c3e00f3eeaf237c13195ece8ab05c4336b21b064", "1.0", "c3e00f3")]
    [InlineData("1.0+c3e00f3eeaf237c13195ece8ab05c4336b21b064.modified", "1.0", "c3e00f3-modified")]
    [InlineData("1.0+c3e00f3eeaf237c13195ece8ab05c4336b21b064.unverified", "1.0", "c3e00f3-unverified")]
    [InlineData("2.1-beta", "2.1-beta", null)]
    [InlineData("1.0+", "1.0", null)]
    [InlineData(null, "-", null)]
    public void RevisionIsShortAndMarked(string? text, string version, string? revision) => Assert.Equal(new BuildIdentity(version, revision, "build"), BuildIdentity.Parse(text, "build"));

    /// <summary>The build identifier must be short, repeatable, and depend on every assembly. Prevents different builds with the same identifier.</summary>
    [Fact]
    public void BuildDependsOnTheAssemblies()
    {
        BuildIdentity first = BuildIdentity.Read(typeof(BuildIdentityTests).Assembly, typeof(Core.Diagnostics.LogEvents).Assembly);
        Assert.Matches("^[0-9a-f]{8}$", first.Build);
        Assert.Equal(first, BuildIdentity.Read(typeof(BuildIdentityTests).Assembly, typeof(Core.Diagnostics.LogEvents).Assembly));
        Assert.NotEqual(first.Build, BuildIdentity.Read(typeof(BuildIdentityTests).Assembly).Build);
    }
}
