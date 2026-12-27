using System.IO;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>Only Enterprise, Education and Server editions obey "send no diagnostic data"; Home and Pro do not.</summary>
internal static class WindowsEdition
{
    internal static bool AllowsTelemetryOff => CanTurnTelemetryOff(ReadEditionId());

    internal static bool CanTurnTelemetryOff(string? editionId) =>
        editionId is not null && (editionId.Contains("Enterprise", StringComparison.OrdinalIgnoreCase) ||
                                  editionId.Contains("Education", StringComparison.OrdinalIgnoreCase) ||
                                  editionId.StartsWith("Server", StringComparison.OrdinalIgnoreCase));

    internal static string RequiredDataNote => UiText.Pick(
        "Bu Windows sürümü tanılama verisini tamamen kapatmaya izin vermez: en az (gerekli) veri gönderilmeye devam eder.",
        "This Windows edition cannot turn diagnostic data off completely: the minimum (required) data is still sent.");

    private static string? ReadEditionId()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return key?.GetValue("EditionID") as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
