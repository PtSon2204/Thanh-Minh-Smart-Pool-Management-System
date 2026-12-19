using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace SmartPool.Infrastructure.SafetyMonitoring;

// One renderer process is shared by publication lanes; a failed process is replaced.
internal sealed class SnapshotRenderer(MonitoringFiles files, IOptions<MonitoringOptions> options) : IDisposable
{
    private readonly SemaphoreSlim renderGate = new(1, 1);
    private Process? process;

    public async Task RenderAsync(Guid id, CancellationToken ct)
    {
        await renderGate.WaitAsync(ct);
        try
        {
            if (process == null || process.HasExited) StartRenderer();
            var args = new[] { files.PathFor($"{id:N}-source.jpg"), files.PathFor($"{id:N}-boxes.json"),
                files.PathFor($"{id:N}.jpg"), options.Value.FontPath };
            await process!.StandardInput.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(args).AsMemory(), ct);
            await process.StandardInput.FlushAsync(ct);
            var line = await process.StandardOutput.ReadLineAsync(ct);
            if (line != "{\"ok\":true}" || !File.Exists(files.PathFor($"{id:N}.jpg")))
                throw new IOException("Snapshot rendering failed.");
        }
        catch
        {
            StopRenderer();
            throw;
        }
        finally { renderGate.Release(); }
    }

    private void StartRenderer()
    {
        StopRenderer();
        var start = new ProcessStartInfo(options.Value.PythonPath)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(options.Value.WorkerPath)!, "snapshot.py"));
        start.ArgumentList.Add("--serve");
        process = Process.Start(start) ?? throw new IOException("Snapshot process unavailable.");
        // Drain stderr without retaining frames/paths or blocking the process pipe.
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
    }

    private void StopRenderer()
    {
        if (process == null) return;
        try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
        process.Dispose();
        process = null;
    }

    public void Dispose() => StopRenderer();
}
