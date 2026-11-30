using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using Microsoft.Data.Sqlite;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Common.Database;
using Vintagestory.Server;

namespace FactionFramework.EconomyJournal;

internal enum JournalBillingPublication { SaveImage, NativeAutosave, RequestNativeSave }

internal sealed class JournalBillingSaveRequest
{
    private static readonly long RetryDelay = 15 * Stopwatch.Frequency;
    private long? nextAttempt;

    internal void Poll(long? required, long now, System.Func<long, bool> published, Action request)
    {
        if (required is not { } sequence || published(sequence) || now < nextAttempt) return;
        // Keep the same publication barrier after a skipped or failed save.
        // Throttle further requests even when invoking the engine throws.
        nextAttempt = now + RetryDelay;
        request();
    }
}

// GameWorldSave hands the engine its image. In the verified 1.22.7 engine,
// StoreGameData writes that world's metadata inside a SQLite transaction.
internal sealed class JournalBillingNativeSave : IDisposable
{
    private static readonly object Gates = new();
    private static readonly ConditionalWeakTable<IGameDbConnection, JournalBillingNativeSave> Hosts = new();
    private static readonly Harmony Hook = new("ssff.journal.billing-native-save");
    private static int owners;
    private readonly ICoreServerAPI api;
    private readonly SaveGame save;
    private readonly ServerMain server;
    private readonly ChunkServerThread chunks;
    private readonly string world;
    private readonly bool requestEnabled;
    private readonly JournalBillingSaveRequest requests = new();
    private readonly JournalBillingSaveRequest recoveryRequests = new();
    private Write? lastWrite;
    private byte[]? decodedRoot;
    private JournalSavedRoot? decodedSave;

    internal sealed record Write(byte[] Root, int Count, long CommittedAt, double DatabaseMs);
    internal Write? LastWrite => Volatile.Read(ref lastWrite);
    internal IGameDbConnection Connection { get; }
    internal int Requests { get; private set; }
    internal double LastRequestMs { get; private set; }

    internal JournalBillingNativeSave(ICoreServerAPI api, string world, bool requestEnabled)
    {
        this.api = api;
        this.world = world;
        this.requestEnabled = requestEnabled;
        save = (SaveGame)api.WorldManager.SaveGame;
        server = (ServerMain)api.World;
        chunks = AccessTools.Field(typeof(ServerMain), "chunkThread").GetValue(server) as ChunkServerThread
            ?? throw new InvalidOperationException("Native billing saves require a loaded chunk thread.");
        Connection = WorldConnection(chunks);
        if (save.ModData?.TryGetValue(JournalPersistence.RootKey, out var loaded) == true)
            lastWrite = new(loaded, 0, 0, 0);
        lock (Gates)
        {
            Hosts.Add(Connection, this);
            try
            {
                if (owners == 0)
                {
                    // The thin StoreSaveGame wrapper can be inlined by a warmed engine.
                    PatchWrite(typeof(SQLiteDbConnectionv1));
                    PatchWrite(typeof(SQLiteDbConnectionv2));
                }
                owners++;
            }
            catch { Hosts.Remove(Connection); Hook.UnpatchAll(Hook.Id); throw; }
        }
    }

    private static IGameDbConnection WorldConnection(ChunkServerThread chunks)
    {
        var database = AccessTools.Field(typeof(ChunkServerThread), "gameDatabase").GetValue(chunks) as GameDatabase
            ?? throw new InvalidOperationException("Native billing saves require a loaded world database.");
        return AccessTools.Field(typeof(GameDatabase), "conn").GetValue(database) switch
        {
            SQLiteDbConnectionv1 first => first,
            SQLiteDbConnectionv2 second => second,
            _ => throw new InvalidOperationException("The native world database type is unsupported for billing publication.")
        };
    }

    private static void PatchWrite(Type databaseType) =>
        Hook.Patch(AccessTools.Method(databaseType, nameof(IGameDbConnection.StoreGameData)),
            prefix: new(typeof(JournalBillingNativeSave), nameof(Capture)),
            postfix: new(typeof(JournalBillingNativeSave), nameof(Saved)));

    internal JournalSavedRoot? SavedRoot()
    {
        var root = LastWrite?.Root;
        if (root == null) return null;
        if (!ReferenceEquals(root, decodedRoot))
        {
            decodedSave = new(JournalPersistence.HashBytes(root), JournalPersistence.DecodeManifest(world, root).LastSequence);
            decodedRoot = root;
        }
        return decodedSave;
    }

    internal bool Published(long sequence) => SavedRoot()?.Sequence >= sequence;

    internal byte[]? ReadPersistedPlayer(string uid)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = server.Config.WorldConfig.SaveFileLocation, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 1, Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "select data from playerdata where playeruid = $uid";
        command.Parameters.AddWithValue("$uid", uid);
        return command.ExecuteScalar() as byte[];
    }

    internal void Poll(long? sequence)
    {
        if (requestEnabled && sequence != null && server.readyToAutoSave
            && !Volatile.Read(ref chunks.BackupInProgress) && !Volatile.Read(ref chunks.runOffThreadSaveNow))
            requests.Poll(sequence, Stopwatch.GetTimestamp(), Published, Request);
    }

    internal void PollInventoryRecovery(bool pending)
    {
        if (pending && requestEnabled && server.readyToAutoSave
            && !Volatile.Read(ref chunks.BackupInProgress) && !Volatile.Read(ref chunks.runOffThreadSaveNow))
            recoveryRequests.Poll(0, Stopwatch.GetTimestamp(), _ => false, Request);
    }

    private void Request()
    {
        var started = Stopwatch.GetTimestamp();
        Requests++;
        try
        {
            api.ChatCommands.Execute("autosavenow", new TextCommandCallingArgs
            {
                Caller = new Caller { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] },
                RawArgs = new CmdArgs("")
            }, result =>
            {
                if (result.Status != EnumCommandStatus.Success)
                    api.Logger.Warning("[FactionFramework] Billing save request deferred: " + result.StatusMessage);
            });
        }
        finally { LastRequestMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds; }
    }

    private sealed record CaptureState(JournalBillingNativeSave Owner, byte[] Root, long Started);

    private static void Capture(IGameDbConnection __instance, out CaptureState? __state)
    {
        __state = null;
        if (!Hosts.TryGetValue(__instance, out var owner) || owner.save.ModData == null
            || !owner.save.ModData.TryGetValue(JournalPersistence.RootKey, out var root))
            return;
        __state = new(owner, root, Stopwatch.GetTimestamp());
    }

    private static void Saved(CaptureState? __state, bool __runOriginal)
    {
        if (__state is not { } capture || !__runOriginal) return;
        var owner = capture.Owner;
        var now = Stopwatch.GetTimestamp();
        Volatile.Write(ref owner.lastWrite, new(capture.Root, (owner.LastWrite?.Count ?? 0) + 1, now,
            Stopwatch.GetElapsedTime(capture.Started, now).TotalMilliseconds));
    }

    public void Dispose()
    {
        lock (Gates)
        {
            if (!Hosts.Remove(Connection)) return;
            if (--owners == 0) Hook.UnpatchAll(Hook.Id);
        }
    }
}
