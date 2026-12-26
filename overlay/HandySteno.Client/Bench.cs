using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HandySteno.Client;

/// <summary>
/// A copy for repeating a failure from a report: HANDY_STENO_DATA is its own data folder, HANDY_STENO_STAND a file with
/// the answers of others and how long they take. See docs/architecture.md, «Повторить сбой по отчёту».
/// </summary>
public static class Bench
{
    /// <summary>Null for the ordinary program.</summary>
    public static string? Folder { get; } =
        Environment.GetEnvironmentVariable("HANDY_STENO_DATA") is { Length: > 0 } named ? Path.GetFullPath(named) : null;

    /// <summary>Added to the name of the lock. Empty for the ordinary program: older versions and the installer know its names.</summary>
    public static string Suffix { get; } = SuffixOf(Folder);

    public static string SuffixOf(string? folder) => folder == null ? ""
        : "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(folder).ToUpperInvariant())))[..8];

    /// <summary>Call before anything asks for a folder. The core takes the same one: it gets the variables of this process.</summary>
    public static void Use()
    {
        if (Folder == null) return;
        Directory.CreateDirectory(Folder);
        Environment.SetEnvironmentVariable("LOCALAPPDATA", Folder);
    }

    /// <summary>What GitHub and Report Hub have to answer. Only a copy with its own data listens to it.</summary>
    internal static (string? Outcome, int Ms, string? Answer)? Stand(string who)
    {
        if (Folder == null || Environment.GetEnvironmentVariable("HANDY_STENO_STAND") is not { Length: > 0 } path) return null;
        return Read(File.ReadAllText(path), who);
    }

    public static (string? Outcome, int Ms, string? Answer)? Read(string stand, string who)
    {
        using var all = JsonDocument.Parse(stand);
        if (!all.RootElement.TryGetProperty(who, out var one)) return null;
        return (one.TryGetProperty("outcome", out var outcome) ? outcome.ToString() : null,
            one.TryGetProperty("ms", out var ms) ? ms.GetInt32() : 0,
            one.TryGetProperty("answer", out var answer) ? answer.GetRawText() : null);
    }
}

/// <summary>Writes down how each request of the program itself has ended and how long the answer took.</summary>
public sealed class Told : DelegatingHandler
{
    private readonly RunLog log;
    private readonly string operation;
    private readonly (string? Outcome, int Ms, string? Answer)? stand;

    public Told(RunLog log, string operation, string who) : this(log, operation, Bench.Stand(who),
        // The same as in the garden: a redirect could carry the request to another address.
        new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15) }) { }

    public Told(RunLog log, string operation, (string? Outcome, int Ms, string? Answer)? stand, HttpMessageHandler inner) : base(inner) =>
        (this.log, this.operation, this.stand) = (log, operation, stand);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
    {
        var began = Stopwatch.GetTimestamp();
        try
        {
            var response = stand is { } invented ? await Invent(invented, request, stop).ConfigureAwait(false) : await base.SendAsync(request, stop).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            if (code is < 300 or >= 400) log.Work(operation, null, $"{code}", RunLog.Since(began), code >= 400);
            return response;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            var kind = error is HttpRequestException { HttpRequestError: not HttpRequestError.Unknown } known ? known.HttpRequestError.ToString()
                : error is OperationCanceledException ? "Timeout" : error.GetType().Name;
            log.Work(operation, null, kind, RunLog.Since(began), failed: true);
            throw;
        }
    }

    private async Task<HttpResponseMessage> Invent((string? Outcome, int Ms, string? Answer) one, HttpRequestMessage request, CancellationToken stop)
    {
        await Task.Delay(one.Ms, stop).ConfigureAwait(false);
        if (one.Outcome == "Timeout") throw new TaskCanceledException();
        if (one.Outcome == null && one.Answer == null) return await base.SendAsync(request, stop).ConfigureAwait(false);
        if (one.Outcome != null && !int.TryParse(one.Outcome, out _)) throw new HttpRequestException(one.Outcome);
        return new HttpResponseMessage(one.Outcome == null ? HttpStatusCode.OK : (HttpStatusCode)int.Parse(one.Outcome))
            { Content = new StringContent(one.Answer ?? "[]"), RequestMessage = request };
    }
}
