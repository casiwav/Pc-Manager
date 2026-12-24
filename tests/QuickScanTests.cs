using Fosheptic.Scanner;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Wire;

namespace Fosheptic.Tests;

public sealed class QuickScanTests
{
    [Fact]
    public void Extended_scope_has_20_unique_collectors_with_titles_and_status_labels()
    {
        Assert.Equal(20, Scope.ExtendedCollectors.Count);
        Assert.Equal(20, Scope.ExtendedCollectors.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(18, Scope.ForensicCollectors.Count);

        foreach (var id in Scope.ExtendedCollectors)
        {
            var title = EvidenceAnalysis.TitleFor(id);
            Assert.False(string.IsNullOrWhiteSpace(title));
            Assert.NotEqual(id, title);
        }

        foreach (var status in new[] { "collected", "limited", "absent", "restricted", "unavailable" })
        {
            Assert.False(string.IsNullOrWhiteSpace(EvidenceAnalysis.StatusLabel(status)));
        }
    }

    [Fact]
    public async Task Collect_respects_cancellation_token()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var scan = new QuickScan();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => scan.Collect(_ => Task.CompletedTask, cts.Token));
    }

    [Fact]
    public void Collector_plan_matches_the_scope_and_only_files_wait_for_processes()
    {
        var plan = new QuickScan().CollectorPlan();

        Assert.Equal(Scope.ExtendedCollectors, plan.Select(s => s.Id));
        Assert.Equal("windows-processes", Assert.Single(plan, s => s.After is not null).After);
        Assert.All(plan, s => Assert.True(s.SoftDeadline is null || s.SoftDeadline < s.Budget));
    }

}
