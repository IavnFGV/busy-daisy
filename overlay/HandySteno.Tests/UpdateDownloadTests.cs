using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using AppSupport;
using HandySteno.Client;
using Xunit;

namespace HandySteno.Tests;

public sealed class UpdateDownloadTests : IDisposable
{
    private const string Asset = "Sample-1.0.0-build.0002-win-x64-setup.exe";
    private const string ETag = "\"first\"";
    private static readonly BuildVersion Target = new(1, 0, 0, 2);
    private static readonly byte[] Bytes = [1, 2, 3, 4, 5, 6, 7, 8, 9];
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Bytes));
    private readonly string folder = Directory.CreateTempSubdirectory("steno-update-").FullName;
    private string Setup => Path.Combine(folder, "updates", Asset);

    public void Dispose() => Directory.Delete(folder, true);

    private AppInfo App(int build = 1) => new("sample", "owner/sample", "Sample", folder, new(1, 0, 0, build), null);

    private sealed class Fake(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Headers.Referrer);
            return answer(request);
        }
    }

    private sealed class Progress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }

    private UpdateDownload Download(Func<HttpRequestMessage, HttpResponseMessage> answer, long free = long.MaxValue, int build = 1) =>
        new(App(build), new Journal(App(build)), new Fake(request => Task.FromResult(answer(request))), _ => free);

    private static HttpResponseMessage Sums(string? line = null) =>
        new(HttpStatusCode.OK) { Content = new StringContent(line ?? $"{Hash}  {Asset}\n") };

    private static bool IsSums(HttpRequestMessage request) => request.RequestUri!.AbsolutePath.EndsWith("/SHA256SUMS.txt");

    private static HttpResponseMessage Body(byte[] bytes, long length, string tag = ETag, int? from = null, long total = 9)
    {
        var response = new HttpResponseMessage(from == null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            { Content = new ByteArrayContent(bytes) };
        response.Headers.ETag = new(tag);
        response.Content.Headers.ContentLength = length;
        if (from is { } offset) response.Content.Headers.ContentRange = new(offset, total - 1, total);
        return response;
    }

    [Theory]
    [InlineData("https://elsewhere.test/installer")]
    [InlineData("http://release-assets.githubusercontent.com/installer")]
    [InlineData("https://release-assets.githubusercontent.com:8443/installer")]
    [InlineData("https://user@objects.githubusercontent.com/installer")]
    public async Task RefusesUnexpectedRedirects(string address)
    {
        var download = Download(request =>
        {
            Assert.Equal("https://github.com/owner/sample/releases/download/v1.0.0-build.0002/SHA256SUMS.txt", request.RequestUri!.AbsoluteUri);
            return new(HttpStatusCode.Found) { Headers = { Location = new Uri(address) } };
        });
        Assert.Equal("Redirect", (await Assert.ThrowsAsync<UpdateException>(() => download.DownloadAsync(Target))).Kind);
    }

    [Theory]
    [InlineData("release-assets.githubusercontent.com")]
    [InlineData("objects.githubusercontent.com")]
    public async Task UsesOnlyReleaseAddresses(string host)
    {
        var count = 0;
        var download = Download(request =>
        {
            count++;
            var url = request.RequestUri!;
            if (url.Host == host) return Body(Bytes, Bytes.Length);
            Assert.Equal("github.com", url.Host);
            Assert.StartsWith("/owner/sample/releases/download/v1.0.0-build.0002/", url.AbsolutePath);
            return IsSums(request) ? Sums() : new(HttpStatusCode.Found)
                { Headers = { Location = new Uri($"https://{host}/asset?signature=temporary") } };
        });
        Assert.Equal(Target, (await download.DownloadAsync(Target)).Version);
        Assert.Equal(Bytes, File.ReadAllBytes(Setup));
        Assert.Equal(3, count);
    }

    [Theory]
    [InlineData("same")]
    [InlineData("changed")]
    [InlineData("shifted")]
    [InlineData("short-header")]
    [InlineData("ignored")]
    public async Task ResumesOnlyMatchingRanges(string answer)
    {
        var count = 0;
        var download = Download(request =>
        {
            if (IsSums(request)) return Sums();
            switch (++count)
            {
                case 1:
                    Assert.Null(request.Headers.Range);
                    return Body(Bytes[..4], Bytes.Length);
                case 2:
                    Assert.Equal("bytes=4-", request.Headers.Range!.ToString());
                    Assert.Equal(ETag, request.Headers.IfRange!.ToString());
                    return answer switch
                    {
                        "same" => Body(Bytes[4..], 5, from: 4),
                        "changed" => Body([9, 9, 9, 9, 9], 5, "\"second\"", 4),
                        "shifted" => Body(Bytes[3..], 6, from: 3),
                        "short-header" => Body(Bytes[4..], 4, from: 4),
                        _ => Body(Bytes, Bytes.Length),
                    };
                default:
                    Assert.Null(request.Headers.Range);
                    return Body(Bytes, Bytes.Length);
            }
        });
        Assert.Equal("Interrupted", (await Assert.ThrowsAsync<UpdateException>(() => download.DownloadAsync(Target))).Kind);
        Assert.Equal(Bytes[..4], File.ReadAllBytes(Setup + ".part"));
        await download.DownloadAsync(Target);
        Assert.Equal(Bytes, File.ReadAllBytes(Setup));
        Assert.False(File.Exists(Setup + ".part"));
        Assert.Equal(answer is "same" or "ignored" ? 2 : 3, count);
    }

    [Fact]
    public async Task RejectsExtraBytesAndUnreasonableSizes()
    {
        foreach (var size in new[] { Bytes.Length - 1L, (1L << 30) + 1 })
        {
            var download = Download(request => IsSums(request) ? Sums() : Body(Bytes, size));
            Assert.Equal("Size", (await Assert.ThrowsAsync<UpdateException>(() => download.DownloadAsync(Target))).Kind);
            Assert.False(File.Exists(Setup));
            Assert.False(File.Exists(Setup + ".part"));
        }
    }

    [Theory]
    [InlineData(false, "Checksums")]
    [InlineData(true, "ChecksumMismatch")]
    public async Task BadSumsRemoveTheFile(bool found, string kind)
    {
        var file = found ? Asset : "some-other.exe";
        var good = Download(request => IsSums(request) ? Sums() : Body(Bytes, Bytes.Length));
        await good.DownloadAsync(Target);
        var download = Download(request => IsSums(request) ? Sums($"{new string('F', 64)}  {file}\n") : Body(Bytes, Bytes.Length));
        Assert.Equal(kind, (await Assert.ThrowsAsync<UpdateException>(() => download.DownloadAsync(Target))).Kind);
        Assert.False(File.Exists(Setup));
        Assert.False(File.Exists(Setup + ".part"));
    }

    [Fact]
    public async Task CancellationKeepsProgressAndInsufficientSpaceDoesNotCreateInstaller()
    {
        var noSpace = Download(request => IsSums(request) ? Sums() : Body(Bytes, Bytes.Length), free: 8);
        Assert.Equal("DiskSpace", (await Assert.ThrowsAsync<UpdateException>(() => noSpace.DownloadAsync(Target))).Kind);
        Assert.False(File.Exists(Setup + ".part"));
        using var cancel = new CancellationTokenSource();
        var download = Download(request => IsSums(request) ? Sums() : request.Headers.Range == null
            ? Body(Bytes[..4], Bytes.Length) : Body(Bytes[4..], 5, from: 4));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download.DownloadAsync(Target,
            new Progress(progress => { if (progress.Done == 4) cancel.Cancel(); }), cancel.Token));
        Assert.Equal(Bytes[..4], File.ReadAllBytes(Setup + ".part"));
        await download.DownloadAsync(Target);
        Assert.Equal(Bytes, File.ReadAllBytes(Setup));
    }

    [Fact]
    public async Task HandBuildNeverMakesAnAutomaticDownloadRequest()
    {
        var download = Download(_ => throw new InvalidOperationException("unexpected request"), build: 0);
        Assert.Equal("NotRelease", (await Assert.ThrowsAsync<UpdateException>(() => download.DownloadAsync(Target))).Kind);
    }

    [Fact]
    public async Task WorkerRejectsReplacementAndLocksVerifiedFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        var download = Download(request => IsSums(request) ? Sums() : Body(Bytes, Bytes.Length));
        await download.DownloadAsync(Target);
        File.WriteAllBytes(Setup, [9, 8, 7]);
        await CheckWorker("VerifyBeforeLaunch");
        Assert.False(File.Exists(Setup));
        await download.DownloadAsync(Target);
        await CheckWorker("READY", () =>
        {
            Assert.Throws<IOException>(() => File.WriteAllBytes(Setup, [0]));
            Assert.Throws<IOException>(() => File.Move(Setup, Setup + ".replaced"));
        }, arm: true);
        File.Delete(Setup);

        async Task CheckWorker(string expected, Action? check = null, bool arm = false)
        {
            using var source = typeof(UpdateDownload).Assembly.GetManifestResourceStream("AppSupport.update.ps1")!;
            using var reader = new StreamReader(source);
            var code = Convert.ToBase64String(Encoding.Unicode.GetBytes(await reader.ReadToEndAsync()));
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", code })
                start.ArgumentList.Add(arg);
            start.Environment["STENO_UPDATE_FILE"] = Setup;
            start.Environment["STENO_UPDATE_HASH"] = Hash;
            start.Environment["STENO_UPDATE_ROOT"] = folder;
            start.Environment["STENO_UPDATE_PARENT"] = Environment.ProcessId.ToString();
            start.Environment["STENO_UPDATE_PARENT_EXE"] = Environment.ProcessPath!;
            var receipt = Path.Combine(folder, "receipt.txt");
            start.Environment["STENO_UPDATE_RECEIPT"] = receipt;
            start.Environment["STENO_UPDATE_TAG"] = Target.Tag;
            using var process = Process.Start(start)!;
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                var actual = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
                Assert.True(expected == actual, $"Expected {expected}, got {actual ?? await errors}");
                check?.Invoke();
                if (arm)
                {
                    await process.StandardInput.WriteLineAsync("GO");
                    await process.StandardInput.FlushAsync();
                    Assert.Equal("GO", await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
                    Assert.Equal(Target.Tag, File.ReadLines(receipt).First());
                    Assert.Equal(Bytes, File.ReadAllBytes(Setup));
                }
            }
            finally
            {
                process.StandardInput.Close();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            }
            Assert.False(File.Exists(receipt));
        }
    }

    [Theory]
    [InlineData("""{"type":"session","session":{"phase":"live"}}""")]
    [InlineData("""{"type":"session","session":{"phase":"saving"}}""")]
    [InlineData("""{"type":"session","session":{"phase":"done","minutes":{"state":"finishing"}}}""")]
    [InlineData("""{"type":"file_job","file_job":{"state":"running"}}""")]
    public async Task InstallationCannotStartWhileCoreWorks(string message)
    {
        var core = new MinutesTests.Core();
        core.Say(message);
        core.End();
        var client = new CallClient(core);
        await client.RunAsync();
        Assert.True(client.UpdateBusy);
        Assert.False(client.TryBeginUpdate());
    }

    [Fact]
    public async Task CallCanBeginDuringDownloadButBlocksInstallationAfterIt()
    {
        var fetching = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var download = new UpdateDownload(App(), new Journal(App()), new Fake(request =>
            IsSums(request) ? Task.FromResult(Sums()) : fetching.Task), _ => long.MaxValue);
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        var live = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PropertyChanged += (_, _) =>
        {
            if (client.Phase == Phase.Live) live.TrySetResult();
            if (client.Phase == Phase.Done) done.TrySetResult();
        };
        var reading = client.RunAsync();
        var loading = download.DownloadAsync(Target);
        Assert.False(client.UpdateBusy);
        await client.StartAsync("mic", null);
        core.Say("""{"type":"session","session":{"phase":"live"}}""");
        await live.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fetching.SetResult(Body(Bytes, Bytes.Length));
        await loading;
        Assert.False(client.TryBeginUpdate());
        core.Say("""{"type":"session","session":{"phase":"done"}}""");
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(client.TryBeginUpdate());
        await Assert.ThrowsAsync<CoreException>(() => client.StartAsync("mic", null));
        Assert.Single(core.Sent);
        core.End();
        await reading;
    }
}
