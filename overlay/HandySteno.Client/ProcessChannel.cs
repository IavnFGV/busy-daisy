using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BusyGarden.Support;

namespace HandySteno.Client;

/// <summary>Runs the Python core. Closing its input makes it save the call and exit.</summary>
public sealed class ProcessChannel : ICoreChannel
{
    private const int KeptErrorLines = 300;
    private readonly Process process;
    private readonly string root;
    private readonly Queue<string> errors = [];
    private readonly SemaphoreSlim input = new(1, 1);
    private volatile bool closed;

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

    public static ProcessChannel Start(string root, params string[] arguments) =>
        new(Python(root, [Path.Combine("core", "main.py"), "--core", .. arguments]), root);

    internal static Process Python(string root, params string[] arguments) => Python(root, _ => { }, arguments);

    /// <summary>Runs the program's own Python without a window.</summary>
    internal static Process Python(string root, Action<ProcessStartInfo> adjust, params string[] arguments)
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "settings.json")));
        var python = Path.GetFullPath(settings.RootElement.GetProperty("python").GetString()!, root);
        if (!File.Exists(python))
            throw new FileNotFoundException(File.Exists(Path.Combine(root, "setup.cmd"))
                ? Speech.Of($"Нет библиотек. Запустите {Path.Combine(root, "setup.cmd")}", $"The libraries are missing. Run {Path.Combine(root, "setup.cmd")}") : Speech.Of("Не хватает файлов программы. Установите её заново.", "Some program files are missing. Install the program again."));
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo(python)
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
        };
        start.Environment["PYTHONUTF8"] = "1";
        start.Environment["HANDY_STENO_LANG"] = Speech.Russian ? "ru" : "en";
        foreach (var argument in arguments.Prepend("-B"))
            start.ArgumentList.Add(argument);
        adjust(start);
        return Process.Start(start)!;
    }

    /// <summary>The nearest folder above the program that holds the core.</summary>
    public static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "core", "main.py")))
                return folder.FullName;
        throw new FileNotFoundException(Speech.Of("Рядом с программой нет папки core. Переустановите программу.", "There is no core folder next to the program. Reinstall the program."));
    }

    public async IAsyncEnumerable<string> ReadAsync()
    {
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            yield return line;
    }

    public async Task SendAsync(string line)
    {
        await input.WaitAsync().ConfigureAwait(false);
        try
        {
            if (closed) throw new IOException("The core is being closed.");
            await process.StandardInput.WriteAsync(line + "\n").ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        finally { input.Release(); }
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
        closed = true;
        await input.WaitAsync().ConfigureAwait(false); // A stream in the middle of a write cannot be closed.
        try { process.StandardInput.Close(); }
        catch (IOException) { } // The core has already exited.
        finally { input.Release(); }
        await process.WaitForExitAsync().ConfigureAwait(false);
    }
}
