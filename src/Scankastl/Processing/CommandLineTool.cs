using System.Diagnostics;

namespace Scankastl.Processing;

public sealed class ToolException(string message, Exception? inner = null) : Exception(message, inner);

internal static class CommandLineTool
{
    /// <summary>Runs a program with separate arguments, never through a shell, and returns its exit code.</summary>
    public static async Task RunAsync(string program, IEnumerable<string> arguments, TimeSpan limit, CancellationToken ct,
        params int[] otherGoodExitCodes)
    {
        var start = new ProcessStartInfo(program, arguments) { RedirectStandardError = true, RedirectStandardOutput = true };
        // Pages are processed in parallel already. More threads per page would only compete for the same cores.
        start.Environment["OMP_THREAD_LIMIT"] = "1";

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new ToolException($"{program} could not be started. Is it installed?", e);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await output;
            if (process.ExitCode != 0 && !otherGoodExitCodes.Contains(process.ExitCode))
                throw new ToolException($"{program} failed with exit code {process.ExitCode}: {(await errors).Trim()}");
        }
        catch (OperationCanceledException e)
        {
            process.Kill(entireProcessTree: true);
            ct.ThrowIfCancellationRequested();
            throw new ToolException($"{program} took longer than {limit.TotalSeconds:0} seconds.", e);
        }
    }
}
