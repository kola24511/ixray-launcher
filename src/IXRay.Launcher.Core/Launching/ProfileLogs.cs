using System.Text;
using System.Text.RegularExpressions;

namespace IXRay.Launcher.Core.Launching;

public sealed record ProfileLogFile(string Name, string FullPath, long SizeBytes, DateTime ModifiedLocal, bool IsLegacy)
{
    public bool IsText => !Name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase);
}

public enum LogSeverity { Info, Warning, Error }

public sealed record ProfileLogLine(int Number, LogSeverity Severity, string Text);

public sealed record ProfileLogDocument(IReadOnlyList<ProfileLogLine> Lines, int TotalLines, long SizeBytes);

public sealed partial class ProfileLogs(string dataDirectory)
{
    private static readonly string[] Extensions = [".log", ".txt", ".dmp"];
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private readonly ProfileEnvironmentService environments = new(dataDirectory);

    private string GetUserData(GameProfile profile) => Path.Combine(environments.GetProfileDirectory(profile), "userdata");

    private static string? GetLegacyData(GameProfile profile)
        => !string.IsNullOrWhiteSpace(profile.GamePath) && Path.IsPathFullyQualified(profile.GamePath)
        ? Path.Combine(profile.GamePath, "_appdata_ixray_")
        : null;

    private IEnumerable<(string Directory, bool Legacy)> GetLocations(GameProfile profile)
    {
        var userdata = GetUserData(profile);
        yield return (Path.Combine(userdata, "logs"), false);
        yield return (userdata, false);
        if (GetLegacyData(profile) is { } legacy)
        {
            yield return (Path.Combine(legacy, "logs"), true);
            yield return (legacy, true);
        }
    }

    public string? GetLogsFolder(GameProfile profile)
    {
        var locations = GetLocations(profile).Where(location => Directory.Exists(location.Directory)).ToArray();
        return locations.FirstOrDefault(location => Path.GetFileName(location.Directory) == "logs").Directory
            ?? locations.FirstOrDefault().Directory;
    }

    public IReadOnlyList<ProfileLogFile> List(GameProfile profile)
    {
        var result = new Dictionary<string, ProfileLogFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var (directory, legacy) in GetLocations(profile))
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
                {
                    if (!Extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase)) continue;
                    try { result.TryAdd(file.FullName, new(file.Name, file.FullName, file.Length, file.LastWriteTime, legacy)); }
                    catch (FileNotFoundException) { } // The engine can rotate a log during enumeration.
                }
            }
            catch (DirectoryNotFoundException) { }
        }

        return result.Values.OrderByDescending(file => file.ModifiedLocal)
            .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public void Delete(GameProfile profile, ProfileLogFile log)
    {
        var target = new FileInfo(log.FullPath);
        if (!Extensions.Contains(target.Extension, StringComparer.OrdinalIgnoreCase)
            || !GetLocations(profile).Any(location => location.Legacy == log.IsLegacy
                && string.Equals(Path.GetFullPath(location.Directory), target.DirectoryName, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Файл находится вне папок логов активного профиля");

        new ManagedFiles(log.IsLegacy ? profile.GamePath : dataDirectory).RequireOwned(target.FullName);
        if (target.Length != log.SizeBytes || target.LastWriteTime != log.ModifiedLocal)
            throw new IOException("Файл изменился. Обновите список логов и попробуйте ещё раз.");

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
