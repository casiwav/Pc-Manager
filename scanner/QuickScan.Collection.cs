using System.Collections;
using System.ComponentModel;
using Fosheptic.Wire;

namespace Fosheptic.Scanner;

/// <summary>A thread-safe evidence list. What it holds survives when its collector runs out of time.</summary>
internal sealed class RecordList : IList<Evidence>, IReadOnlyList<Evidence>
{
    private readonly object _gate = new();
    private readonly List<Evidence> _items = [];

    public int Count { get { lock (_gate) return _items.Count; } }
    public bool IsReadOnly => false;
    public Evidence this[int index]
    {
        get { lock (_gate) return _items[index]; }
        set { lock (_gate) _items[index] = value; }
    }

    public void Add(Evidence item) { lock (_gate) _items.Add(item); }
    public void AddRange(IEnumerable<Evidence> items) { lock (_gate) _items.AddRange(items); }
    public void Insert(int index, Evidence item) { lock (_gate) _items.Insert(index, item); }
    public bool Remove(Evidence item) { lock (_gate) return _items.Remove(item); }
    public void RemoveAt(int index) { lock (_gate) _items.RemoveAt(index); }
    public void Clear() { lock (_gate) _items.Clear(); }
    public bool Contains(Evidence item) { lock (_gate) return _items.Contains(item); }
    public int IndexOf(Evidence item) { lock (_gate) return _items.IndexOf(item); }
    public void CopyTo(Evidence[] array, int arrayIndex) { lock (_gate) _items.CopyTo(array, arrayIndex); }
    internal Evidence[] Snapshot() { lock (_gate) return [.. _items]; }
    public IEnumerator<Evidence> GetEnumerator() => ((IEnumerable<Evidence>)Snapshot()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>One collector with its time limits. <see cref="After"/> names an earlier step that must finish first.</summary>
internal sealed record CollectorStep(
    string Id,
    Func<CancellationToken, Task<QuickScan.Collection>> Run,
    TimeSpan Budget,
    TimeSpan? SoftDeadline = null,
    string? After = null);

internal sealed partial class QuickScan
{
    internal const int MaxParallelCollectors = 4;

    internal sealed record Collection(string Status, IReadOnlyList<Evidence> Records, string? Limitation = null, IReadOnlyList<string>? RunningExecutables = null);

    private sealed class CaptureContext(TimeSpan? softDeadline)
    {
        private readonly long _softAt = softDeadline is { } soft ? Environment.TickCount64 + (long)soft.TotalMilliseconds : long.MaxValue;
        private volatile Func<IReadOnlyList<Evidence>>? _partial;
        private readonly List<string> _executables = [];

        internal volatile bool StoppedEarly;

        internal bool SoftExpired
        {
            get
            {
                if (Environment.TickCount64 < _softAt) return false;
                StoppedEarly = true;
                return true;
            }
        }

        internal void Publish(Func<IReadOnlyList<Evidence>> partial) => _partial = partial;
        internal IReadOnlyList<Evidence> Partial() => _partial?.Invoke() ?? [];
        internal void AddExecutable(string path) { lock (_executables) _executables.Add(path); }
        internal IReadOnlyList<string>? Executables() { lock (_executables) return _executables.Count == 0 ? null : [.. _executables]; }
    }

    private static readonly AsyncLocal<CaptureContext?> CurrentCapture = new();

    internal IReadOnlyList<Evidence> GatheredEvidence => _evidence;
    internal IReadOnlyList<CollectorResult> CollectorResults => _collectors;

    /// <summary>A list whose content is kept if the running collector times out.</summary>
    internal static RecordList NewRecords()
    {
        var list = new RecordList();
        CurrentCapture.Value?.Publish(list.Snapshot);
        return list;
    }

    private static void Publish(Func<IReadOnlyList<Evidence>> partial) => CurrentCapture.Value?.Publish(partial);

    /// <summary>True once the collector should stop and return what it has.</summary>
    internal static bool OutOfTime => CurrentCapture.Value?.SoftExpired == true;

    /// <summary>
    /// Runs independent collectors with limited parallelism. Evidence, coverage and progress follow the plan order.
    /// </summary>
    internal async Task RunCollectors(
        IReadOnlyList<CollectorStep> plan,
        Func<int, Task> progress,
        CancellationToken token,
        int maxParallel = MaxParallelCollectors)
    {
        token.ThrowIfCancellationRequested();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var gate = new SemaphoreSlim(maxParallel, maxParallel);
        var tasks = new Dictionary<string, Task<Collection>>(StringComparer.Ordinal);

        async Task<Collection> Start(CollectorStep step, Task<Collection>? dependency)
        {
            if (dependency is not null) await dependency.ConfigureAwait(false);
            await gate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var result = await Capture(step, stop.Token).ConfigureAwait(false);
                // Set before any dependent step starts.
                if (result.RunningExecutables is { } executables)
                {
                    _runningExecutables.Clear();
                    _runningExecutables.UnionWith(executables);
                }
                return result;
            }
            finally { gate.Release(); }
        }

        try
        {
            foreach (var step in plan)
                tasks.Add(step.Id, Start(step, step.After is null ? null : tasks[step.After]));

            foreach (var step in plan)
            {
                var result = await tasks[step.Id];
                token.ThrowIfCancellationRequested();
                _evidence.AddRange(result.Records);
                _collectors.Add(new(step.Id, result.Status, result.Records.Count, result.Limitation));
                await progress(_collectors.Count);
            }
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(tasks.Values).ConfigureAwait(false); }
            catch (Exception) { /* Already reported by the loop above, or cancelled. */ }
            gate.Dispose();
            stop.Dispose();
        }
    }

    private static async Task<Collection> Capture(CollectorStep step, CancellationToken token)
    {
        var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(step.Budget);
        var budgetToken = budget.Token;
        var context = new CaptureContext(step.SoftDeadline);
        var work = Task.Run(() =>
        {
            CurrentCapture.Value = context;
            return step.Run(budgetToken);
        }, token);
        // Dispose only when the work has really ended, so abandoned work keeps seeing the cancelled token.
        _ = work.ContinueWith(t =>
        {
            _ = t.Exception;
            budget.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        Collection Keep(string limitation, string emptyStatus)
        {
            var partial = context.Partial().ToArray();
            return new(partial.Length == 0 ? emptyStatus : "limited", partial, limitation, context.Executables());
        }

        try
        {
            var result = await work.WaitAsync(budgetToken).ConfigureAwait(false);
            // A collector may answer the cancellation by returning what it has; that is still a partial result.
            if (context.StoppedEarly || budgetToken.IsCancellationRequested) return result with { Status = "limited", Limitation = "time_budget" };
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Keep("time_budget", "limited");
        }
        catch (UnauthorizedAccessException)
        {
            return Keep("access_denied", "unavailable");
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 5)
        {
            return Keep("access_denied", "unavailable");
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return Keep("source_error", "unavailable");
        }
    }
}
