using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Collections;

internal sealed record CollectionMove(string From, string To, bool IsFile = false, string? Identity = null);
internal sealed record CollectionJournal(string Stage, List<CollectionMove> Moves, bool Committed = false, bool RolledBack = false, int CompletedMoves = -1, int? InFlight = null);

internal sealed class CollectionTransaction(string dataDirectory, string profileDirectory)
{
    public const string JournalName = "collection-transaction.json";
    private readonly ManagedFiles files = new(dataDirectory);
    private string JournalPath => Path.Combine(profileDirectory, JournalName);
    public bool IsPending => File.Exists(JournalPath);

    private string Resolve(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) throw L("EmptyCollectionJournalPath").AsException(message => new IOException(message));
        var parts = relative.Replace('\\', '/').Split('/');
        if (parts.Length < 2 || parts[0] is not ("addons" or "inactive-addons" or "collections" or "collection-staging"))
            throw L("InvalidCollectionJournalPath").AsException(message => new IOException(message));
        foreach (var part in parts) AddonNames.RequireSegment(part);
        var full = Path.GetFullPath(Path.Combine(profileDirectory, Path.Combine(parts)));
        files.RequireOwned(full);
        if (!ManagedFiles.IsWithin(full, profileDirectory)) throw L("CollectionJournalPathOutsideProfile").AsException(message => new IOException(message));
        if ((Directory.Exists(full) || File.Exists(full)) && File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))
            throw L("CollectionDestinationIsLink").AsException(message => new IOException(message));
        return full;
    }

    private void Validate(CollectionJournal journal)
    {
        if (string.IsNullOrWhiteSpace(journal.Stage) || !Regex.IsMatch(journal.Stage, @"^collection-staging/[0-9a-f]{32}$") || journal.Moves is null || journal.Moves.Count == 0)
            throw L("InvalidCollectionInstallationJournal").AsException(message => new IOException(message));
        if (journal.CompletedMoves < 0 || journal.CompletedMoves > journal.Moves.Count
            || (journal.InFlight.HasValue && (journal.InFlight.Value != journal.CompletedMoves || journal.InFlight.Value >= journal.Moves.Count)))
            throw L("CollectionJournalStepsUnknown").AsException(message => new IOException(message));
        if ((journal.Committed && (journal.RolledBack || journal.CompletedMoves != journal.Moves.Count || journal.InFlight.HasValue))
            || (journal.RolledBack && (journal.CompletedMoves != 0 || journal.InFlight.HasValue)))
            throw L("InconsistentCollectionJournal").AsException(message => new IOException(message));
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
        RequireIdentity(from, move.Identity);
        if (Exists(to)) throw (L("TheFolderOrFileIsAlreadyInUse") + to).AsException(message => new IOException(message));
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (move.IsFile) File.Move(from, to);
        else Directory.Move(from, to);
    }

    private static void RequireIdentity(string path, string? expected)
    {
        if (expected is not null && CollectionSourceIdentity.Capture(path) != expected)
            throw (L("InstallationSourceReplaced") + path).AsException(message => new IOException(message));
    }
    public void Apply(string stage, List<CollectionMove> moves, IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        moves = moves.Select(move => move with { Identity = move.Identity ?? CollectionSourceIdentity.Capture(Resolve(move.From)) }).ToList();
        var journal = new CollectionJournal(stage, moves, CompletedMoves: 0);
        Validate(journal);
        if (IsPending) throw L("UnfinishedCollectionInstallation").AsException(message => new IOException(message));
        token.ThrowIfCancellationRequested();
        Save(journal);
        try
        {
            for (var i = 0; i < moves.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report(new(L("ApplyingCollectionFormat", i + 1, moves.Count)));
                RequireIdentity(Resolve(moves[i].From), moves[i].Identity);
                if (Exists(Resolve(moves[i].To))) throw (L("TheInstallationPathIsAlreadyInUse") + moves[i].To).AsException(message => new IOException(message));
                journal = journal with { InFlight = i };
                Save(journal);
                Move(moves[i]);
                journal = journal with { CompletedMoves = i + 1, InFlight = null };
                Save(journal);
            }
            token.ThrowIfCancellationRequested();
            foreach (var move in moves) RequireIdentity(Resolve(move.To), move.Identity);
            Save(journal with { Committed = true });
        }
        catch (Exception original)
        {
            try { Recover(); }
            catch (Exception recovery) { throw (L("InterruptedCollectionNeedsRepair") + Describe(recovery)).AsException(message => new IOException(message, new AggregateException(original, recovery))); }
            throw;
        }
        // Committed data is already valid; cleanup can be retried at the next lease.
        try { Recover(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Recover()
    {
        if (!IsPending) return;
        files.RequireOwned(JournalPath);
        if (File.GetAttributes(JournalPath).HasFlag(FileAttributes.ReparsePoint)) throw L("CollectionJournalIsLink").AsException(message => new IOException(message));
        CollectionJournal journal;
        try { journal = JsonSerializer.Deserialize<CollectionJournal>(File.ReadAllText(JournalPath)) ?? throw new JsonException(); }
        catch (JsonException exception) { throw L("CouldNotReadTheCollectionInstallationJournal").AsException(message => new IOException(message, exception)); }
        Validate(journal);
        if (!journal.Committed && !journal.RolledBack)
        {
            if (journal.InFlight is { } pending)
            {
                var move = journal.Moves[pending];
                var from = Resolve(move.From); var to = Resolve(move.To);
                if (Exists(from) == Exists(to)) throw (L("CouldNotDetermineHowToRecover") + move.From + L("BackupFilesAndTheJournalWereKept")).AsException(message => new IOException(message));
                if (Exists(to))
                {
                    RequireIdentity(to, move.Identity);
                    journal = journal with { CompletedMoves = pending + 1, InFlight = null };
                }
                else { RequireIdentity(from, move.Identity); journal = journal with { InFlight = null }; }
                Save(journal);
            }
            while (journal.CompletedMoves > 0)
            {
                var move = journal.Moves[journal.CompletedMoves - 1];
                var from = Resolve(move.From); var to = Resolve(move.To);
                if (Exists(from) && Exists(to)) throw (L("CouldNotDetermineHowToRecover") + move.From + L("BackupFilesAndTheJournalWereKept")).AsException(message => new IOException(message));
                if (Exists(to)) Move(move, true);
                else if (Exists(from)) RequireIdentity(from, move.Identity);
                else throw (L("RecoverySourceNotFound") + move.From).AsException(message => new IOException(message));
                journal = journal with { CompletedMoves = journal.CompletedMoves - 1 };
                Save(journal);
            }
            journal = journal with { RolledBack = true };
            Save(journal);
        }        files.DeleteTree(Resolve(journal.Stage));
        File.Delete(JournalPath);
    }
}
