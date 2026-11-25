using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

internal static class DirectoryJunction
{
    public static void Create(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) throw L("JunctionRequiresWindows").AsException(message => new PlatformNotSupportedException(message));
        var fullTarget = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(fullTarget) || fullTarget.StartsWith(@"\\", StringComparison.Ordinal))
            throw L("JunctionRequiresLocalDrive").AsException(message => new IOException(message));
        if (Path.Exists(link)) throw (L("TheLinkPathAlreadyExists") + link).AsException(message => new IOException(message));
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + fullTarget);
        var print = Encoding.Unicode.GetBytes(fullTarget);
        var buffer = new byte[16 + substitute.Length + 2 + print.Length + 2];
        BitConverter.GetBytes(0xA0000003u).CopyTo(buffer, 0);
        BitConverter.GetBytes((ushort)(buffer.Length - 8)).CopyTo(buffer, 4);
        BitConverter.GetBytes((ushort)substitute.Length).CopyTo(buffer, 10);
        BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(buffer, 12);
        BitConverter.GetBytes((ushort)print.Length).CopyTo(buffer, 14);
        substitute.CopyTo(buffer, 16);
        print.CopyTo(buffer, 16 + substitute.Length + 2);
        Directory.CreateDirectory(link);
        try
        {
            using var handle = CreateFile(link, 0x40000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (handle.IsInvalid || !DeviceIoControl(handle, 0x000900A4, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw (L("CouldNotCreateDirectoryJunction") + link).AsException(message => new Win32Exception(Marshal.GetLastWin32Error(), message));
        }
        catch { Directory.Delete(link); throw; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputSize,
        IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
