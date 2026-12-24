using BusyGarden.Support;

namespace HandySteno.Client;

/// <summary>
/// Carries JSON lines to the core and back. The core runs as a local process today;
/// a remote one needs another implementation of this interface and nothing else here.
/// </summary>
public interface ICoreChannel : IAsyncDisposable
{
    /// <summary>Messages from the core. Ends when the core is gone.</summary>
    IAsyncEnumerable<string> ReadAsync();

    Task SendAsync(string line);

    /// <summary>Waits until the core is gone and tells why, or null after a normal exit. Never contains call data.</summary>
    Task<EventError?> FailureAsync();
}
