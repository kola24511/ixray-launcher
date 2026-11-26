using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed record ProfileLogEngine(string Id, LocalizedText Label);

public sealed record ProfileLogFile(string Name, string FullPath, long SizeBytes, DateTime ModifiedLocal)
{
    public ProfileLogEngine? Engine { get; init; }
    public bool IsText => ProfileLogs.IsTextLog(Name);
}

public enum LogSeverity { Info, Warning, Error }

public sealed record ProfileLogLine(int Number, LogSeverity Severity, string Text);

public readonly record struct ProfileLogFilter(string? Query = null, bool AddonLoadingOnly = false, LogSeverity? Severity = null);

public sealed record ProfileLogDocument(IReadOnlyList<ProfileLogLine> Lines, int TotalLines, long SizeBytes,
    int InfoCount, int WarningCount, int ErrorCount)
{
    public int MatchingCount => InfoCount + WarningCount + ErrorCount;
}

public sealed partial class ProfileLogs(string dataDirectory)
{
    private static readonly string[] TextExtensions = [".log", ".txt"];
    private static readonly string[] DumpExtensions = [".dmp", ".mdmp"];
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private const string EngineMetadata = ".engine.json";
    private readonly ProfileEnvironmentService environments = new(dataDirectory);
    private readonly ManagedFiles files = new(dataDirectory);

    internal static string RelativeDirectory(ProfileEngineScope? scope)
        => scope is null ? "logs" : Path.Combine("logs", scope.DirectoryName);

    private string GetUserdata(GameProfile profile) => Path.Combine(environments.GetProfileDirectory(profile), "userdata");

    public string GetEngineDirectory(GameProfile profile, ProfileEngineScope? scope)
        => Path.Combine(GetUserdata(profile), RelativeDirectory(scope));

    internal void EnsureEngineDirectory(GameProfile profile, ProfileEngineScope scope)
    {
        var directory = GetEngineDirectory(profile, scope);
        var metadata = Path.Combine(directory, EngineMetadata);
        files.RequireOwned(metadata);
        Directory.CreateDirectory(directory);
        if (File.Exists(metadata)) return;
        var temporary = metadata + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(scope.Label));
            File.Move(temporary, metadata);
        }
        finally { File.Delete(temporary); }
    }

    private IEnumerable<string> GetLocations(GameProfile profile)
    {
        var root = GetEngineDirectory(profile, null);
        yield return root;
        yield return GetUserdata(profile);
        if (!Directory.Exists(root)) yield break;
        files.RequireOwned(Path.Combine(root, ".check"));
        foreach (var directory in new DirectoryInfo(root).EnumerateDirectories())
        {
            if (!directory.Attributes.HasFlag(FileAttributes.ReparsePoint) && ProfileEngineScope.IsEngineDirectoryName(directory.Name))
                yield return directory.FullName;
        }
    }

    private static ProfileLogEngine? ReadEngine(string directory, string root)
    {
        if (string.Equals(Path.GetDirectoryName(directory), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
        {
            var metadata = new FileInfo(Path.Combine(directory, EngineMetadata));
            try
            {
                if (metadata.Exists && !metadata.Attributes.HasFlag(FileAttributes.ReparsePoint)
                    && JsonSerializer.Deserialize<LocalizedText>(File.ReadAllText(metadata.FullName)) is { Russian.Length: > 0, English.Length: > 0 } label)
                    return new(Path.GetFileName(directory), label);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return null;
    }

    public string? GetLogsFolder(GameProfile profile)
    {
        var folder = GetEngineDirectory(profile, null);
        if (Directory.Exists(folder)) return folder;
        var userdata = GetUserdata(profile);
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
        var root = GetEngineDirectory(profile, null);
        foreach (var directory in GetLocations(profile))
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                files.RequireOwned(Path.Combine(directory, ".check"));
                var engine = ReadEngine(directory, root);
                foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
                {
                    if (!IsLogFile(file.Name)) continue;
                    try
                    {
                        if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            result.Add(new(file.Name, file.FullName, file.Length, file.LastWriteTime) { Engine = engine });
                    }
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

        files.RequireOwned(target.FullName);
        if (target.Length != log.SizeBytes || target.LastWriteTime != log.ModifiedLocal)
            throw L("LogFileChanged").AsException(message => new IOException(message));

        target.Delete();
    }

    public static ProfileLogDocument Read(string path, int maxLines = 10_000, CancellationToken cancellationToken = default,
        ProfileLogFilter filter = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLines);
        try { return Read(path, StrictUtf8, maxLines, cancellationToken, filter); }
        catch (DecoderFallbackException)
        {
            return Read(path, CodePagesEncodingProvider.Instance.GetEncoding(1251)!, maxLines, cancellationToken, filter);
        }
    }

    private static ProfileLogDocument Read(string path, Encoding encoding, int maxLines, CancellationToken cancellationToken,
        ProfileLogFilter filter)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
        var size = stream.Length;
        var matches = new Queue<(int Number, LogSeverity Severity, string Text)>();
        var query = filter.Query?.Trim() ?? "";
        var lineNumber = 0;
        var infoCount = 0;
        var warningCount = 0;
        var errorCount = 0;
        while (reader.ReadLine() is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineNumber++;
            if (!line.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;

            var text = TimePrefix().Replace(line, "").TrimStart();
            if (filter.AddonLoadingOnly && !AddonLoadingMessage().IsMatch(text)) continue;

            var severity = DetectSeverity(text);
            switch (severity)
            {
                case LogSeverity.Error: errorCount++; break;
                case LogSeverity.Warning: warningCount++; break;
                default: infoCount++; break;
            }

            if (filter.Severity is { } level && severity != level) continue;
            if (matches.Count == maxLines) matches.Dequeue();
            matches.Enqueue((lineNumber, severity, line));
        }

        var lines = matches.Select(line => new ProfileLogLine(line.Number, line.Severity, line.Text)).ToArray();
        return new(lines, lineNumber, size, infoCount, warningCount, errorCount);
    }

    private static LogSeverity DetectSeverity(string text)
    {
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

    [GeneratedRegex("""
        ^[!#*~\s]*(?:
            addons\ directory\ not\ found: | addon\ found: |
            add-?on\ ['\x60].*?(?:skipped:|belongs\ to\ another\ platform) |
            resolved\ \d+\ addons\b | mounting\ addon(?:\ platform\ folder)?: |
            unknown\ addon\ format: | dltx\ error\b.*\bmod\ file\b
        )
        | \baddon\.init\b | [/\\]ixr_addons\b | \bcheck\ addon\ merge\ order\b
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex AddonLoadingMessage();
}
