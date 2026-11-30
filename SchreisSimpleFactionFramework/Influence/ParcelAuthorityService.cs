using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class ParcelAuthorityService : IDisposable
{
    private readonly ICoreServerAPI api;
    private readonly FactionService factions;
    private readonly FactionTypeService types;
    private readonly ParcelService parcels;
    private readonly Func<DateTimeOffset> now;
    private bool reconciling, disposed, started;
    private long listener;
    private string? lastFailure;
    public ParcelAuthorityService(ICoreServerAPI api, FactionService factions, FactionTypeService types, ParcelService parcels, Func<DateTimeOffset>? now = null)
    { this.api = api; this.factions = factions; this.types = types; this.parcels = parcels; this.now = now ?? (() => DateTimeOffset.UtcNow); }
    public void Start() => Start(registerRunGame: true);

    internal void Start(bool registerRunGame)
    {
        if (disposed) throw new ObjectDisposedException(nameof(ParcelAuthorityService));
        if (started) return;
        started = true;
        parcels.Authority = this;
        factions.Changed += Check;
        if (registerRunGame) api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, Check);
        listener = api.Event.RegisterGameTickListener(_ => Check(), 15000);
    }
    private void Check()
    {
        if (disposed || !factions.IsLoaded || !parcels.IsLoaded || reconciling) return;
        var result = Reconcile();
        if (!result.Succeeded && result.Message != lastFailure) { api.Logger.Warning("{0}", "[FactionFramework] Territorial authority pending: " + result.Message); lastFailure = result.Message; }
        if (result.Succeeded) lastFailure = null;
    }
    public FactionOperationResult Reconcile()
    {
        if (reconciling) return FactionOperationResult.Success("Authority reconciliation already in progress.");
        reconciling = true;
        try
        {
            var world = parcels.AuthoritySnapshot(); var source = factions.TerritorySnapshot();
            long revision = world.Authority.Revision;
            if (ParcelAuthorityEngine.Reconcile(world.Authority, world.Parcels, source, api.World.Calendar.TotalDays, world.Taxes))
                parcels.CommitAuthority(revision, world.Authority, world.Taxes);
            return FactionOperationResult.Success("Territorial authority synchronized.");
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message); }
        finally { reconciling = false; }
    }
    internal void EnsureReady()
    {
        if (disposed) throw new RecoveryRequiredException("Territorial authority service is stopped.");
        if (reconciling) return;
        for (int i = 0; i < 3; i++)
        {
            var result = Reconcile();
            if (!result.Succeeded) throw new RecoveryRequiredException("Authority synchronization required: " + result.Message);
            if (parcels.AuthoritySnapshot().Authority.SourceSequence == factions.TerritorySnapshot().Sequence) return;
        }
        throw new RecoveryRequiredException("Territorial source kept changing; retry against a stable world.");
    }
    internal void PrepareStore(ParcelWorldData previous, ParcelWorldData candidate, bool synchronization)
    {
        if (candidate.Authority.Revision != previous.Authority.Revision) throw new InvalidOperationException("Parcel/authority changed while this operation was prepared.");
        var source = factions.TerritorySnapshot();
        if (!candidate.Authority.Initialized || candidate.Authority.SourceSequence != source.Sequence
            || candidate.Authority.SourceHash != (source.Events.LastOrDefault()?.Hash ?? new string('0', 64))) throw new InvalidOperationException("Territorial source changed; synchronize authority and request a fresh preview.");
        if (!synchronization)
        { ParcelAuthorityEngine.PrepareMutation(previous, candidate, api.World.Calendar.TotalDays); ValidateAdmissions(previous, candidate); }
        candidate.Authority.Revision = checked(previous.Authority.Revision + 1);
    }
    internal void ValidateAssembly(IReadOnlyList<ParcelRecord> records)
    {
        EnsureReady(); var data = parcels.AuthoritySnapshot().Authority;
        var origins = records.Select(p => data.Parcels[p.Id]).ToList();
        var next = ParcelInfluenceHistory.Update(records[0].Id, records.SelectMany(p => p.Subplots).Select(TerritoryRectangle.From), data.Source, origins, checked(data.Clock + 1), api.World.Calendar.TotalDays);
        ParcelAuthorityEngine.RequireAssemblyJurisdiction(origins, next, data.Source);
    }
    public ParcelAuthorityWorldData Inspect(Caller caller)
    { if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Server administrator privilege required."); EnsureReady(); return parcels.AuthoritySnapshot().Authority; }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        factions.Changed -= Check;
        if (started) api.Event.UnregisterGameTickListener(listener);
        api.Event.PlayerDisconnect -= ClearQuotes; commandQuotes.Clear(); admissions.Clear();
        if (ReferenceEquals(parcels.Authority, this)) parcels.Authority = null;
    }
}

public sealed partial class ParcelService
{
    internal ParcelAuthorityService? Authority { get; set; }
    internal ParcelWorldData AuthoritySnapshot() { RequireLoaded(); return Copy(data); }
    internal void CommitAuthority(long expectedRevision, ParcelAuthorityWorldData authority, ParcelTaxData? taxes = null)
    {
        RequireLoaded();
        if (data.Authority.Revision != expectedRevision) throw new InvalidOperationException("Parcel authority changed during reconciliation.");
        var candidate = Copy(data);
        candidate.Authority = authority.Copy();
        if (taxes != null) candidate.Taxes = taxes;
        Store(candidate, authoritySynchronization: true);
        data = candidate;
    }
}
