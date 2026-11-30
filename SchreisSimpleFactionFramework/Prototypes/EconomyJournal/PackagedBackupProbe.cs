using System.Diagnostics;
using System.Text.Json;
using FactionFramework;
using FactionFramework.EconomyJournal;
using HarmonyLib;
using Microsoft.Data.Sqlite;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Server;
using Xunit;

namespace EconomyJournalPrototype;

internal sealed class PackagedBackupProbe : IDisposable
{
    private static PackagedBackupProbe? active;
    private readonly Harmony harmony = new("ssff.atlas.billing-backup");
    private readonly ICoreServerAPI api;
    private readonly JournalRuntime host;
    private readonly JournalBillingNativeSave save;
    private readonly ChunkServerThread chunks;
    private readonly string filename = "ssff-cutoff-" + Guid.NewGuid().ToString("N") + ".vcdbs";
    private long started;
    private long finished;
    private long committed;
    private long required;
    private int requestsBeforeBackup;
    private int pollsWhileBackup;
    private string? failure;

    internal static PackagedBackupProbe? StartIfEnabled(ICoreServerAPI api)
        => Environment.GetEnvironmentVariable("SSFF_PACKAGED_STORAGE_CASE") == "backup" ? new(api) : null;

    private PackagedBackupProbe(ICoreServerAPI api)
    {
        if (active != null) throw new InvalidOperationException("A native backup probe is active.");
        this.api = api;
        host = api.ModLoader.GetModSystem<FactionFrameworkModSystem>().StartupJournal
            ?? throw new InvalidOperationException("The scratch journal is unavailable.");
        save = host.BillingNativeSave ?? throw new InvalidOperationException("The scratch journal has no native save trigger.");
        chunks = AccessTools.Field(typeof(ServerMain), "chunkThread").GetValue(api.World) as ChunkServerThread
            ?? throw new InvalidOperationException("The scratch world's chunk thread is unavailable.");
        harmony.Patch(AccessTools.Method(typeof(JournalBillingNativeSave), nameof(JournalBillingNativeSave.Poll)),
            prefix: new HarmonyMethod(typeof(PackagedBackupProbe), nameof(Observe)));
        active = this;
    }

    private static void Observe(JournalBillingNativeSave __instance, long? sequence)
    {
        if (active is not { } probe || !ReferenceEquals(__instance, probe.save)) return;
        if (probe.started != 0)
        {
            if (probe.chunks.BackupInProgress)
            {
                probe.pollsWhileBackup++;
                if (probe.save.Requests != probe.requestsBeforeBackup || probe.host.BillingCalendar?.PendingCutoff == null)
                    probe.failure = "Billing requested its save or finished while the native backup was active.";
            }
            else
            {
                if (probe.finished == 0) probe.finished = Stopwatch.GetTimestamp();
                if (probe.committed == 0 && probe.save.Published(probe.required))
                    probe.committed = probe.save.LastWrite!.CommittedAt;
            }
            return;
        }
        if (sequence is not long required || __instance.Published(required) || probe.host.BillingCalendar?.PendingCutoff == null
            || probe.chunks.BackupInProgress || probe.chunks.runOffThreadSaveNow || !((ServerMain)probe.api.World).readyToAutoSave) return;
        probe.required = required;
        probe.requestsBeforeBackup = __instance.Requests;
        probe.started = Stopwatch.GetTimestamp();
        probe.api.ChatCommands.Execute("genbackup", new TextCommandCallingArgs
        {
            Caller = RuntimeFixture.Admin,
            RawArgs = new CmdArgs(probe.filename)
        }, result =>
        {
            if (result.Status != EnumCommandStatus.Success) probe.failure = result.StatusMessage;
        });
        if (probe.chunks.BackupInProgress) probe.pollsWhileBackup++;
        else probe.failure ??= "The native backup command did not start a backup at the publication barrier.";
    }

    internal void Verify()
    {
        Assert.Null(failure);
        Assert.True(started != 0 && finished > started && committed >= finished && pollsWhileBackup > 0,
            "The requested cutoff save must reach SQLite after the overlapping native backup completes.");
        string path = Path.Combine(api.GetOrCreateDataPath("Backups"), filename);
        Assert.True(File.Exists(path), "Expected the engine to create the scratch backup.");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var check = db.CreateCommand();
        check.CommandText = "PRAGMA quick_check";
        Assert.Equal("ok", check.ExecuteScalar());
        string output = Environment.GetEnvironmentVariable("SSFF_MATCHED_OUTPUT")!;
        File.WriteAllText(Path.Combine(output, "native-backup.json"), JsonSerializer.Serialize(new
        {
            BackupBytes = new FileInfo(path).Length, BackupPolls = pollsWhileBackup,
            BackupMs = Stopwatch.GetElapsedTime(started, finished).TotalMilliseconds,
            BackupEndToCommitMs = Stopwatch.GetElapsedTime(finished, committed).TotalMilliseconds,
            PublicationSequence = required
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void Dispose()
    {
        active = null;
        harmony.UnpatchAll(harmony.Id);
    }
}
