using System.Diagnostics;
using HarmonyLib;
using FactionFramework.EconomyJournal;

namespace EconomyJournalPrototype;

internal sealed class JournalBillingCheckpointProbe : IDisposable
{
    internal sealed record StepWindow(double StartMs, double? EndMs, int ActivePages, int Steps, double MainThreadMs, double MaxStepMs,
        double? FirstRejectionMs, double? LastRejectionMs, int Rejections);
    internal sealed record BillingCall(double StartMs, double BodyMs, bool Succeeded);
    private readonly Harmony hooks = new("ssff.match.billing-checkpoints");
    private static JournalBillingCheckpointProbe? current;
    private readonly long created = Stopwatch.GetTimestamp();
    private readonly List<StepWindow> checkpoints = [];
    private readonly List<BillingCall> attempts = [];
    private readonly List<BillingCall> synchronizations = [];
    private StepWindow? active;

    internal JournalBillingCheckpointProbe()
    {
        current = this;
        Patch(typeof(JournalWriter), nameof(JournalWriter.Begin), postfix: nameof(Begin));
        Patch(typeof(JournalWriter), nameof(JournalWriter.Step), nameof(Before), nameof(Step));
        Patch(typeof(JournalRuntime), "Capacity", finalizer: nameof(Capacity));
        Patch(typeof(JournalBillingBatch), nameof(JournalBillingBatch.Advance), nameof(Before), finalizer: nameof(Attempt));
        Patch(typeof(JournalBillingCalendar), nameof(JournalBillingCalendar.SynchronizeTaxCharges), nameof(Before), finalizer: nameof(Synchronize));
    }

    private void Patch(Type type, string method, string? prefix = null, string? postfix = null, string? finalizer = null)
    {
        HarmonyMethod? Hook(string? name) => name == null ? null : new(typeof(JournalBillingCheckpointProbe), name);
        hooks.Patch(AccessTools.Method(type, method), Hook(prefix), Hook(postfix), finalizer: Hook(finalizer));
    }

    internal double Time(long timestamp) => Stopwatch.GetElapsedTime(created, timestamp).TotalMilliseconds;
    internal object Report() => new { Checkpoints = active == null ? checkpoints.ToArray() : checkpoints.Append(active).ToArray(), Attempts = attempts, Synchronizations = synchronizations };
    internal bool CheckpointRunning => active != null;
    internal int CompletedCheckpoints => checkpoints.Count;

    public static void Begin(JournalWriter __instance)
    {
        if (current is { } probe)
            probe.active = new(probe.Time(Stopwatch.GetTimestamp()), null, __instance.Manifest.JournalPages.Length, 0, 0, 0, null, null, 0);
    }

    public static void Before(out long __state) => __state = Stopwatch.GetTimestamp();

    public static void Step(bool __result, long __state)
    {
        if (current is not { active: { } checkpoint } probe) return;
        long end = Stopwatch.GetTimestamp();
        double elapsed = Stopwatch.GetElapsedTime(__state, end).TotalMilliseconds;
        checkpoint = checkpoint with { Steps = checkpoint.Steps + 1, MainThreadMs = checkpoint.MainThreadMs + elapsed,
            MaxStepMs = Math.Max(checkpoint.MaxStepMs, elapsed) };
        if (__result)
        {
            probe.checkpoints.Add(checkpoint with { EndMs = probe.Time(end) });
            probe.active = null;
        }
        else probe.active = checkpoint;
    }

    public static void Capacity(Exception? __exception)
    {
        if (current is not { active: { } job } probe || __exception?.Message.StartsWith("Checkpoint is catching up", StringComparison.Ordinal) != true)
            return;
        double now = probe.Time(Stopwatch.GetTimestamp());
        probe.active = job with { FirstRejectionMs = job.FirstRejectionMs ?? now, LastRejectionMs = now, Rejections = job.Rejections + 1 };
    }

    public static void Attempt(Exception? __exception, long __state) => current?.Record(current.attempts, __state, __exception == null);
    public static void Synchronize(Exception? __exception, long __state) => current?.Record(current.synchronizations, __state, __exception == null);
    private void Record(List<BillingCall> calls, long start, bool succeeded)
        => calls.Add(new(Time(start), Stopwatch.GetElapsedTime(start).TotalMilliseconds, succeeded));

    public void Dispose() { current = null; hooks.UnpatchAll(hooks.Id); }
}
