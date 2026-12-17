using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppSupport;

public readonly record struct DownloadProgress(long Done, long? Total, bool Checking = false);

public sealed class UpdateException(string kind, string message) : IOException(message)
{
    public string Kind { get; } = kind;
}

public sealed class VerifiedUpdate
{
    internal VerifiedUpdate(BuildVersion version, string file, string sha256) =>
        (Version, File, Sha256) = (version, file, sha256);

    public BuildVersion Version { get; }
    internal string File { get; }
    internal string Sha256 { get; }
}

public sealed class UpdateDownload(AppInfo app, Journal journal, HttpMessageHandler? handler = null,
    Func<string, long>? freeSpace = null)
{
    private const long Limit = 1L << 30;
    private const int SumLimit = 64 * 1024;
    private readonly string folder = Path.Combine(app.DataFolder, "updates");
    private readonly HttpClient http = Support.Http(app, handler, TimeSpan.FromSeconds(30));
    private sealed record Partial(string Hash, string ETag, long? Total);

    public async Task<VerifiedUpdate> DownloadAsync(BuildVersion version, IProgress<DownloadProgress>? progress = null,
        CancellationToken cancel = default)
    {
        if (!app.Version.Released || BuildVersion.Parse(version.Tag) != version || version.CompareTo(app.Version) <= 0)
            throw new UpdateException("NotRelease", "Этот выпуск можно установить вручную.");
        var file = UpdateChecker.FileName(app, version);
        var target = Path.Combine(folder, file);
        var part = target + ".part";
        var info = part + ".json";
        var operation = "update_download";
        try
        {
            Directory.CreateDirectory(folder);
            using var turn = File.Open(Path.Combine(folder, "download.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            Clean(file);
            operation = "update_verify";
            string hash;
            try { hash = await GetHash(version, file, cancel).ConfigureAwait(false); }
            catch (UpdateException error) when (error.Kind == "Checksums")
            {
                RemoveFiles();
                throw;
            }
            if (!File.Exists(target))
            {
                operation = "update_download";
                var previous = ReadPartial(info);
                var offset = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (previous?.Hash != hash || offset > Limit || offset > previous.Total)
                    offset = 0;
                await Receive(version, file, part, info, hash, offset, previous, progress, cancel).ConfigureAwait(false);
                Log(operation, "succeeded");
            }
            operation = "update_verify";
            var candidate = File.Exists(target) ? target : part;
            try
            {
                using var input = File.Open(candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
                progress?.Report(new(input.Length, input.Length, Checking: true));
                if (input.Length is <= 0 or > Limit || Convert.ToHexString(await SHA256.HashDataAsync(input, cancel).ConfigureAwait(false)) != hash)
                    throw new UpdateException("ChecksumMismatch", "Проверка установщика не прошла. Скачайте его ещё раз.");
            }
            catch (UpdateException)
            {
                RemoveFiles();
                throw;
            }
            if (candidate == part) File.Move(part, target);
            File.Delete(info);
            Log(operation, "succeeded");
            return new VerifiedUpdate(version, target, hash);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Log(operation, "cancelled");
            throw;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException)
        {
            var failure = error as UpdateException ?? (error is HttpRequestException or HttpIOException or OperationCanceledException
                ? Interrupted() : new UpdateException(error.GetType().Name, "Не удалось сохранить установщик. Проверьте место на диске и попробуйте ещё раз."));
            Log(operation, "failed", failure.Kind);
            throw failure;
        }

        void RemoveFiles()
        {
            File.Delete(target);
            File.Delete(part);
            File.Delete(info);
        }
    }

    private async Task Receive(BuildVersion version, string file, string part, string info, string hash, long offset,
        Partial? previous, IProgress<DownloadProgress>? progress, CancellationToken cancel)
    {
        if (offset > 0 && previous?.Total == offset) return; // A cancelled verification can be repeated locally.
        using var first = await Get(version, file, offset, previous?.ETag, cancel).ConfigureAwait(false);
        if (offset > 0 && first.StatusCode != HttpStatusCode.OK && ResumeTotal(first, offset, previous!) is not { })
        {
            first.Dispose();
            File.Delete(info);
            File.Delete(part);
            using var fresh = await Get(version, file, 0, null, cancel).ConfigureAwait(false);
            await Save(fresh, 0).ConfigureAwait(false);
        }
        else await Save(first, first.StatusCode == HttpStatusCode.OK ? 0 : offset).ConfigureAwait(false);

        async Task Save(HttpResponseMessage response, long start)
        {
            if (start == 0 && response.StatusCode != HttpStatusCode.OK)
                throw Interrupted();
            if (start == 0 && response.Content.Headers.ContentRange != null)
                throw new UpdateException("Size", "Сервер прислал неверный диапазон установщика.");
            if (response.Content.Headers.ContentEncoding.Count > 0)
                throw new UpdateException("Encoding", "Сервер прислал установщик в неожиданном формате.");
            var total = start == 0 ? response.Content.Headers.ContentLength : ResumeTotal(response, start, previous!);
            if (total is <= 0 or > Limit)
                throw new UpdateException("Size", "Сервер указал неверный размер установщика.");
            if (start == 0)
            {
                File.Delete(info);
                File.Delete(part);
            }
            var space = (freeSpace ?? AvailableSpace)(folder);
            if (space < (total.GetValueOrDefault(1) - start))
                throw NoSpace();
            var etag = response.Headers.ETag;
            try
            {
                await using var output = new FileStream(part, start == 0 ? FileMode.Create : FileMode.Append,
                    FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
                File.Delete(info);
                if (etag is { IsWeak: false } && etag.Tag != "*")
                    File.WriteAllText(info, JsonSerializer.Serialize(new Partial(hash, etag.ToString(), total)));
                await using var input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
                var buffer = new byte[64 * 1024];
                var done = start;
                progress?.Report(new(done, total));
                var reported = Stopwatch.GetTimestamp();
                while (true)
                {
                    var read = await Read(input, buffer, cancel).ConfigureAwait(false);
                    if (read == 0) break;
                    if (done + read > (total ?? Limit))
                        throw new UpdateException("Size", "Сервер прислал лишние данные. Скачайте установщик ещё раз.");
                    if (done + read - start > space) throw NoSpace();
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                    done += read;
                    if (done - read == start || Stopwatch.GetElapsedTime(reported).TotalMilliseconds >= 80 || done == total)
                    {
                        progress?.Report(new(done, total));
                        reported = Stopwatch.GetTimestamp();
                    }
                }
                if (done == 0 || total is { } length && done != length) throw Interrupted();
            }
            catch (UpdateException error) when (error.Kind == "Size")
            {
                File.Delete(info);
                File.Delete(part);
                throw;
            }
        }
    }

    private static long? ResumeTotal(HttpResponseMessage response, long offset, Partial previous)
    {
        var range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || response.Headers.ETag is not { IsWeak: false } etag ||
            etag.ToString() != previous.ETag || range is not { From: { } from, To: { } end, Length: { } length } ||
            !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
            from != offset || end != length - 1 || length <= offset || length > Limit ||
            previous.Total is { } total && total != length ||
            response.Content.Headers.ContentLength is { } size && size != length - offset)
            return null;
        return length;
    }

    private async Task<string> GetHash(BuildVersion version, string file, CancellationToken cancel)
    {
        using var response = await Get(version, "SHA256SUMS.txt", 0, null, cancel).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > SumLimit ||
            response.Content.Headers.ContentEncoding.Count > 0)
            throw BadSums();
        await using var input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var answer = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await Read(input, buffer, cancel).ConfigureAwait(false)) > 0)
        {
            if (answer.Length + read > SumLimit) throw BadSums();
            answer.Write(buffer, 0, read);
        }
        if (response.Content.Headers.ContentLength is { } declared && answer.Length != declared) throw BadSums();
        var pattern = @"\A([0-9a-fA-F]{64}) [ *]" + Regex.Escape(file) + @"\z";
        var lines = Encoding.UTF8.GetString(answer.ToArray()).TrimStart('\uFEFF').Split('\n')
            .Select(line => Regex.Match(line.TrimEnd('\r'), pattern)).Where(line => line.Success).Take(2).ToArray();
        return lines.Length == 1 ? lines[0].Groups[1].Value.ToUpperInvariant() : throw BadSums();
    }

    private async Task<HttpResponseMessage> Get(BuildVersion version, string asset, long offset, string? etag,
        CancellationToken cancel)
    {
        var url = new Uri($"https://github.com/{app.Repo}/releases/download/{version.Tag}/{asset}");
        for (var hop = 0; hop <= 5; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (offset > 0)
            {
                request.Headers.Range = new RangeHeaderValue(offset, null);
                request.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(etag!));
            }
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                var next = response.Headers.Location;
                if (next is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "" } ||
                    next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    break;
                url = next;
            }
        }
        throw new UpdateException("Redirect", "GitHub перенаправил скачивание на неожиданный адрес.");
    }

    private static async Task<int> Read(Stream input, byte[] buffer, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false); }
        catch (IOException) { throw Interrupted(); }
    }

    private static Partial? ReadPartial(string file)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 4096) return null;
            var saved = JsonSerializer.Deserialize<Partial>(File.ReadAllText(file));
            return saved != null && EntityTagHeaderValue.TryParse(saved.ETag, out var tag) && !tag.IsWeak && tag.Tag != "*" ? saved : null;
        }
        catch (JsonException) { return null; }
    }

    private void Clean(string keep)
    {
        var pattern = @"\A" + Regex.Escape(app.Asset) + @"-[0-9.]+-build\.[0-9]+-win-x64-setup\.exe(?:\.part(?:\.json)?)?\z";
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(path);
            if ((name == keep || name == keep + ".part" || name == keep + ".part.json") &&
                File.GetLastWriteTimeUtc(path) >= DateTime.UtcNow.AddDays(-14)) continue;
            if (!Regex.IsMatch(name, pattern, RegexOptions.CultureInvariant)) continue;
            try { File.Delete(path); }
            catch (IOException) { } // Another copy may hold the verified installer open.
        }
    }

    private static long AvailableSpace(string folder) => new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;
    private static UpdateException NoSpace() => new("DiskSpace", "На диске не хватает места для установщика.");
    private static UpdateException BadSums() => new("Checksums", "В выпуске нет контрольной суммы для этого установщика.");
    private static UpdateException Interrupted() => new("Interrupted", "Скачивание прервалось. Нажмите «Продолжить».");
    private void Log(string operation, string status, string? kind = null) =>
        journal.Add(new JournalEvent(Guid.NewGuid().ToString(), status, operation, kind == null ? null : new EventError(kind, null, null)));
}
