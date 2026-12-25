using System.Diagnostics;
using System.IO;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Wire;

namespace Fosheptic.Scanner;

internal sealed partial class QuickScan
{
    private static readonly TimeSpan SignatureBudget = TimeSpan.FromSeconds(5);

    private static readonly HashSet<string> SignedKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".node", ".ocx", ".scr", ".cpl", ".msi"
    };

    // Sources that list files. Others use the related name for something else, or read signatures themselves.
    private static readonly HashSet<string> FileLists = new(StringComparer.Ordinal)
    {
        "user-files", "download-history", "amcache-history", "shimcache-history", "userassist-history", "windows-prefetch", "windows-bam-dam"
    };

    /// <summary>
    /// History sources only know the name of a program. Where the file is still there, its signature is read now, so that
    /// a program such as Steam is not left without an answer.
    /// </summary>
    internal static async Task CheckLeftSignatures(List<Evidence> evidence, Func<string, (string Status, string? Signer)> check, TimeSpan budget, CancellationToken token)
    {
        var open = evidence
            .Select((item, index) => (Item: item, Index: index))
            .Where(e => NeedsSignature(e.Item))
            .GroupBy(e => e.Item.FullPath!, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (open.Length == 0) return;

        var clock = Stopwatch.StartNew();
        var answers = new (string Status, string? Signer)?[open.Length];
        await Parallel.ForAsync(0, open.Length, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, (i, _) =>
        {
            if (clock.Elapsed < budget && File.Exists(open[i].Key)) answers[i] = check(open[i].Key);
            return ValueTask.CompletedTask;
        });

        for (var i = 0; i < open.Length; i++)
        {
            if (answers[i] is not { } answer || answer.Status == "unavailable") continue;
            foreach (var (item, index) in open[i])
            {
                // What a history source wrote down as the publisher is a claim; the signer is the proof and replaces it.
                evidence[index] = item with
                {
                    Signature = answer.Status,
                    RelatedName = answer.Status == "trusted-offline" ? answer.Signer : item.RelatedName
                };
            }
        }
    }

    private static bool NeedsSignature(Evidence item) =>
        item.Signature is null && FileLists.Contains(item.Source) &&
        item.Value is not ("binary-heuristic-match" or "packed-unsigned-binary" or "signed-binary-patched" or "dll-hijack-proxy" or "pe-risky-imports") &&
        item.FullPath is { Length: > 3 and <= 512 } path && path[1] == ':' &&
        SignedKinds.Contains(Path.GetExtension(path)) && !FileTrust.IsWindowsSystemDirectoryPath(path);
}
