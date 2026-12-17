using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MonitorApplet;

public sealed class GhException(string message) : Exception(message);

/// <summary>Runs the GitHub CLI, so the widget reuses the user's existing `gh auth login`.</summary>
public static class Gh
{
    public static async Task<string> RunAsync(params string[] args)
    {
        var psi = new ProcessStartInfo("gh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Process p;
        try
        {
            p = Process.Start(psi) ?? throw new GhException("couldn't start gh");
        }
        catch (Win32Exception)
        {
            throw new GhException("gh not found; install GitHub CLI and run gh auth login");
        }

        using (p)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var stdout = p.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = p.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                throw new GhException("gh timed out");
            }
            var o = await stdout;
            var e = await stderr;
            if (p.ExitCode != 0)
            {
                var line = e.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                throw new GhException(line ?? $"gh exited with {p.ExitCode}");
            }
            return o;
        }
    }

    public static async Task<JsonDocument> JsonAsync(params string[] args) => JsonDocument.Parse(await RunAsync(args));
}
