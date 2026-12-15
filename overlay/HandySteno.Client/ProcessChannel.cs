using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AppSupport;

namespace HandySteno.Client;

/// <summary>Runs the Python core. Closing its input makes it save the call and exit.</summary>
public sealed class ProcessChannel : ICoreChannel
{
    private const int KeptErrorLines = 300;
    private readonly Process process;
    private readonly string root;
    private readonly Queue<string> errors = [];

    private ProcessChannel(Process process, string root)
    {
        (this.process, this.root) = (process, root);
        process.ErrorDataReceived += (_, e) => // An unread pipe would stop the core.
        {
            if (e.Data == null) return;
            lock (errors)
            {
                errors.Enqueue(e.Data);
                if (errors.Count > KeptErrorLines) errors.Dequeue();
            }
        };
        process.BeginErrorReadLine();
    }

    public static ProcessChannel Start(string root, params string[] arguments)
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "settings.json")));
        var python = Path.GetFullPath(settings.RootElement.GetProperty("python").GetString()!, root);
        if (!File.Exists(python))
            throw new FileNotFoundException($"Ещё не скачаны библиотеки и модели. Запустите {Path.Combine(root, "setup.cmd")}");
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo(python)
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
        };
        foreach (var argument in new[] { "-B", Path.Combine("core", "main.py"), "--core" }.Concat(arguments))
            start.ArgumentList.Add(argument);
        var process = Process.Start(start)!;
        return new ProcessChannel(process, root);
    }

    /// <summary>The nearest folder above the program that holds the core.</summary>
    public static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "core", "main.py")))
                return folder.FullName;
        throw new FileNotFoundException("Рядом с программой нет папки core. Переустановите программу.");
    }

    public async IAsyncEnumerable<string> ReadAsync()
    {
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            yield return line;
    }

    public async Task SendAsync(string line)
    {
        await process.StandardInput.WriteAsync(line + "\n").ConfigureAwait(false);
        await process.StandardInput.FlushAsync().ConfigureAwait(false);
    }

    public async Task<EventError?> FailureAsync()
    {
        await process.WaitForExitAsync().ConfigureAwait(false); // Also waits for the end of the error output.
        if (process.ExitCode == 0) return null;
        lock (errors)
            return PythonError.Find(errors, root, "handy-steno") ?? new EventError("CoreExit", $"exit code {process.ExitCode}", null);
    }

    public async ValueTask DisposeAsync()
    {
        try { process.StandardInput.Close(); }
        catch (IOException) { } // The core has already exited.
        await process.WaitForExitAsync().ConfigureAwait(false);
    }
}
