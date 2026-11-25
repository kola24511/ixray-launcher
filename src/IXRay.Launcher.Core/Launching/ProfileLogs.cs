using System.Text;
using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed record ProfileLogFile(string Name, string FullPath, long SizeBytes, DateTime ModifiedLocal)
{
    public bool IsText => ProfileLogs.IsTextLog(Name);
}

public enum LogSeverity { Info, Warning, Error }

public sealed record ProfileLogLine(int Number, LogSeverity Severity, string Text);

public sealed record ProfileLogDocument(IReadOnlyList<ProfileLogLine> Lines, int TotalLines, long SizeBytes);

public sealed partial class ProfileLogs(string dataDirectory)
{
    private static readonly string[] TextExtensions = [".log", ".txt"];
    private static readonly string[] DumpExtensions = [".dmp", ".mdmp"];
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private readonly ProfileEnvironmentService environments = new(dataDirectory);

    private string[] GetLocations(GameProfile profile)
    {
        var userdata = Path.Combine(environments.GetProfileDirectory(profile), "userdata");
        return [Path.Combine(userdata, "logs"), userdata];
    }

    public string? GetLogsFolder(GameProfile profile)
    {
        var locations = GetLocations(profile);
        if (Directory.Exists(locations[0])) return locations[0];
        var userdata = locations[1];
        try
        {
            return Directory.Exists(userdata) && Directory.EnumerateFiles(userdata).Any(IsLogFile) ? userdata : null;
        }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static bool IsTextLog(string path)
        => TextExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static bool IsLogFile(string path)
        => IsTextLog(path) || DumpExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ProfileLogFile> List(GameProfile profile)
    {
        var result = new List<ProfileLogFile>();
        foreach (var directory in GetLocations(profile))
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
                {
                    if (!IsLogFile(file.Name)) continue;
                    try { result.Add(new(file.Name, file.FullName, file.Length, file.LastWriteTime)); }
                    catch (FileNotFoundException) { } // The engine can rotate a log during enumeration.
                }
            }
            catch (DirectoryNotFoundException) { }
        }

        return result.OrderByDescending(file => file.ModifiedLocal)
            .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public void Delete(GameProfile profile, ProfileLogFile log)
    {
        var target = new FileInfo(log.FullPath);
        if (!IsLogFile(target.Name)
            || !GetLocations(profile).Any(location
                => string.Equals(Path.GetFullPath(location), target.DirectoryName, StringComparison.OrdinalIgnoreCase)))
            throw L("LogFileOutsideProfile").AsException(message => new IOException(message));

        new ManagedFiles(dataDirectory).RequireOwned(target.FullName);
        if (target.Length != log.SizeBytes || target.LastWriteTime != log.ModifiedLocal)
            throw L("LogFileChanged").AsException(message => new IOException(message));

        target.Delete();
    }

    public static ProfileLogDocument Read(string path, int maxLines = 10_000, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLines);
        try { return Read(path, StrictUtf8, maxLines, cancellationToken); }
        catch (DecoderFallbackException)
        {
            return Read(path, CodePagesEncodingProvider.Instance.GetEncoding(1251)!, maxLines, cancellationToken);
        }
    }

    private static ProfileLogDocument Read(string path, Encoding encoding, int maxLines, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
        var size = stream.Length;
        var tail = new Queue<string>();
        var count = 0;
        while (reader.ReadLine() is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tail.Count == maxLines) tail.Dequeue();
            tail.Enqueue(line);
            count++;
        }

        var start = count - tail.Count + 1;
        var lines = tail.Select((text, index) => new ProfileLogLine(start + index, DetectSeverity(text), text)).ToArray();
        return new(lines, count, size);
    }

    private static LogSeverity DetectSeverity(string line)
    {
        var text = TimePrefix().Replace(line, "").TrimStart();
        if (text.StartsWith("! ", StringComparison.Ordinal) || text.StartsWith("!!", StringComparison.Ordinal) || ErrorWords().IsMatch(text))
            return LogSeverity.Error;
        if (text.StartsWith("~ ", StringComparison.Ordinal) || text.StartsWith('#') || WarningWords().IsMatch(text))
            return LogSeverity.Warning;
        return LogSeverity.Info;
    }

    [GeneratedRegex(@"^\s*\[?\d{1,2}:\d{2}:\d{2}(?:[.,]\d{1,6})?\]?\s*")]
    private static partial Regex TimePrefix();

    [GeneratedRegex(@"\b(?:error|fatal|fail|assertion failed|stack trace)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorWords();

    [GeneratedRegex(@"\b(?:warning|warn)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WarningWords();
}
