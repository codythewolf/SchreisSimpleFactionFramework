using System.Diagnostics;
using System.Reflection;
using FactionFramework;
using HarmonyLib;
using Atlas.Api;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class StressProfilingScenarios
{
    private readonly List<object> batchedCutoffs = new();
    // Older service-level profiles intentionally aggregate unpaced fixture batches. The sustained
    // workload uses native ticks and its real interval instead; never substitute this loop there.
    private void DrainUnpacedBilling()
    {
        for (int i = 0; i < 10000; i++)
        {
            if (Mod.Parcels!.TaxScheduler!.Synchronize()) return;
            Assert.True(Eco.BillingMayAdvance, "Use the asynchronous paced workload for a nonzero billing interval.");
        }
        throw new InvalidOperationException("Unpaced fixture billing did not converge.");
    }
    private async Task ProfileBatchedCutoff(string state, long due, List<ITestPlayer> players, BillingProbe probe)
    {
        var timer = Stopwatch.StartNew(); int first = probe.Batches.Count;
        await Queued(state + "/monthly-cutoff", () => RegistryCross(due, requireSettled: false));
        var scope = Eco.PendingBilling?.Scopes.FirstOrDefault(s => s.Kind == "player" && s.Currency == "single");
        Assert.NotNull(scope);
        var payer = players.Single(p => p.Player.PlayerUID == scope.Owner);
        var recipient = players.First(p => p.Player.PlayerUID != scope.Owner);
        long before = Eco.Read().Currency(Eco.Read().LedgerId("player", scope.Owner)!, "single")!.Value;
        await Queued(state + "/billing-locked-payment", () => Assert.False(Eco.Pay(As(payer), "me", "player:" + recipient.Player.PlayerUID, "single", 1).Succeeded));
        await Queued(state + "/billing-unrelated-currency", () => Good(Eco.Pay(As(payer), "me", "player:" + recipient.Player.PlayerUID, "coins", 1)));
        while (Eco.PendingBilling != null || Eco.PendingCutoff != null)
        {
            Assert.True(timer.Elapsed < TimeSpan.FromMinutes(15), "Batched cutoff did not finish.");
            await Queued(state + "/billing-yield", () => Mod.Parcels!.TaxScheduler!.Synchronize());
            if (Eco.PendingBilling != null || Eco.PendingCutoff != null) await World.MeasureTicks(20);
        }
        Assert.True(Mod.Parcels!.TaxScheduler!.Synchronize());
        var batches = probe.Batches.Skip(first).ToArray();
        Assert.NotEmpty(batches); Assert.All(batches, b => Assert.InRange(b.Attempts, 1, 32));
        var selected = batches.Where(b => b.Day == due).ToArray();
        Assert.All(selected.Skip(1), b => Assert.True(b.GapMs >= 999, $"Batch gap {b.GapMs:F2}ms is below the trial interval."));
        batchedCutoffs.Add(new { State = state, Day = due, ElapsedMs = timer.Elapsed.TotalMilliseconds,
            Batches = batches.Length, Attempts = batches.Sum(b => b.Attempts), MaxBatchMs = batches.Max(b => b.Ms),
            RestrictedLedgerCurrencyPairs = probe.Scopes.TryGetValue(due, out var scopes) ? scopes.Count : 0,
            RestrictionsEndedMs = timer.Elapsed.TotalMilliseconds, LocksReleased = Eco.PendingBilling == null,
            ScopeDurations = probe.Scopes[due].Select(s => new { s.Kind, s.Owner, s.Currency,
                DurationMs = Stopwatch.GetElapsedTime(probe.Started[due], probe.Ended[due]).TotalMilliseconds }).ToArray(),
            UnrelatedCurrencySucceeded = true, LockedPaymentRejected = true, BalanceAtProbe = before });
    }

    private sealed class BillingProbe : IDisposable
    {
        public sealed record Sample(long Day, long Attempts, double Ms, double GapMs, BillingPhase Phase, int Thread);
        public readonly List<Sample> Batches = new();
        public readonly Dictionary<long, List<BillingScope>> Scopes = new();
        private readonly Harmony patch = new("ssff.profile.batched-billing");
        private static BillingProbe? current;
        private long lastEnd;
        public readonly Dictionary<long, long> Started = new(), Ended = new();
        public BillingProbe()
        {
            current = this;
            patch.Patch(typeof(EconomyService).GetMethod("ProcessTaxCollections", BindingFlags.NonPublic | BindingFlags.Instance)!,
                prefix: new HarmonyMethod(typeof(BillingProbe).GetMethod(nameof(Before))!),
                postfix: new HarmonyMethod(typeof(BillingProbe).GetMethod(nameof(After))!));
            patch.Patch(typeof(EconomyService).GetMethod("FinishBilling", BindingFlags.NonPublic | BindingFlags.Instance)!,
                prefix: new HarmonyMethod(typeof(BillingProbe).GetMethod(nameof(BeforeFinish))!),
                postfix: new HarmonyMethod(typeof(BillingProbe).GetMethod(nameof(AfterFinish))!));
        }
        public static void Before(EconomyService __instance, out (long Start, long Attempts) __state)
            => __state = (Stopwatch.GetTimestamp(), __instance.PendingBilling?.Attempts ?? 0);
        public static void After(EconomyService __instance, (long Start, long Attempts) __state)
        {
            if (current == null || __instance.PendingBilling is not { } run || run.Attempts <= __state.Attempts) return;
            long end = Stopwatch.GetTimestamp();
            current.Scopes.TryAdd(run.Day, run.Scopes.ToList());
            current.Started.TryAdd(run.Day, end);
            current.Batches.Add(new(run.Day, run.Attempts - __state.Attempts, Stopwatch.GetElapsedTime(__state.Start, end).TotalMilliseconds,
                current.lastEnd == 0 ? 0 : Stopwatch.GetElapsedTime(current.lastEnd, __state.Start).TotalMilliseconds, run.Phase, Environment.CurrentManagedThreadId));
            current.lastEnd = end;
        }
        public static void BeforeFinish(EconomyService __instance, out long? __state) => __state = __instance.PendingBilling?.Day;
        public static void AfterFinish(EconomyService __instance, long? __state)
        {
            if (current != null && __state is long day && __instance.PendingBilling == null && current.Started.ContainsKey(day))
                current.Ended[day] = Stopwatch.GetTimestamp();
        }
        public void Dispose() { patch.UnpatchAll(patch.Id); current = null; }
    }
}