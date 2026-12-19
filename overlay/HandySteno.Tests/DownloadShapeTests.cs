using System.Text.Json;
using HandySteno.Overlay;
using Xunit;

public sealed class DownloadShapeTests
{
    private sealed record Frame(string Arrow, string Fill, int Step, bool Still, double[] Numbers);

    [Fact]
    public void FramesMatchTheApprovedCanvas()
    {
        var frames = JsonSerializer.Deserialize<Frame[]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "download-frames.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        foreach (var frame in frames)
        {
            var model = new DownloadShape(Enum.Parse<DownloadArrow>(frame.Arrow, true), Enum.Parse<DownloadFill>(frame.Fill, true));
            const double share = .56;
            if (!frame.Still)
                for (var i = 1; i <= frame.Step; i++)
                    model.Advance(1.0 / 30, share, i >= 156 ? DownloadState.Done : DownloadState.Running);
            var state = frame.Step >= 156 ? DownloadState.Done : DownloadState.Running;
            var actual = Summarize(model.Frame(share, state, frame.Still, 3 / (192.0 / 2 / 1.34), 0x2b46c4, 0x00808c, 0x635d57));
            for (var i = 0; i < actual.Length; i++)
                Assert.True(Math.Abs(actual[i] - frame.Numbers[i]) < 0.00001,
                    $"{frame.Arrow}/{frame.Fill} frame {frame.Step}, still={frame.Still}, value {i}: expected {frame.Numbers[i]}, got {actual[i]}");
        }
    }

    [Fact]
    public void PauseAndDisconnectionSettleAndUnknownLengthStillMovesWhileRunning()
    {
        var model = new DownloadShape(DownloadArrow.Outline, DownloadFill.Top);
        Assert.False(model.Moving(DownloadState.Paused));
        Assert.True(model.Moving(DownloadState.Running));
        model.Advance(1.5, null, DownloadState.Running);
        Assert.False(model.Moving(DownloadState.Interrupted));
        Assert.False(model.Moving(DownloadState.Paused));
        for (var i = 0; i < 180; i++) model.Advance(1.0 / 30, null, DownloadState.Running);
        Assert.True(model.Moving(DownloadState.Running));
        for (var i = 0; i < 400; i++) model.Advance(1.0 / 30, null, DownloadState.Done);
        Assert.False(model.Moving(DownloadState.Done));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DisabledAnimationsSettleTheDownloadImmediately(bool user, bool windows)
    {
        var policy = new RayMotion();
        var model = new DownloadShape(DownloadArrow.Outline, DownloadFill.Top);
        Assert.True(model.Recheck(.5, DownloadState.Running, true, policy));
        model.Advance(.1, .5, DownloadState.Running);
        policy.User = user;
        policy.Windows = windows;
        Assert.False(model.Recheck(.5, DownloadState.Running, true, policy));
        Assert.False(model.Recheck(1, DownloadState.Done, true, policy));
        policy.User = policy.Windows = true;
        Assert.False(model.Recheck(1, DownloadState.Done, true, policy));
        Assert.Equal(Summarize(model.Frame(1, DownloadState.Done, true, .02, 0x2b46c4, 0x00808c, 0x635d57)),
            Summarize(model.Frame(1, DownloadState.Done, false, .02, 0x2b46c4, 0x00808c, 0x635d57)));
    }

    private static double[] Summarize(IReadOnlyList<DownloadStroke> strokes)
    {
        var sums = new double[12];
        for (var i = 0; i < strokes.Count; i++)
        {
            var stroke = strokes[i];
            var weight = i + 1;
            sums[0]++;
            sums[1] += stroke.Width * weight;
            sums[2] += stroke.Opacity * weight;
            sums[3] += (stroke.Ink >> 16) * weight;
            sums[4] += ((stroke.Ink >> 8) & 255) * weight;
            sums[5] += (stroke.Ink & 255) * weight;
            for (var j = 0; j < stroke.Paths.Length; j++)
            {
                sums[6]++;
                var path = stroke.Paths[j];
                for (var k = 0; k < path.Length; k++)
                {
                    sums[7]++;
                    var n = weight * (j + 1) * (k + 1);
                    sums[8] += n * path[k].X;
                    sums[9] += n * path[k].Y;
                }
            }
            foreach (var clip in stroke.Clip ?? [])
            {
                sums[10]++;
                sums[11] += weight * (clip.Left + 2 * clip.Top + 3 * clip.Right + 4 * clip.Bottom);
            }
        }
        return sums;
    }
}
