using System.Diagnostics;
using System.Text;
using Autofix.Application;

namespace Autofix.Infrastructure;

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(
        ProcessRequest request,
        Func<string, bool>? onStdout = null,
        Func<string, bool>? onStderr = null,
        CancellationToken cancellationToken = default)
    {
        var (fileName, arguments) = ResolveExecutable(request.FileName, request.Arguments);
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = request.WorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        if (request.Environment is not null)
        {
            foreach (var pair in request.Environment)
            {
                psi.Environment[pair.Key] = pair.Value;
            }
        }

        using var process = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            stdout.AppendLine(e.Data);
            onStdout?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            stderr.AppendLine(e.Data);
            onStderr?.Invoke(e.Data);
        };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{fileName}'.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var timedOut = false;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (request.Timeout.HasValue)
        {
            timeoutCts.CancelAfter(request.Timeout.Value);
        }

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = !cancellationToken.IsCancellationRequested;
            try
            {
                process.Kill(entireProcessTree: request.KillTree);
            }
            catch (InvalidOperationException)
            {
                // Process already exited.
            }

            try
            {
                await process.WaitForExitAsync(CancellationToken.None);
            }
            catch
            {
                // Ignore.
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
        }

        return new ProcessResult(
            process.HasExited ? process.ExitCode : -1,
            stdout.ToString(),
            stderr.ToString(),
            timedOut);
    }

    private static (string FileName, IReadOnlyList<string> Arguments) ResolveExecutable(
        string fileName,
        IReadOnlyList<string> arguments)
    {
        if (fileName is "cmd.exe" or "powershell.exe" or "pwsh" or "/bin/bash" or "/bin/sh")
        {
            return (fileName, arguments);
        }

        var resolved = File.Exists(fileName) ? fileName : FindOnPath(fileName);
        if (resolved is null)
        {
            return (fileName, arguments);
        }

        var extension = Path.GetExtension(resolved).ToLowerInvariant();
        if (extension == ".ps1")
        {
            var shell = OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh";
            var psArgs = new List<string> { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", resolved };
            psArgs.AddRange(arguments);
            return (shell, psArgs);
        }

        if (extension is ".cmd" or ".bat")
        {
            var quoted = Quote(resolved) + " " + string.Join(" ", arguments.Select(Quote));
            return ("cmd.exe", new[] { "/d", "/s", "/c", quoted });
        }

        if (extension is ".sh")
        {
            var shArgs = new List<string> { resolved };
            shArgs.AddRange(arguments);
            return ("/bin/bash", shArgs);
        }

        return (resolved, arguments);
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var separator = OperatingSystem.IsWindows() ? ';' : ':';
        var extensions = OperatingSystem.IsWindows()
            ? new[] { string.Empty, ".exe", ".cmd", ".bat", ".ps1" }
            : new[] { string.Empty, ".sh" };

        foreach (var directory in path.Split(separator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory.Trim(), fileName + extension);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static string Quote(string value)
    {
        if (value.Length == 0)
        {
            return "\"\"";
        }

        return "\"" + value.Replace("\"", "\\\"") + "\"";
    }
}
