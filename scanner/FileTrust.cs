using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Fosheptic.Scanner;

internal static class FileTrust
{
    private static readonly Guid VerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private static readonly ConcurrentDictionary<string, (string? CompanyName, string? ProductName, string? FileDescription)> ProductMetaCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Reads cached PE version metadata (CompanyName, ProductName, FileDescription) for an on-disk file.
    /// </summary>
    internal static (string? CompanyName, string? ProductName, string? FileDescription) TryReadProductMetadata(string? path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path))
            return (null, null, null);

        var cleaned = path.Trim().Trim('"');
        if (cleaned.StartsWith(@"\??\", StringComparison.Ordinal))
            cleaned = cleaned[4..].Trim();

        if (cleaned.Length == 0 || cleaned.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            return (null, null, null);

        if (ProductMetaCache.TryGetValue(cleaned, out var cached))
            return cached;

        (string? CompanyName, string? ProductName, string? FileDescription) result = (null, null, null);
        try
        {
            if (File.Exists(cleaned))
            {
                var info = FileVersionInfo.GetVersionInfo(cleaned);
                static string? Clean(string? raw)
                {
                    if (string.IsNullOrWhiteSpace(raw)) return null;
                    var stripped = new string(raw.Where(c => !char.IsControl(c)).ToArray()).Trim();
                    if (stripped.Length == 0) return null;
                    return stripped.Length <= 80 ? stripped : stripped[..80];
                }

                result = (Clean(info.CompanyName), Clean(info.ProductName), Clean(info.FileDescription));
            }
        }
        catch
        {
            result = (null, null, null);
        }

        if (ProductMetaCache.Count < 4096)
            ProductMetaCache.TryAdd(cleaned, result);

        return result;
    }

    internal static string? FormatFriendlyIdentity(string? path, string? signer, string? fallbackName = null)
    {
        var (company, product, desc) = TryReadProductMetadata(path);
        var publisher = !string.IsNullOrWhiteSpace(signer) ? signer.Trim() : company;
        var title = !string.IsNullOrWhiteSpace(product) ? product
            : (!string.IsNullOrWhiteSpace(desc) ? desc : fallbackName?.Trim());

        if (string.IsNullOrWhiteSpace(title))
            return publisher;

        if (!string.IsNullOrWhiteSpace(publisher) &&
            !title.Contains(publisher, StringComparison.OrdinalIgnoreCase) &&
            !publisher.Contains(title, StringComparison.OrdinalIgnoreCase))
        {
            return $"{title} ({publisher})";
        }

        return !string.IsNullOrWhiteSpace(publisher) && title.Equals(publisher, StringComparison.OrdinalIgnoreCase)
            ? publisher
            : title;
    }

    internal static (string Status, string? Signer) CheckDetailed(string path)
    {
        var status = Check(path);
        string? signer = null;
        if (status is "trusted-offline" or "digest-mismatch" or "untrusted-offline")
        {
            signer = TryReadSignerName(path);
            if (signer is null && status == "trusted-offline" && IsWindowsSystemDirectoryPath(path))
                signer = "Microsoft Windows (Catalog)";
        }
        return (status, signer);
    }

    internal static bool IsMicrosoftSigner(string? signer)
    {
        if (string.IsNullOrWhiteSpace(signer)) return false;
        var s = signer.Trim();
        return s.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Microsoft Corporation", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Microsoft Windows", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Microsoft Code Signing", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Microsoft Edge", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Microsoft 365", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] TrustedThirdPartySignerTokens =
    [
        "Google", "Valve", "Discord", "NVIDIA", "Advanced Micro Devices", "AMD Inc",
        "Intel", "Mozilla", "Adobe", "JetBrains", "GitHub", "Cloudflare",
        "Epic Games", "Riot Games", "Logitech", "Razer", "Corsair",
        "ASUSTeK", "ASUS", "Micro-Star", "Giga-Byte", "Gigabyte", "Realtek",
        "SteelSeries", "Oracle", "Python Software Foundation", "OpenJS", "Node.js",
        "7-Zip", "Igor Pavlov", "OBS Project", "OBS Studio", "Hugh Bailey",
        "Spotify", "Windhawk", "Ramen Software", "Electronic Arts", "Ubisoft",
        "Rockstar Games", "Elgato", "Overwolf", "Brave Software", "Opera Software",
        "Vivaldi", "Zoom Video", "Slack Technologies", "Docker", "VMware",
        "Canonical", "Lenovo", "Dell", "HP Inc", "Hewlett", "BattlEye",
        "EasyAntiCheat", "Kamu"
    ];

    internal static bool IsTrustedThirdPartySigner(string? signer)
    {
        if (string.IsNullOrWhiteSpace(signer)) return false;
        if (IsMicrosoftSigner(signer)) return true;

        var s = signer.Trim();
        if (s.Equals("AMD", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("AMD ", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("MSI", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("MSI ", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("OBS", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("OBS ", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var token in TrustedThirdPartySignerTokens)
        {
            if (ContainsWholeWord(s, token))
                return true;
        }
        return false;
    }

    // "ASUS" matches "ASUS Computer" but never "Pegasus Software".
    private static bool ContainsWholeWord(string text, string word)
    {
        for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0;
             i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = i + word.Length;
            if ((i == 0 || !char.IsLetterOrDigit(text[i - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
                return true;
        }
        return false;
    }

    private static readonly (string GuidPrefix, string Target)[] KnownFolderGuidPrefixes =
    [
        ("{1ac14e77-02e7-4e5d-b744-2eb1ae5198b7}", @"\windows\system32"),
        ("{d65231b0-b2f1-4857-a4ce-a8e7c6ea7d27}", @"\windows\system32"),
        ("{f38bf404-1d43-42f2-9305-67de0b28fc23}", @"\windows")
    ];

    private static readonly string[] WindowsRootSystemBinaries =
    [
        @"\windows\regedit.exe",
        @"\windows\notepad.exe",
        @"\windows\explorer.exe",
        @"\windows\hh.exe",
        @"\windows\splwow64.exe",
        @"\windows\write.exe",
        @"\windows\winhlp32.exe",
        @"\windows\bfsvc.exe",
        @"\windows\helppane.exe"
    ];

    /// <summary>
    /// Normalizes device/NT/environment/folder-GUID paths into lowercase backslash paths suitable for trust classification.
    /// </summary>
    internal static string NormalizeDevicePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        var norm = rawPath.Trim();
        if (norm.StartsWith("[unsigned] ", StringComparison.OrdinalIgnoreCase))
            norm = norm["[unsigned] ".Length..].Trim();
        else if (norm.StartsWith("[untrusted] ", StringComparison.OrdinalIgnoreCase))
            norm = norm["[untrusted] ".Length..].Trim();

        norm = norm.Trim('"').ToLowerInvariant().Replace('/', '\\');
        if (norm.StartsWith(@"\??\", StringComparison.Ordinal))
            norm = norm[4..].TrimStart();

        foreach (var (guid, target) in KnownFolderGuidPrefixes)
        {
            if (norm.StartsWith(guid, StringComparison.Ordinal))
            {
                norm = target + norm[guid.Length..];
                break;
            }
        }

        const string harddiskPrefix = @"\device\harddiskvolume";
        if (norm.StartsWith(harddiskPrefix, StringComparison.Ordinal))
        {
            var idx = harddiskPrefix.Length;
            while (idx < norm.Length && char.IsAsciiDigit(norm[idx]))
                idx++;
            if (idx > harddiskPrefix.Length && idx < norm.Length && norm[idx] == '\\')
                norm = norm[idx..];
        }
        else if (norm.StartsWith(@"\systemroot\", StringComparison.Ordinal))
        {
            norm = @"\windows\" + norm[@"\systemroot\".Length..];
        }
        else if (norm.StartsWith(@"%systemroot%\", StringComparison.Ordinal))
        {
            norm = @"\windows\" + norm[@"%systemroot%\".Length..];
        }
        else if (norm.StartsWith(@"%windir%\", StringComparison.Ordinal))
        {
            norm = @"\windows\" + norm[@"%windir%\".Length..];
        }

        return norm;
    }

    /// <summary>The real folders of this PC, lower case. Trust is only granted to paths that start at one of them.</summary>
    internal sealed record TrustRoots(
        string WindowsDirectory,
        string ProgramFiles,
        string ProgramFilesX86,
        string ProgramData,
        string ProfilesDirectory,
        Func<char, bool> HasWindowsInstall)
    {
        internal static TrustRoots Current { get; } = Create();

        private static TrustRoots Create()
        {
            static string Folder(Environment.SpecialFolder folder, string fallback)
            {
                var path = Environment.GetFolderPath(folder);
                return (string.IsNullOrWhiteSpace(path) ? fallback : path).TrimEnd('\\').ToLowerInvariant();
            }

            var windows = Folder(Environment.SpecialFolder.Windows, @"c:\windows");
            var drive = windows[..2];
            var profile = Folder(Environment.SpecialFolder.UserProfile, drive + @"\users\default");
            var profiles = Path.GetDirectoryName(profile) is { Length: > 3 } parent && profile.Contains(@"\users\", StringComparison.Ordinal)
                ? parent
                : drive + @"\users";
            var installs = new ConcurrentDictionary<char, bool>();
            return new(
                windows,
                Folder(Environment.SpecialFolder.ProgramFiles, drive + @"\program files"),
                Folder(Environment.SpecialFolder.ProgramFilesX86, drive + @"\program files (x86)"),
                Folder(Environment.SpecialFolder.CommonApplicationData, drive + @"\programdata"),
                profiles,
                letter => installs.GetOrAdd(letter, static l => File.Exists($@"{l}:\Windows\System32\ntoskrnl.exe")));
        }
    }

    // Folders that only count outside temp and download locations.
    private static readonly HashSet<string> VendorFolders = new(StringComparer.Ordinal)
    {
        "steamlibrary", "epic games", "riot games", "jetbrains", "windhawk", "scoop", "chocolatey",
        ".dotnet", "dotnet", ".cargo", ".rustup", "nodejs", "python"
    };

    private static readonly string[] WindowsSystemFolders =
    [
        "system32", "syswow64", "winsxs", "servicing", "microsoft.net", "systemapps", "immersivecontrolpanel"
    ];

    private static readonly string[] WindowsProgramFolders =
    [
        "windows defender", "windows nt", "windows mail", "windows photo viewer", "windows portable devices", "windows security"
    ];

    // Splits a normalized path into drive and rooted remainder; "." and ".." are resolved first.
    private static bool TrySplitRooted(string norm, out char? drive, out string rest)
    {
        drive = null;
        rest = string.Empty;
        if (norm.StartsWith(@"\\?\volume{", StringComparison.Ordinal) && norm.IndexOf('}') is var brace and > 0)
            norm = norm[(brace + 1)..];
        else if (norm.StartsWith(@"\\?\", StringComparison.Ordinal) || norm.StartsWith(@"\\.\", StringComparison.Ordinal))
            norm = norm[4..];

        if (norm.Length >= 3 && char.IsAsciiLetter(norm[0]) && norm[1] == ':' && norm[2] == '\\')
        {
            drive = norm[0];
            norm = norm[2..];
        }
        else if (norm.Length < 2 || norm[0] != '\\' || norm[1] == '\\')
        {
            return false;
        }

        var segments = new List<string>();
        foreach (var segment in norm.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        rest = @"\" + string.Join('\\', segments);
        return true;
    }

    // True when the path is inside the root (or, with exact, is the root). Volume-relative paths and other Windows installations are accepted.
    private static bool IsUnder(char? drive, string rest, string root, TrustRoots roots, out string relative, bool exact = false)
    {
        relative = string.Empty;
        if (drive is { } letter && letter != root[0] && !roots.HasWindowsInstall(letter)) return false;
        var folder = root[2..];
        if (exact) return rest.Equals(folder, StringComparison.Ordinal);
        if (!rest.StartsWith(folder + @"\", StringComparison.Ordinal)) return false;
        relative = rest[(folder.Length + 1)..];
        return true;
    }

    internal static bool IsStandardSoftwareDirectoryPath(string? path) => IsStandardSoftwareDirectoryPath(path, TrustRoots.Current);

    internal static bool IsStandardSoftwareDirectoryPath(string? path, TrustRoots roots)
    {
        if (IsWindowsSystemDirectoryPath(path, roots)) return true;
        var norm = ExpandKnownVariables(NormalizeDevicePath(path), roots);
        if (!TrySplitRooted(norm, out var drive, out var rest)) return false;

        if (IsUnder(drive, rest, roots.ProgramFiles, roots, out _) || IsUnder(drive, rest, roots.ProgramFilesX86, roots, out _))
            return true;
        if (IsUnder(drive, rest, roots.ProgramData, roots, out var inData))
            return !inData.StartsWith(@"temp\", StringComparison.Ordinal);
        if (IsUnder(drive, rest, roots.ProfilesDirectory, roots, out var inProfiles))
        {
            var afterName = inProfiles.IndexOf('\\');
            if (afterName > 0)
            {
                var inProfile = inProfiles.AsSpan(afterName + 1);
                if (inProfile.StartsWith(@"appdata\local\programs\", StringComparison.Ordinal) ||
                    inProfile.StartsWith(@"appdata\roaming\code\", StringComparison.Ordinal))
                    return true;
            }
        }

        var folders = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var vendor = false;
        for (var i = 0; i < folders.Length - 1; i++)
        {
            var folder = folders[i];
            if (folder is "temp" or "tmp" or "downloads" or "$recycle.bin" ||
                (folder == "public" && i > 0 && folders[i - 1] == "users"))
                return false;
            if (VendorFolders.Contains(folder) || folder.StartsWith("python3", StringComparison.Ordinal) ||
                (folder == "steamapps" && i > 0 && folders[i - 1] == "steam"))
                vendor = true;
        }
        return vendor;
    }

    private static string ExpandKnownVariables(string norm, TrustRoots roots)
    {
        if (norm.Length == 0 || norm[0] != '%') return norm;
        foreach (var (name, value) in new[]
        {
            ("%programfiles%", roots.ProgramFiles), ("%programfiles(x86)%", roots.ProgramFilesX86),
            ("%programdata%", roots.ProgramData), ("%systemroot%", roots.WindowsDirectory), ("%windir%", roots.WindowsDirectory)
        })
        {
            if (norm.StartsWith(name, StringComparison.Ordinal)) return value + norm[name.Length..];
        }
        return norm;
    }

    internal static bool IsHighRiskStagingPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (IsStandardSoftwareDirectoryPath(path)) return false;

        var norm = NormalizeDevicePath(path);
        return norm.Contains(@"\temp\", StringComparison.Ordinal) ||
               norm.Contains(@"\tmp\", StringComparison.Ordinal) ||
               norm.Contains(@"\appdata\local\temp\", StringComparison.Ordinal) ||
               norm.Contains(@"\appdata\roaming\temp\", StringComparison.Ordinal) ||
               norm.Contains(@"\downloads\", StringComparison.Ordinal) ||
               norm.Contains(@"\users\public\", StringComparison.Ordinal) ||
               norm.Contains(@"\$recycle.bin\", StringComparison.Ordinal);
    }

    internal static bool IsWindowsSystemDirectoryPath(string? path) => IsWindowsSystemDirectoryPath(path, TrustRoots.Current);

    internal static bool IsWindowsSystemDirectoryPath(string? path, TrustRoots roots)
    {
        var norm = ExpandKnownVariables(NormalizeDevicePath(path), roots);
        if (!TrySplitRooted(norm, out var drive, out var rest)) return false;

        if (IsUnder(drive, rest, roots.WindowsDirectory, roots, out var inWindows))
        {
            foreach (var folder in WindowsSystemFolders)
            {
                if (inWindows.StartsWith(folder + @"\", StringComparison.Ordinal)) return true;
            }
        }

        foreach (var rootBin in WindowsRootSystemBinaries)
        {
            // Listed as "\windows\name.exe"; compare against the real Windows directory.
            if (IsUnder(drive, rest, roots.WindowsDirectory + rootBin[@"\windows".Length..], roots, out _, exact: true))
                return true;
        }

        if (IsUnder(drive, rest, roots.ProgramData, roots, out var inData) &&
            inData.StartsWith(@"microsoft\windows defender\", StringComparison.Ordinal))
            return true;

        var inProgramFiles = IsUnder(drive, rest, roots.ProgramFiles, roots, out var relative);
        if (inProgramFiles)
        {
            foreach (var folder in WindowsProgramFolders)
            {
                if (relative.StartsWith(folder + @"\", StringComparison.Ordinal)) return true;
            }
            if (relative.StartsWith(@"windowsapps\microsoft.", StringComparison.Ordinal) ||
                relative.StartsWith(@"windowsapps\microsoftwindows.", StringComparison.Ordinal))
                return true;
        }
        if (!inProgramFiles && !IsUnder(drive, rest, roots.ProgramFilesX86, roots, out relative))
            return false;
        return relative.StartsWith(@"common files\microsoft shared\", StringComparison.Ordinal) ||
               relative.StartsWith(@"microsoft\edge", StringComparison.Ordinal);
    }

    private static string? TryReadSignerName(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057 // CreateFromSignedFile directly parses embedded Authenticode PE certificates
            using var cert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            var subject = cert.Subject;
            if (string.IsNullOrWhiteSpace(subject)) return null;
            var clean = subject;
            var cnIdx = subject.IndexOf("CN=", StringComparison.OrdinalIgnoreCase);
            if (cnIdx >= 0)
            {
                var rest = subject[(cnIdx + 3)..];
                if (rest.StartsWith('"'))
                {
                    var endQuote = rest.IndexOf('"', 1);
                    clean = endQuote > 1 ? rest[1..endQuote] : rest.Trim('"');
                }
                else
                {
                    var comma = rest.IndexOf(',');
                    clean = comma > 0 ? rest[..comma] : rest;
                }
            }
            var sanitized = new string(clean.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (sanitized.Length == 0) return null;
            return sanitized.Length <= 80 ? sanitized : sanitized[..80];
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static string Check(string path)
    {
        var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = path };
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        Marshal.StructureToPtr(file, pointer, false);
        var data = new TrustData
        {
            Size = (uint)Marshal.SizeOf<TrustData>(), UiChoice = 2, UnionChoice = 1,
            UnionPtr = pointer, StateAction = 1, Flags = 0x1000
        };
        var action = VerifyV2;
        uint embeddedCode;
        try
        {
            var result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            embeddedCode = unchecked((uint)result);
        }
        finally
        {
            if (data.State != IntPtr.Zero)
            {
                data.StateAction = 2;
                WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            }
            Marshal.DestroyStructure<TrustFile>(pointer);
            Marshal.FreeHGlobal(pointer);
        }

        if (embeddedCode == 0x800B0100) // TRUST_E_NOSIGNATURE: check Windows security catalogs (System32 DLLs)
        {
            var catalogStatus = CheckCatalog(path);
            if (catalogStatus is not null)
                return catalogStatus;
        }

        return Status(embeddedCode);
    }

    private static string? CheckCatalog(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !OperatingSystem.IsWindows())
            return null;

        IntPtr hCatAdmin = IntPtr.Zero;
        if (!CryptCATAdminAcquireContext2(out hCatAdmin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0))
        {
            if (!CryptCATAdminAcquireContext2(out hCatAdmin, IntPtr.Zero, null, IntPtr.Zero, 0))
                return null;
        }

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var hFile = fs.SafeFileHandle.DangerousGetHandle();
            uint hashSize = 0;
            CryptCATAdminCalcHashFromFileHandle2(hCatAdmin, hFile, ref hashSize, null, 0);
            if (hashSize == 0 || hashSize > 256) return null;

            var hash = new byte[hashSize];
            if (!CryptCATAdminCalcHashFromFileHandle2(hCatAdmin, hFile, ref hashSize, hash, 0))
                return null;

            var hexTag = Convert.ToHexString(hash);
            var hashPtr = Marshal.AllocHGlobal((int)hashSize);
            try
            {
                Marshal.Copy(hash, 0, hashPtr, (int)hashSize);
                IntPtr prevCat = IntPtr.Zero;
                try
                {
                    while (true)
                    {
                        var hCatInfo = CryptCATAdminEnumCatalogFromHash(hCatAdmin, hash, hashSize, 0, ref prevCat);
                        if (hCatInfo == IntPtr.Zero)
                        {
                            // CryptCATAdminEnumCatalogFromHash frees any incoming prevCat even when returning NULL.
                            prevCat = IntPtr.Zero;
                            break;
                        }

                        prevCat = hCatInfo; // Windows frees previous context on next iteration
                        var catInfo = new CatalogInfo { cbStruct = (uint)Marshal.SizeOf<CatalogInfo>(), wszCatalogFile = "" };
                        if (!CryptCATCatalogInfoFromContext(hCatInfo, ref catInfo, 0) || string.IsNullOrEmpty(catInfo.wszCatalogFile))
                            continue;

                        var catTrust = new TrustCatalogInfo
                        {
                            cbStruct = (uint)Marshal.SizeOf<TrustCatalogInfo>(),
                            dwCatalogVersion = 0,
                            pcwszCatalogFilePath = catInfo.wszCatalogFile,
                            pcwszMemberTag = hexTag,
                            pcwszMemberFilePath = path,
                            hMemberFile = hFile,
                            pbCalculatedFileHash = hashPtr,
                            cbCalculatedFileHash = hashSize,
                            pcCatalogContext = IntPtr.Zero,
                            hCatAdmin = hCatAdmin
                        };

                        var catPtr = Marshal.AllocHGlobal(Marshal.SizeOf<TrustCatalogInfo>());
                        Marshal.StructureToPtr(catTrust, catPtr, false);
                        var data = new TrustData
                        {
                            Size = (uint)Marshal.SizeOf<TrustData>(), UiChoice = 2, UnionChoice = 2,
                            UnionPtr = catPtr, StateAction = 1, Flags = 0x1000
                        };
                        var action = VerifyV2;
                        uint resultCode;
                        try
                        {
                            resultCode = unchecked((uint)WinVerifyTrust(new IntPtr(-1), ref action, ref data));
                        }
                        finally
                        {
                            if (data.State != IntPtr.Zero)
                            {
                                data.StateAction = 2;
                                WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                            }
                            Marshal.DestroyStructure<TrustCatalogInfo>(catPtr);
                            Marshal.FreeHGlobal(catPtr);
                        }

                        if (resultCode == 0)
                            return "trusted-offline";
                        if (resultCode != 0x800B0100)
                            return Status(resultCode);
                    }
                }
                finally
                {
                    if (prevCat != IntPtr.Zero)
                        CryptCATAdminReleaseCatalogContext(hCatAdmin, prevCat, 0);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(hashPtr);
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            if (hCatAdmin != IntPtr.Zero)
                CryptCATAdminReleaseContext(hCatAdmin, 0);
        }
    }

    internal static string Status(uint result) => result switch
    {
        0 => "trusted-offline",
        0x800B0100 => "unsigned",
        0x80096010 => "digest-mismatch", // TRUST_E_BAD_DIGEST, not a generic trust-chain failure.
        0x800B0001 or 0x800B0003 => "unavailable",
        _ => "untrusted-offline"
    };

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminAcquireContext2(
        out IntPtr phCatAdmin, IntPtr pgSubsystem,
        [MarshalAs(UnmanagedType.LPWStr)] string? pwszHashAlgorithm, IntPtr pStrongHashPolicy, uint dwFlags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(
        IntPtr hCatAdmin, IntPtr hFile, ref uint pcbHash, byte[]? pbHash, uint dwFlags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(
        IntPtr hCatAdmin, byte[] pbHash, uint cbHash, uint dwFlags, ref IntPtr phPrevCatInfo);

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATCatalogInfoFromContext(
        IntPtr hCatInfo, ref CatalogInfo psCatInfo, uint dwFlags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseCatalogContext(
        IntPtr hCatAdmin, IntPtr hCatInfo, uint dwFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile
    {
        internal uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] internal string Path;
        internal IntPtr Handle;
        internal IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustCatalogInfo
    {
        internal uint cbStruct;
        internal uint dwCatalogVersion;
        [MarshalAs(UnmanagedType.LPWStr)] internal string pcwszCatalogFilePath;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? pcwszMemberTag;
        [MarshalAs(UnmanagedType.LPWStr)] internal string pcwszMemberFilePath;
        internal IntPtr hMemberFile;
        internal IntPtr pbCalculatedFileHash;
        internal uint cbCalculatedFileHash;
        internal IntPtr pcCatalogContext;
        internal IntPtr hCatAdmin;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CatalogInfo
    {
        internal uint cbStruct;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string wszCatalogFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        internal uint Size;
        internal IntPtr PolicyData;
        internal IntPtr ClientData;
        internal uint UiChoice;
        internal uint RevocationChecks;
        internal uint UnionChoice;
        internal IntPtr UnionPtr;
        internal uint StateAction;
        internal IntPtr State;
        internal IntPtr Url;
        internal uint Flags;
        internal uint UiContext;
        internal IntPtr SignatureSettings;
    }
}
