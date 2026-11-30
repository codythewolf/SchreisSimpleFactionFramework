using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using FactionFramework;
using HarmonyLib;
using Microsoft.Data.Sqlite;
using Vintagestory.API.Server;
using Vintagestory.Common.Database;

namespace EconomyJournalPrototype;

// The production publication hook still runs. This probe only times the four calls
// inside the native write on the active scratch world's v2 database connection.
internal sealed class PackagedSaveTimingProbe : IDisposable
{
    private static PackagedSaveTimingProbe? active;
    [ThreadStatic] private static Sample? sample;
    private readonly Harmony harmony = new("ssff.atlas.sqlite-timing");
    private readonly IGameDbConnection connection;
    private readonly string output;
    private readonly ConcurrentQueue<Sample> results = new();

    private sealed class Sample(int payloadBytes)
    {
        internal long Started { get; } = Stopwatch.GetTimestamp();
        internal TimeSpan GcBefore { get; } = GC.GetTotalPauseDuration();
        public DateTimeOffset UtcStarted { get; } = DateTimeOffset.UtcNow;
        public int PayloadBytes { get; } = payloadBytes;
        public double MonitorMs { get; set; }
        public double BeginMs { get; set; }
        public double WriteMs { get; set; }
        public double CommitMs { get; set; }
        public double TotalMs { get; set; }
        public double GcPauseMs { get; set; }
        public bool Committed { get; set; }
    }

    internal static PackagedSaveTimingProbe? StartIfEnabled(ICoreServerAPI api)
    {
        string? path = Environment.GetEnvironmentVariable("SSFF_PACKAGED_SAVE_TIMINGS");
        if (string.IsNullOrWhiteSpace(path)) return null;
        var nativeSave = api.ModLoader.GetModSystem<FactionFrameworkModSystem>()?.StartupJournal?.BillingNativeSave;
        if (nativeSave?.Connection is not SQLiteDbConnectionv2)
            throw new InvalidOperationException("This probe requires the packaged journal with a native v2 world database.");
        return new(nativeSave.Connection, path);
    }

    private PackagedSaveTimingProbe(IGameDbConnection connection, string output)
    {
        if (active != null) throw new InvalidOperationException("A native save timing probe is already active.");
        this.connection = connection;
        this.output = output;
        harmony.Patch(AccessTools.Method(typeof(SQLiteDbConnectionv2), nameof(IGameDbConnection.StoreGameData)),
            prefix: new HarmonyMethod(typeof(PackagedSaveTimingProbe), nameof(BeginSave)),
            transpiler: new HarmonyMethod(typeof(PackagedSaveTimingProbe), nameof(Instrument)),
            finalizer: new HarmonyMethod(typeof(PackagedSaveTimingProbe), nameof(EndSave)));
        active = this;
    }

    private static void BeginSave(IGameDbConnection __instance, byte[] __0)
    {
        if (active?.connection == __instance) sample = new(__0.Length);
    }

    private static void EndSave(IGameDbConnection __instance, bool __runOriginal)
    {
        if (active is not { } probe || probe.connection != __instance || sample is not { } write) return;
        sample = null;
        if (!__runOriginal) return;
        write.TotalMs = Elapsed(write.Started);
        write.GcPauseMs = (GC.GetTotalPauseDuration() - write.GcBefore).TotalMilliseconds;
        probe.results.Enqueue(write);
    }

    private static IEnumerable<CodeInstruction> Instrument(IEnumerable<CodeInstruction> instructions)
    {
        var replacements = new Dictionary<string, string>
        {
            [nameof(Monitor.Enter)] = nameof(TimedMonitorEnter),
            [nameof(SqliteConnection.BeginTransaction)] = nameof(TimedBegin),
            [nameof(DbCommand.ExecuteNonQuery)] = nameof(TimedWrite),
            [nameof(DbTransaction.Commit)] = nameof(TimedCommit)
        };
        var modified = instructions.ToArray();
        foreach (var (name, replacement) in replacements)
        {
            var instruction = modified.SingleOrDefault(code => (code.opcode == OpCodes.Call || code.opcode == OpCodes.Callvirt)
                && code.operand is MethodInfo method && method.Name == name)
                ?? throw new InvalidOperationException($"The native v2 metadata write has no {name} call to instrument.");
            instruction.opcode = OpCodes.Call;
            instruction.operand = AccessTools.Method(typeof(PackagedSaveTimingProbe), replacement);
        }
        return modified;
    }

    private static double Elapsed(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    private static void TimedMonitorEnter(object gate, ref bool acquired)
    {
        long start = Stopwatch.GetTimestamp();
        try { Monitor.Enter(gate, ref acquired); }
        finally { if (sample is { } write) write.MonitorMs = Elapsed(start); }
    }

    private static SqliteTransaction TimedBegin(SqliteConnection connection)
    {
        long start = Stopwatch.GetTimestamp();
        try { return connection.BeginTransaction(); }
        finally { if (sample is { } write) write.BeginMs = Elapsed(start); }
    }

    private static int TimedWrite(DbCommand command)
    {
        long start = Stopwatch.GetTimestamp();
        try { return command.ExecuteNonQuery(); }
        finally { if (sample is { } write) write.WriteMs = Elapsed(start); }
    }

    private static void TimedCommit(DbTransaction transaction)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            transaction.Commit();
            if (sample is { } write) write.Committed = true;
        }
        finally { if (sample is { } write) write.CommitMs = Elapsed(start); }
    }

    public void Dispose()
    {
        active = null;
        harmony.UnpatchAll(harmony.Id);
        File.WriteAllText(output, JsonSerializer.Serialize(results.ToArray(), new JsonSerializerOptions { WriteIndented = true }));
    }
}
