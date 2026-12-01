using Xunit;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Tests;

public sealed class MediaPathsTests
{
    [Theory]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("直播：今天/开心?", "直播：今天_开心_")]
    [InlineData("...", "未命名")]
    public void NamesArePortable(string input, string expected)
    {
        Assert.Equal(expected, MediaPaths.SafeName(input));
    }

    [Fact]
    public void ParentTraversalIsRejected()
    {
        Assert.Throws<InfrastructureException>(() => MediaPaths.Resolve(Path.GetTempPath(), "../outside.flv"));
    }

    [Theory]
    [InlineData("recording/part.flv")]
    [InlineData(@"recording\part.flv")]
    public void ResolvesArchivedMediaOnEitherPlatform(string path)
    {
        var root = Path.Combine(Path.GetTempPath(), "recorder-media");
        Assert.Equal(Path.Combine(root, "recording", "part.flv"), MediaPaths.Resolve(root, path));
    }

    [Theory]
    [InlineData(@"..\private.txt")]
    [InlineData(@"C:\outside.flv")]
    [InlineData(@"\\host\share\recording.flv")]
    public void RejectsForeignAbsoluteAndEscapingPaths(string path)
    {
        Assert.Throws<InfrastructureException>(() => MediaPaths.Resolve(Path.GetTempPath(), path));
    }

    [Fact]
    public void LongUnicodeTitlesLeaveRoomForTimestampAndStableId()
    {
        var title = MediaPaths.SafeName(new string('录', 200));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(title) <= 120);
        Assert.DoesNotContain('\uFFFD', title);
    }
}
