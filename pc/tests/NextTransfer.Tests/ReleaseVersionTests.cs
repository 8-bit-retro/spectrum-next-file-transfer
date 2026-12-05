using NextTransfer.Core;

namespace NextTransfer.Tests;

/// <summary>Release-tag parsing and comparison behind the PC app's update check.</summary>
public class ReleaseVersionTests
{
    [Theory]
    [InlineData("v0.9.8", "0.9.8.0")]
    [InlineData("0.9.8", "0.9.8.0")]
    [InlineData("V1.2", "1.2.0.0")]
    [InlineData(" v1.0.0 ", "1.0.0.0")]
    [InlineData("v1.2.3.4", "1.2.3.4")]
    public void ParsesTags(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), ReleaseVersion.Parse(tag));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v")]
    [InlineData("latest")]
    [InlineData("v1")]
    [InlineData("v1.0.0-beta")]
    [InlineData("v1.0.0+build")]
    [InlineData("1..2")]
    [InlineData("v1.2.3.4.5")]
    [InlineData("vv1.0")]
    public void RejectsBadTags(string? tag) => Assert.Null(ReleaseVersion.Parse(tag));

    [Theory]
    [InlineData("v0.9.9", "0.9.8", true)]
    [InlineData("v0.10.0", "0.9.8", true)]
    [InlineData("v1.0", "0.9.8", true)]
    [InlineData("v0.9.8", "0.9.8", false)]
    [InlineData("v0.9.8", "0.9.8.0", false)]
    [InlineData("v0.9.7", "0.9.8", false)]
    [InlineData("nonsense", "0.9.8", false)]
    public void ComparesWithCurrent(string tag, string current, bool newer) =>
        Assert.Equal(newer, ReleaseVersion.IsNewer(tag, Version.Parse(current)));

    [Fact]
    public void DisplaysThreeParts() => Assert.Equal("0.9.8", ReleaseVersion.Display(new Version(0, 9, 8, 0)));
}
