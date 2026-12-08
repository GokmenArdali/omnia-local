using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Omnia.Jobs;

namespace Omnia.Tools;

public sealed record ProcessResult(int ExitCode, string OutputTail)
{
    /// <summary>Çıkış kodu 0 değilse anlaşılır bir hata fırlatır; teknik detay son çıktı satırlarıdır.</summary>
    public ProcessResult EnsureSuccess(string toolName)
    {
        if (ExitCode != 0)
            throw new JobFailedException($"{toolName} işlemi başarısız oldu (kod {ExitCode}).", OutputTail);
        return this;
    }
}

/// <summary>
/// Harici araçları çalıştırır. Argümanlar her zaman ArgumentList ile verilir, shell kullanılmaz.
/// İptal veya zaman aşımında süreç ağacıyla birlikte öldürülür.
/// </summary>
public static class ProcessRunner
{
    const int TailLines = 40;

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null,
        Action<string>? onOutput = null,
        Action<string>? onError = null,
        string? workingDirectory = null,
        Encoding? encoding = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding ?? Encoding.UTF8,
            StandardErrorEncoding = encoding ?? Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? "",
        };
        foreach (var argument in arguments)
            psi.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = psi };
        var tail = new Queue<string>();
        void Remember(string line)
        {
            lock (tail)
            {
                tail.Enqueue(line);
                if (tail.Count > TailLines) tail.Dequeue();
            }
        }
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            Remember(e.Data);
            onOutput?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            Remember(e.Data);
            onError?.Invoke(e.Data);
        };

        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new JobFailedException($"{Path.GetFileName(fileName)} çalıştırılamadı.", ex.Message);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = new CancellationTokenSource(timeout ?? Timeout.InfiniteTimeSpan);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            if (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                throw new JobFailedException(
                    $"{Path.GetFileName(fileName)} zaman aşımına uğradı ({timeout?.TotalMinutes:0} dk).", Tail());
            throw;
        }
        return new ProcessResult(process.ExitCode, Tail());

        string Tail()
        {
            lock (tail) return string.Join('\n', tail);
        }
    }

    static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(3000);
        }
        catch (InvalidOperationException) { } // zaten kapanmış
        catch (Win32Exception) { }
    }
}
