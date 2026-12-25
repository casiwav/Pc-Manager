using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>
/// winget is started through a link in the user's own folder, which any program of the user can replace. Because this
/// app runs as administrator, the link is checked first: it must be a Windows app link to Microsoft's package in
/// Program Files. While this object is open the link cannot be replaced.
/// </summary>
internal sealed class WingetAlias : IDisposable
{
    private const uint AppExecLinkTag = 0x8000001B;
    private const uint GetReparsePoint = 0x000900A8;
    private const uint GenericRead = 0x80000000;
    private const uint ShareRead = 1;
    private const uint OpenExisting = 3;
    private const uint OpenLinkItself = 0x00200000;
    private const string PackageFamily = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";

    private readonly SafeFileHandle _handle;

    private WingetAlias(string path, SafeFileHandle handle)
    {
        Path = path;
        _handle = handle;
    }

    internal string Path { get; }

    /// <returns>Null when the file is missing or is not Microsoft's link.</returns>
    internal static WingetAlias? Open(string path)
    {
        var handle = CreateFile(path, GenericRead, ShareRead, nint.Zero, OpenExisting, OpenLinkItself, nint.Zero);
        if (!handle.IsInvalid)
        {
            var buffer = new byte[16 * 1024];
            if (DeviceIoControl(handle, GetReparsePoint, nint.Zero, 0, buffer, buffer.Length, out var length, nint.Zero) &&
                IsMicrosoftLink(buffer.AsSpan(0, length), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)))
            {
                return new WingetAlias(path, handle);
            }
        }

        handle.Dispose();
        return null;
    }

    /// <summary>Layout: tag (4), length (2), reserved (2), version (4), then texts that each end with a zero.</summary>
    internal static bool IsMicrosoftLink(ReadOnlySpan<byte> data, string programFiles)
    {
        if (data.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(data) != AppExecLinkTag) return false;

        var texts = Encoding.Unicode.GetString(data[12..]).Split('\0');
        if (texts.Length < 3 || texts[0] != PackageFamily) return false;

        var target = texts[2];
        var packages = System.IO.Path.Combine(programFiles, "WindowsApps") + "\\";
        if (target.Contains('/') || !target.StartsWith(packages, StringComparison.OrdinalIgnoreCase)) return false;

        var parts = target[packages.Length..].Split('\\');
        return parts.Length == 2 &&
               parts[0].StartsWith("Microsoft.DesktopAppInstaller_", StringComparison.OrdinalIgnoreCase) &&
               parts[0].EndsWith("__8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase) &&
               parts[1].Equals("winget.exe", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => _handle.Dispose();

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, nint input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);
}
