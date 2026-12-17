using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace AppSupport;

[SupportedOSPlatform("windows")]
public sealed class UpdateInstall(AppInfo app, Journal journal, string root, bool demo)
{
    private readonly string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    private string Exe => Path.Combine(root, "app", "HandySteno.exe");
    private string Receipt
    {
        get
        {
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
            return Path.Combine(app.DataFolder, "updates", $"result-{id}.txt");
        }
    }

    public bool CanInstall
    {
        get
        {
            if (!app.Version.Released || !string.Equals(Environment.ProcessPath, Exe, StringComparison.OrdinalIgnoreCase))
                return false;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0B7A52-3C1D-4B0E-9B57-5A0C6C1E7D41}_is1");
                return key?.GetValue("InstallLocation") is string location &&
                    string.Equals(Path.TrimEndingDirectorySeparator(location), root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return false;
            }
        }
    }

    public async Task<Process> PrepareAsync(VerifiedUpdate update)
    {
        try
        {
            if (!CanInstall) throw Failure("NotInstalled");
            CheckOtherCopies();
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                WorkingDirectory = Path.GetDirectoryName(update.File)!,
            };
            foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                         "-File", Path.Combine(root, "installer", "update.ps1") })
                start.ArgumentList.Add(arg);
            start.Environment["STENO_UPDATE_FILE"] = update.File;
            start.Environment["STENO_UPDATE_HASH"] = update.Sha256;
            start.Environment["STENO_UPDATE_ROOT"] = root;
            start.Environment["STENO_UPDATE_PARENT"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            start.Environment["STENO_UPDATE_PARENT_EXE"] = Exe;
            start.Environment["STENO_UPDATE_RECEIPT"] = Receipt;
            start.Environment["STENO_UPDATE_TAG"] = update.Version.Tag;
            start.Environment["STENO_UPDATE_DEMO"] = demo ? "1" : "0";
            var process = Process.Start(start) ?? throw Failure("Worker");
            try
            {
                var reply = await Reply(process);
                if (reply != "READY") throw Failure(reply);
                Log("update_verify", null);
                return process;
            }
            catch
            {
                try { process.StandardInput.Close(); }
                catch (IOException) { }
                process.Dispose();
                throw;
            }
        }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException or TimeoutException)
        {
            var failure = error as UpdateException ?? Failure("Worker");
            Log(failure.Kind == "VerifyBeforeLaunch" ? "update_verify" : "update_install", failure.Kind);
            throw failure;
        }
    }

    public async Task ArmAsync(Process prepared)
    {
        try
        {
            await prepared.StandardInput.WriteLineAsync("GO");
            await prepared.StandardInput.FlushAsync();
            var reply = await Reply(prepared);
            if (reply != "GO") throw Failure(reply);
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            var failure = error as UpdateException ?? Failure("Worker");
            Log("update_install", failure.Kind);
            throw failure;
        }
    }

    public void Commit(Process prepared)
    {
        try
        {
            CheckOtherCopies();
            prepared.StandardInput.WriteLine("EXIT");
            prepared.StandardInput.Flush();
        }
        catch (Exception error) when (error is IOException or Win32Exception)
        {
            var failure = error as UpdateException ?? Failure("Worker");
            Log("update_install", failure.Kind);
            throw failure;
        }
    }

    private void CheckOtherCopies()
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe));
        try
        {
            foreach (var process in processes)
            {
                if (process.Id == Environment.ProcessId) continue;
                string? path;
                try { path = process.MainModule?.FileName; }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { continue; }
                if (string.Equals(path, Exe, StringComparison.OrdinalIgnoreCase)) throw Failure("OtherCopy");
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public (BuildVersion Version, string? Error)? TakeResult(bool relaunched)
    {
        try
        {
            var receipt = Receipt;
            if (!File.Exists(receipt)) return null;
            var fields = File.ReadAllLines(receipt);
            if (fields is not [var tag, var state, var pid] || BuildVersion.Parse(tag) is not { } target) return null;
            if (state == "Pending" && !relaunched && int.TryParse(pid, out var worker) && WorkerRunning(worker)) return null;
            var result = state == "Pending" && target == app.Version ? null : Failure(state);
            var claimed = receipt + "." + Environment.ProcessId;
            File.Move(receipt, claimed, overwrite: true);
            File.Delete(claimed);
            Log("update_install", result?.Kind);
            return (target, result?.Message);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool WorkerRunning(int id)
    {
        try { using var worker = Process.GetProcessById(id); return worker.ProcessName == "powershell" && !worker.HasExited; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    private static async Task<string?> Reply(Process process) =>
        await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));

    private void Log(string operation, string? error) => journal.Add(new JournalEvent(Guid.NewGuid().ToString(),
        error == null ? "succeeded" : "failed", operation, error == null ? null : new EventError(error, null, null)));

    private static UpdateException Failure(string? kind) => kind switch
    {
        "OtherCopy" => new(kind, "Из этой папки работает ещё одна копия Стенографа. Закройте её и попробуйте снова."),
        "VerifyBeforeLaunch" => new(kind, "Установщик изменился после скачивания или его нельзя прочитать. Скачайте его ещё раз."),
        "Launch" => new(kind, "Windows не запустила установщик. Можно скачать его в браузере."),
        "NotInstalled" => new(kind, "Эту копию можно обновить вручную."),
        "WindowExit" => new(kind, "Стенограф не успел закрыться. Попробуйте обновиться вручную."),
        "Install" => new(kind, "Установщик не завершил обновление. Скачайте и запустите его вручную."),
        _ => new("Worker", "Не удалось запустить обновление. Можно скачать установщик в браузере."),
    };
}
