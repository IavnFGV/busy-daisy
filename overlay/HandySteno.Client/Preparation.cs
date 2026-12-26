using System.Diagnostics;
using System.Text.Json;

namespace HandySteno.Client;

/// <summary>
/// Downloads and prepares the models with core/setup.py. Can be stopped at any moment: the next start continues.
/// Use it from one thread; <see cref="Changed"/> arrives there too.
/// </summary>
public sealed class Preparation(string root)
{
    private Process? process;
    private bool stopped;

    public event Action? Changed;

    /// <summary>True until the core says otherwise, so nothing flashes on an ordinary start.</summary>
    public bool Ready { get; private set; } = true;
    /// <summary>The model that tells the speakers apart. It is prepared on request.</summary>
    public bool Speakers { get; private set; } = true;
    /// <summary>GigaAM, which writes while Parakeet checks. Missing only where the program was installed before it.</summary>
    public bool Precise { get; private set; } = true;
    public long PreciseSize { get; private set; }
    /// <summary>What is being prepared or was the last time: --models, --speakers or --gigaam.</summary>
    public string Goal { get; private set; } = Main;

    public const string Main = "--models", ForSpeakers = "--speakers", ForPrecise = "--gigaam";

    /// <summary>Bytes to download for a first start.</summary>
    public long Size { get; private set; }

    public bool Busy => process != null;
    public bool Stopping => stopped && Busy;
    public bool Installing { get; set; }
    /// <summary>download, compress, check, tool, convert; null before the first one.</summary>
    public string? Step { get; private set; }
    public long Done { get; private set; }
    public long Total { get; private set; }
    public string? Error { get; private set; }

    public async Task LoadAsync()
    {
        using var asked = ProcessChannel.Python(root, Path.Combine("core", "setup.py"), "--state");
        _ = asked.StandardError.ReadToEndAsync();
        var answer = await asked.StandardOutput.ReadToEndAsync();
        try
        {
            using var state = JsonDocument.Parse(answer);
            Ready = state.RootElement.GetProperty("models").GetBoolean();
            Speakers = state.RootElement.GetProperty("speakers").GetBoolean();
            Size = state.RootElement.GetProperty("size").GetInt64();
            Precise = state.RootElement.GetProperty("gigaam").GetBoolean();
            PreciseSize = state.RootElement.GetProperty("gigaam_size").GetInt64();
        }
        catch (JsonException) { } // The core itself will tell what is wrong with it.
        Changed?.Invoke();
    }

    /// <param name="key">Hugging Face key for the speakers' model. It is used once and is not stored.</param>
    public async Task RunAsync(string goal = Main, string? key = null)
    {
        if (Busy || Installing) return;
        (Step, Done, Total, Error, stopped) = (null, 0, 0, null, false);
        Goal = goal;
        using var running = process = ProcessChannel.Python(root, start => start.Environment["HF_TOKEN"] = key ?? "",
            Path.Combine("core", "setup.py"), goal, "--json");
        running.StandardInput.Close();
        _ = running.StandardError.ReadToEndAsync(); // Technical details of the tools; an unread pipe would stop them.
        Changed?.Invoke();
        var finished = false;
        while (await running.StandardOutput.ReadLineAsync() is { } line)
        {
            using var message = JsonDocument.Parse(line);
            var data = message.RootElement;
            if (data.TryGetProperty("ok", out var ok))
                (finished, Error) = (true, ok.GetBoolean() ? null : data.GetProperty("error").GetString());
            else
                (Step, Done, Total) = (data.GetProperty("step").GetString(), data.GetProperty("done").GetInt64(), data.GetProperty("total").GetInt64());
            Changed?.Invoke();
        }
        await running.WaitForExitAsync();
        process = null;
        if (!finished && !stopped) Error = Speech.Text("setup.the-preparation-stopped-unexpectedly-try");
        await LoadAsync();
    }

    public void Stop()
    {
        if (process == null) return;
        stopped = true;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { } // It has just finished.
    }
}
