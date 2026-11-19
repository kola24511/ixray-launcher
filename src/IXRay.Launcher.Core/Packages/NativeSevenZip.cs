using System.Runtime.InteropServices;
using IXRay.Launcher.Core.Launching;
using SharpSevenZip;
using SharpSevenZip.Exceptions;

namespace IXRay.Launcher.Core.Packages;

internal static class NativeSevenZip
{
    private static readonly Lazy<bool> LibraryAvailable = new(ConfigureLibrary);

    public static bool TryExtract(string archivePath, string destination, string packageName,
        IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!LibraryAvailable.Value) return false;

        // Keep the same read-only file open for validation and extraction.
        using var input = new CancellableArchiveStream(archivePath, token);
        var extractor = OpenArchive(input, token);
        if (extractor is null) return false;
        using (extractor)
        {
            var totalBytes = ValidateEntries(extractor.ArchiveFileData, destination, token);
            var duplicate = false;
            extractor.FileExists += (_, update) =>
            {
                duplicate = true;
                update.Cancel = true;
            };
            extractor.FileExtractionStarted += (_, update) => update.Cancel = token.IsCancellationRequested;
            extractor.Extracting += (_, update) =>
            {
                if (!token.IsCancellationRequested && update.PercentDone < 100)
                    Report(progress, packageName, totalBytes, update.PercentDone);
            };

            Report(progress, packageName, totalBytes, 0);
            token.ThrowIfCancellationRequested();
            try { extractor.ExtractArchive(destination); }
            catch (SharpSevenZipException exception)
            {
                token.ThrowIfCancellationRequested();
                if (!duplicate)
                    throw new IOException("Не удалось распаковать архив 7z — " + exception.Message, exception);
            }
            token.ThrowIfCancellationRequested();
            if (duplicate) throw new IOException("Недопустимое пересечение путей в архиве аддона");
            Report(progress, packageName, totalBytes, 100);
        }
        return true;
    }

    private static SharpSevenZipExtractor? OpenArchive(Stream input, CancellationToken token)
    {
        SharpSevenZipExtractor? extractor = null;
        try
        {
            extractor = new SharpSevenZipExtractor(input, leaveOpen: true, InArchiveFormat.SevenZip);
            // Loading the metadata can be the first operation to use the native library.
            _ = extractor.ArchiveFileData;
            token.ThrowIfCancellationRequested();
            return extractor;
        }
        catch (Exception exception)
        {
            extractor?.Dispose();
            token.ThrowIfCancellationRequested();
            if (exception is SharpSevenZipLibraryException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                return null;
            if (exception is SharpSevenZipException)
                throw new IOException("Не удалось прочитать архив 7z — " + exception.Message, exception);
            throw;
        }
    }

    private static double ValidateEntries(IEnumerable<ArchiveFileInfo> entries, string destination, CancellationToken token)
    {
        var paths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        double totalBytes = 0;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var unixType = (entry.Attributes >> 16) & 0xF000;
            if ((entry.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || unixType is not (0 or 0x4000 or 0x8000))
                throw new IOException("Недопустимая ссылка или специальный файл в архиве аддона");
            if (entry.Encrypted) throw new IOException("Архив аддона защищён паролем");

            var path = AddonNames.SevenZipEntryPath(destination, entry.FileName, entry.IsDirectory);
            if (!paths.TryAdd(path, entry.IsDirectory))
                throw new IOException("Недопустимый повтор пути в архиве аддона: " + entry.FileName);
            if (!entry.IsDirectory) totalBytes += entry.Size;
        }

        foreach (var path in paths.Keys)
        {
            token.ThrowIfCancellationRequested();
            for (var parent = Path.GetDirectoryName(path); parent is not null && ManagedFiles.IsWithin(parent, destination);
                 parent = Path.GetDirectoryName(parent))
                if (paths.TryGetValue(parent, out var isDirectory) && !isDirectory)
                    throw new IOException("Недопустимое пересечение файла и папки в архиве аддона");
        }
        return totalBytes;
    }

    private static void Report(IProgress<LaunchProgress>? progress, string packageName, double totalBytes, double percent)
        => progress?.Report(new($"Распаковка аддона · {packageName} · {totalBytes / 1048576 * percent / 100:F1} МиБ", percent));

    private static bool ConfigureLibrary()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.X86))
            return false;
        var architecture = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "x64" : "x86";
        var libraryPath = Path.Combine(AppContext.BaseDirectory, architecture, "7z.dll");
        if (!File.Exists(libraryPath)) return false;

        SharpSevenZipBase.SetLibraryPath(libraryPath);
        return true;
    }

    private sealed class CancellableArchiveStream(string path, CancellationToken token)
        : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        // EOF aborts a native read without throwing across the COM callback.
        public override int Read(Span<byte> buffer) => token.IsCancellationRequested ? 0 : base.Read(buffer);
        public override int Read(byte[] buffer, int offset, int count)
            => token.IsCancellationRequested ? 0 : base.Read(buffer, offset, count);
    }
}
