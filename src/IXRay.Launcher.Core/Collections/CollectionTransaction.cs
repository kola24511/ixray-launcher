using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Packages;

namespace IXRay.Launcher.Core.Collections;

internal sealed record CollectionMove(string From, string To, bool IsFile = false);
internal sealed record CollectionJournal(string Stage, List<CollectionMove> Moves, bool Committed = false);

internal sealed class CollectionTransaction(string dataDirectory, string profileDirectory)
{
    public const string JournalName = "collection-transaction.json";
    private readonly ManagedFiles files = new(dataDirectory);
    private string JournalPath => Path.Combine(profileDirectory, JournalName);
    public bool IsPending => File.Exists(JournalPath);

    private string Resolve(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) throw new IOException("Пустой путь в журнале установки сборки");
        var parts = relative.Replace('\\', '/').Split('/');
        if (parts.Length < 2 || parts[0] is not ("addons" or "inactive-addons" or "collections" or "collection-staging"))
            throw new IOException("Недопустимый путь в журнале установки сборки");
        foreach (var part in parts) AddonNames.RequireSegment(part);
        var full = Path.GetFullPath(Path.Combine(profileDirectory, Path.Combine(parts)));
        files.RequireOwned(full);
        if (!ManagedFiles.IsWithin(full, profileDirectory)) throw new IOException("Путь журнала выходит за профиль");
        if ((Directory.Exists(full) || File.Exists(full)) && File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Путь установки сборки не должен быть ссылкой");
        return full;
    }

    private void Validate(CollectionJournal journal)
    {
        if (string.IsNullOrWhiteSpace(journal.Stage) || !Regex.IsMatch(journal.Stage, @"^collection-staging/[0-9a-f]{32}$") || journal.Moves is null || journal.Moves.Count == 0)
            throw new IOException("Некорректный журнал установки сборки");
        Resolve(journal.Stage);
        foreach (var move in journal.Moves) { Resolve(move.From); Resolve(move.To); }
    }

    private void Save(CollectionJournal journal)
    {
        files.RequireOwned(JournalPath);
        var temporary = JournalPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(journal)));
                output.Flush(true);
            }
            File.Move(temporary, JournalPath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);
    private void Move(CollectionMove move, bool reverse = false)
    {
        var from = Resolve(reverse ? move.To : move.From);
        var to = Resolve(reverse ? move.From : move.To);
        if (Exists(to)) throw new IOException("Папка или файл уже занят: " + to);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (move.IsFile) File.Move(from, to);
        else Directory.Move(from, to);
    }

    public void Apply(string stage, List<CollectionMove> moves, IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        var journal = new CollectionJournal(stage, moves);
        Validate(journal);
        if (IsPending) throw new IOException("В профиле осталась незавершённая установка сборки");
        token.ThrowIfCancellationRequested();
        Save(journal);
        try
        {
            for (var i = 0; i < moves.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report(new($"Применение сборки · {i + 1}/{moves.Count}"));
                Move(moves[i]);
            }
            token.ThrowIfCancellationRequested();
            Save(journal with { Committed = true });
        }
        catch (Exception original)
        {
            try { Recover(); }
            catch (Exception recovery) { throw new IOException("Установка прервана. Профиль требует восстановления: " + recovery.Message, new AggregateException(original, recovery)); }
            throw;
        }
        // Committed data is already valid; cleanup can be retried at the next lease.
        try { Recover(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Recover()
    {
        if (!IsPending) return;
        files.RequireOwned(JournalPath);
        if (File.GetAttributes(JournalPath).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Журнал сборки не должен быть ссылкой");
        CollectionJournal journal;
        try { journal = JsonSerializer.Deserialize<CollectionJournal>(File.ReadAllText(JournalPath)) ?? throw new JsonException(); }
        catch (JsonException exception) { throw new IOException("Не удалось прочитать журнал установки сборки", exception); }
        Validate(journal);
        if (!journal.Committed)
        {
            foreach (var move in journal.Moves.AsEnumerable().Reverse())
            {
                var fromExists = Exists(Resolve(move.From));
                var toExists = Exists(Resolve(move.To));
                if (!fromExists && toExists) Move(move, true);
                else if (!fromExists && !toExists) throw new IOException("Не найден файл для восстановления установки: " + move.From);
            }
        }
        files.DeleteTree(Resolve(journal.Stage));
        File.Delete(JournalPath);
    }
}
