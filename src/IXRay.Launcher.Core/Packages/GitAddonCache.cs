using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

internal sealed partial class GitAddonCache(HttpClient http, string dataDirectory)
{
    private const string MinGitVersion = "2.56.1";
    private const string MinGitSha256 = "4a92850b6e917da4fd010669b614b55dccf5b0ec333a534cc4be4700dfefdafd";
    private readonly ManagedFiles files = new(dataDirectory);

    private async Task<string> PrepareMinGitAsync(IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        var root = Path.Combine(dataDirectory, "tools", "mingit-" + MinGitVersion + "-win-x64");
        var executable = Path.Combine(root, "cmd", "git.exe");
        files.RequireOwned(executable);
        Directory.CreateDirectory(Path.GetDirectoryName(root)!);
        await using var lease = await AddonCacheService.AcquireLockAsync(root + ".lock", token);
        if (File.Exists(executable) && !File.GetAttributes(executable).HasFlag(FileAttributes.ReparsePoint)) return executable;

        if (!OperatingSystem.IsWindows() || !Environment.Is64BitOperatingSystem)
            throw L("GitSourcesAreSupportedOnWindowsX64").AsException(message => new IOException(message));
        var archive = root + ".zip";
        var staging = root + ".preparing";
        files.DeleteTree(staging);
        File.Delete(archive);
        try
        {
            progress?.Report(new(L("DownloadingMinGit")));
            var url = $"https://github.com/git-for-windows/git/releases/download/v{MinGitVersion}.windows.1/MinGit-{MinGitVersion}-64-bit.zip";
            await using (var download = await http.GetStreamAsync(url, token))
            await using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                await download.CopyToAsync(output, token);
                output.Position = 0;
                var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(output, token));
                if (checksum != MinGitSha256) throw L("MinGitChecksumMismatch").AsException(message => new IOException(message));
            }
            Directory.CreateDirectory(staging);
            await AddonCacheService.ExtractZipAsync(archive, staging, token);
            if (!File.Exists(Path.Combine(staging, "cmd", "git.exe"))) throw L("MinGitMissingExecutable").AsException(message => new IOException(message));
            token.ThrowIfCancellationRequested();
            files.PublishDirectory(staging, root);
            return executable;
        }
        finally
        {
            files.DeleteTree(staging);
            File.Delete(archive);
        }
    }

    private static async Task<string> RunGitAsync(string executable, string directory, IReadOnlyList<string> arguments,
        CancellationToken token, bool allowNoMatch = false, Func<string, bool>? handleProgress = null, string? input = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            RedirectStandardInput = input is not null,
        };
        if (input is not null) start.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["LC_ALL"] = "C";
        if (handleProgress is not null) start.Environment["GIT_PROGRESS_DELAY"] = "0";
        foreach (var argument in new[] { "-c", "protocol.allow=never", "-c", "protocol.https.allow=always", "-c", "core.longpaths=true" }.Concat(arguments))
            start.ArgumentList.Add(argument);

        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception exception) { throw L("CouldNotStartMinGit").AsException(message => new IOException(message, exception)); }
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = handleProgress is null ? process.StandardError.ReadToEndAsync()
            : ReadGitDiagnosticsAsync(process.StandardError, handleProgress);
        var writeInput = input is null ? Task.CompletedTask : WriteGitInputAsync(process.StandardInput, input, token);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            try { await writeInput; } catch (IOException) { } catch (OperationCanceledException) { }
            throw;
        }

        try { await writeInput; } catch (IOException) when (process.ExitCode != 0) { }
        var result = (await output).Trim();
        var error = (await errors).Trim();
        if (process.ExitCode != 0 && !(allowNoMatch && process.ExitCode == 1))
            throw L("GitError", process.ExitCode, error).AsException(message => new IOException(message));
        return result;
    }

    private static async Task WriteGitInputAsync(StreamWriter stdin, string input, CancellationToken token)
    {
        using (stdin) await stdin.WriteAsync(input.AsMemory(), token);
    }

    private static async Task<string> ReadGitDiagnosticsAsync(StreamReader stderr, Func<string, bool> handleProgress)
    {
        var diagnostics = new StringBuilder();
        while (await stderr.ReadLineAsync() is { } line)
        {
            if (!handleProgress(line) && !string.IsNullOrWhiteSpace(line)) diagnostics.AppendLine(line);
        }
        return diagnostics.ToString();
    }
}
