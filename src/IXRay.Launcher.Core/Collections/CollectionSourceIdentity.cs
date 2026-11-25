using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using IXRay.Launcher.Core.Packages;
using Microsoft.Win32.SafeHandles;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Collections;

internal sealed record CollectionSourceSnapshot(string Identity, string ReceiptHash, string State, string PayloadState)
{
    private static string PayloadFingerprint(string root)
    {
        var entries = new List<string>();
        void Scan(string directory)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var attributes = File.GetAttributes(path);
                var relative = Path.GetRelativePath(root, path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    FileSystemInfo link = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);
                    entries.Add(relative + "|link|" + link.LinkTarget);
                }
                else if (attributes.HasFlag(FileAttributes.Directory)) { entries.Add(relative + "|directory"); Scan(path); }
                else
                {
                    var file = new FileInfo(path);
                    entries.Add($"{relative}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{(int)attributes}");
                    if (relative.Equals("addon.init", StringComparison.OrdinalIgnoreCase))
                        entries.Add(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
                }
            }
        }
        Scan(root);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entries))));
    }
    public static CollectionSourceSnapshot Capture(InstalledAddon addon)
    {
        var receipt = Path.Combine(addon.Directory, AddonService.ReceiptName);
        var identity = CollectionSourceIdentity.Capture(addon.Directory);
        _ = CollectionSourceIdentity.Capture(receipt);
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(receipt)));
        return new(identity, hash, JsonSerializer.Serialize(new { Metadata = addon, addon.IsEnabled, addon.Directory }), PayloadFingerprint(addon.Directory));
    }
}

internal static class CollectionSourceIdentity
{
    public static string Capture(string path)
    {
        if ((!Directory.Exists(path) && !File.Exists(path)) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw (L("InstallationSourceMissingOrLinked") + path).AsException(message => new IOException(message));
        using var handle = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var information))
            throw (L("CouldNotVerifyTheInstallationSource") + path).AsException(message => new IOException(message, new Win32Exception(Marshal.GetLastWin32Error())));
        return $"{information.VolumeSerialNumber:X8}:{information.FileIndexHigh:X8}{information.FileIndexLow:X8}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public FILETIME CreationTime;
        public FILETIME LastAccessTime;
        public FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
