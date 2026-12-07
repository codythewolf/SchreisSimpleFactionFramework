using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Server;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed partial class ParcelService
{
    public const string DataKey = "schreissimplefactions:parceldata";
    private readonly ICoreServerAPI api;
    private ParcelWorldData data = new();
    public bool IsLoaded { get; private set; }
    internal bool IsApiReadable => IsLoaded && !rollbackFaults.ContainsKey("world-register");
    internal IReadOnlyList<ParcelRecord>? MapParcels => IsApiReadable ? data.Parcels : null;
    public string? LoadError { get; private set; }
    internal ParcelBoundaryHighlight BoundaryHighlight { get; }
    internal ParcelFenceSurvey FenceSurvey { get; }
    private readonly ParcelNativeProtection protection;
    private readonly FactionService? factions;
    private bool protectionInitialized;
    private bool reconciling;
    private bool storingRegister;
    private string lastSyncReport = "";
    private readonly Dictionary<string, string> rollbackFaults = new();
    private readonly HashSet<string> issuedAliases = new(StringComparer.Ordinal);
    internal string NewAliasedId(string kind)
    {
        string id;
        do { id = Guid.NewGuid().ToString("N"); }
        while (!issuedAliases.Add(RecordAlias.Format(kind, id)));
        return id;
    }

    internal System.Func<Caller, string>? HeldParcelReference { get; set; }
    public string ResolveReference(Caller caller, string reference) => reference != "@held" ? reference
        : HeldParcelReference?.Invoke(caller) ?? throw new InvalidOperationException("Held parcel-document lookup is unavailable.");
    public ParcelRecord Find(Caller caller, string reference) => Find(ResolveReference(caller, reference));
    public ParcelService(ICoreServerAPI api, ILandClaimAPI? nativeClaims = null, FactionService? factions = null)
    {
        this.api = api;
        this.factions = factions;
        BoundaryHighlight = new(api);
        FenceSurvey = new(api);
        protection = new ParcelNativeProtection(api, nativeClaims ?? api.World.Claims);
        if (factions != null) protection.MutationScope = factions.TerritoryGate.Projection;
    }
    private void EnsureProtection()
    {
        RequireLoaded();
        if (!storingRegister) TaxScheduler?.Synchronize();
        Authority?.EnsureReady();
        if (!protectionInitialized && !reconciling) ReconcileProtection();
    }
    public void ReconcileAtStartup() => ReconcileProtection();
    public FactionOperationResult ReconcileProtection()
    {
        if (!IsLoaded) return FactionOperationResult.Error("Parcel register is unavailable. " + LoadError);
        if (rollbackFaults.ContainsKey("world-register")) return FactionOperationResult.Error("World-register rollback requires administrator review.");
        if (reconciling) return FactionOperationResult.Error("Parcel protection reconciliation is already running.");
        reconciling = true;
        var issues = new List<string>();
        try
        {
            foreach (string id in data.Parcels.Select(p => p.Id).ToArray())
            {
                if (rollbackFaults.ContainsKey("world-register"))
                { issues.Add("World-register rollback requires administrator review."); break; }
                try
                {
                    var parcel = data.Parcels.Single(p => p.Id == id);
                    if (rollbackFaults.TryGetValue(id, out var fault)) throw new InvalidOperationException(fault);
                    if (!parcel.IsDraft && !parcel.NativeProtectionLinked)
                    {
                        var candidate = Copy(data);
                        var migrating = candidate.Parcels.Single(p => p.Id == id);
                        protection.InstallInitial(migrating, () => Store(candidate)); data = candidate;
                        LogCommittedChange($"Linked native protection to parcel '{migrating.Name}' ({migrating.Id}).");
                    }
                    else protection.CheckCurrent(parcel);
                    parcel = data.Parcels.Single(p => p.Id == id);
                    if (!parcel.IsDraft && parcel.OwnerKind != "unowned")
                    {
                        string? access = ResolveOwnerAccess(parcel.OwnerKind, parcel.OwnerId);
                        if (access != parcel.NativeOwnerAccessUid || !SameAccess(ResolveInteractionAccess(parcel), parcel.NativeInteractionAccess))
                        {
                            var refreshed = Copy(data);
                            var next = refreshed.Parcels.Single(p => p.Id == id);
                            next.NativeOwnerAccessUid = access;
                            next.NativeInteractionAccess = ResolveInteractionAccess(next);
                            Validate(refreshed); CommitProjection(parcel, next, refreshed);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (OperationRollbackException.ContainsRollback(ex)) rollbackFaults[id] = ex.Message;
                    issues.Add($"{data.Parcels.Single(p => p.Id == id).Name} ({id}): {ex.Message}");
                }
            }
            issues.AddRange(protection.Orphans(data.Parcels));
            protectionInitialized = true;
            string report = issues.Count == 0 ? "Parcel native protection synchronized."
                : "Parcel protection requires administrator review:\n" + string.Join("\n", issues);
            if (issues.Count > 0 && report != lastSyncReport) api.Logger.Warning("[FactionFramework] " + report);
            lastSyncReport = report;
            return issues.Count == 0 ? FactionOperationResult.Success(report) : FactionOperationResult.Error(report);
        }
        finally { reconciling = false; }
    }
    public string ProtectionStatus(string parcelId)
    {
        EnsureProtection();
        var parcel = data.Parcels.Single(p => p.Id == parcelId);
        try
        {
            if (rollbackFaults.TryGetValue(parcelId, out var fault)) throw new InvalidOperationException(fault);
            protection.CheckCurrent(parcel);
            if (!parcel.IsDraft && !parcel.NativeProtectionLinked) throw new InvalidOperationException("Native link was not activated.");
            if (!parcel.IsDraft && parcel.OwnerKind != "unowned" && (ResolveOwnerAccess(parcel.OwnerKind, parcel.OwnerId) != parcel.NativeOwnerAccessUid || !SameAccess(ResolveInteractionAccess(parcel), parcel.NativeInteractionAccess)))
                throw new InvalidOperationException("Owner access update is pending. Run /parcel sync.");
            return parcel.IsDraft ? "none (draft)" : parcel.OwnerKind == "unowned" ? "active (unowned: traverse only)" : parcel.PrivilegeRules.Count == 0 ? "active (owner only)" : "active (parcel rules)";
        }
        catch (Exception ex) { return "blocked: " + ex.Message; }
    }
    private void RequireEditable(string parcelId)
    {
        var parcel = Find(parcelId);
        if (parcel.OwnerKind == "faction") FactionAuthorization.RequireAvailable(OwningFaction(parcel));
        string status = ProtectionStatus(parcelId);
        if (status.StartsWith("blocked:", StringComparison.Ordinal)) throw new InvalidOperationException(status);
    }
    private void CommitProjection(ParcelRecord? previous, ParcelRecord next, ParcelWorldData candidate)
    {
        RequireLoaded();
        try { protection.Apply(previous, next, () => Store(candidate)); data = candidate; }
        catch (Exception ex)
        {
            if (OperationRollbackException.ContainsRollback(ex)) rollbackFaults[next.Id] = ex.Message;
            throw;
        }
    }
    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    private void RequireLoaded()
    {
        if (!IsLoaded) throw new InvalidOperationException("Parcel register is unavailable. " + LoadError);
        if (rollbackFaults.ContainsKey("world-register")) throw new RecoveryRequiredException("World-register rollback requires administrator review before further operations.");
    }
    private FactionOperationResult MutationFailure(string rejected, Exception error) => RecoveryRequiredException.Contains(error)
        ? FactionOperationResult.RecoveryRequired("Parcel outcome requires administrator review: " + error.Message)
        : FactionOperationResult.Error(rejected + ": " + error.Message);
    public ParcelWorldData Snapshot()
    {
        EnsureProtection();
        var snapshot = Copy(data);
        snapshot.Taxes.SettledCycles = ReadSettledTaxCycles();
        snapshot.Taxes.DissolvedBills = ReadDissolvedTaxBills();
        return snapshot;
    }
    public void Load()
    {
        IsLoaded = false; LoadError = null; protectionInitialized = false; rollbackFaults.Clear();
        try
        {
            var bytes = api.WorldManager.SaveGame.GetData(DataKey);
            var candidate = bytes == null ? new ParcelWorldData()
                : JsonSerializer.Deserialize<ParcelWorldData>(bytes) ?? throw new InvalidOperationException("Saved parcel register was null.");
            Validate(candidate, authorityReady: true);
            bool aliasesInitialized = false;
            foreach (var parcel in candidate.Parcels) aliasesInitialized |= parcel.InitializeSubplotAliases();
            if (bytes != null && aliasesInitialized)
                WorldRegisterCommit.Store(api, DataKey, JsonSerializer.SerializeToUtf8Bytes(candidate), bytes);
            data = candidate; IsLoaded = true;
        }
        catch (Exception ex)
        { LoadError = ex.Message; api.Logger.Error("[FactionFramework] Parcel register unavailable; saved data preserved: " + ex.Message); }
    }
    public void Save()
    {
        if (!IsLoaded || rollbackFaults.ContainsKey("world-register")) return;
        try
        {
            if (!data.Authority.Initialized) Authority?.EnsureReady();
            bool observed = TaxScheduler?.ObserveAtWorldSave() == true && (HasActiveTaxPolicies
                || factions?.TracksMembershipTaxClock == true || factions?.TracksInfluenceUpkeep == true);
            ReconcileProtection();
            var candidate = observed ? Copy(data) : data;
            if (observed) candidate.Taxes.RecordCalendarObservation(api.World.Calendar.TotalDays, api.World.Calendar.HoursPerDay);
            Validate(candidate);
            Store(candidate, taxWrite: observed);
            data = candidate;
        }
        catch (Exception ex) { api.Logger.Error("[FactionFramework] Could not save parcel register: " + ex.Message); }
    }
    private void Store(ParcelWorldData candidate, bool authoritySynchronization = false, bool taxWrite = false,
        Action<ParcelWorldData>? prepareTaxRestructuring = null)
    {
        if (storingRegister) throw new InvalidOperationException("A parcel register write is already in progress.");
        if (rollbackFaults.ContainsKey("world-register")) throw new RecoveryRequiredException("World-register rollback requires administrator review before further writes.");
        if (candidate.Taxes.Revision != data.Taxes.Revision)
            throw new InvalidOperationException("Parcel tax data changed while the operation was prepared.");
        RequireBillingParcelChanges(candidate);
        var prepared = Copy(candidate);
        Authority?.PrepareStore(data, prepared, authoritySynchronization);
        prepareTaxRestructuring?.Invoke(prepared);
        ProtectJournalPendingTaxPayments(prepared);
        if (prepared.Taxes.Cycles.Count > 0) ObserveTaxEligibility(prepared, authoritySynchronization);
        if (taxWrite || prepared.Taxes.ClosedCycles.Count != data.Taxes.ClosedCycles.Count
            || prepared.Taxes.Releases.Count != data.Taxes.Releases.Count
            || prepared.Taxes.Transfers.Count != data.Taxes.Transfers.Count)
            prepared.Taxes.Revision = checked(prepared.Taxes.Revision + 1);
        prepared.Authority.Seal(api.World.Calendar.TotalDays);
        Validate(prepared, authorityReady: true);
        try
        {
            storingRegister = true;
            WorldRegisterCommit.Store(api, DataKey, JsonSerializer.SerializeToUtf8Bytes(prepared), JsonSerializer.SerializeToUtf8Bytes(data));
            candidate.Authority = prepared.Authority;
            candidate.Taxes = prepared.Taxes;
        }
        catch (Exception ex) when (RecoveryRequiredException.Contains(ex))
        { rollbackFaults["world-register"] = ex.Message; throw; }
        finally { storingRegister = false; }
    }
    private void ObserveTaxEligibility(ParcelWorldData candidate, bool authoritySynchronization)
    {
        if (!candidate.Authority.Initialized) return;
        foreach (var parcel in candidate.Parcels)
        {
            if (!candidate.Authority.Parcels.TryGetValue(parcel.Id, out var state)
                || !data.Authority.Parcels.TryGetValue(parcel.Id, out var previous))
                continue;
            if (!state.Shape.SequenceEqual(previous.Shape))
            {
                if (authoritySynchronization || !RecordTaxBoundary(candidate, parcel, previous, state))
                    continue; // Other geometry changes require their own footprint transition.
            }
            var authority = ParcelAuthorityResolver.Resolve(state, candidate.Authority.Source, updateChoice: false);
            candidate.Taxes.ObserveEligibility(parcel, authority.GovernorId, api.World.Calendar.TotalDays);
        }
    }

    private bool RecordTaxBoundary(ParcelWorldData candidate, ParcelRecord parcel, ParcelTerritorialState previous,
        ParcelTerritorialState state)
    {
        var oldParcel = data.Parcels.Single(p => p.Id == parcel.Id);
        var boundary = parcel.BoundaryHistory.LastOrDefault(e => !oldParcel.BoundaryHistory.Any(old => old.Id == e.Id));
        if (boundary == null) return false;
        bool expansion = boundary.Operation == "expansion";
        if ((expansion ? TerritoryGeometry.Subtract(previous.Shape, state.Shape)
            : TerritoryGeometry.Subtract(state.Shape, previous.Shape)).Count != 0)
            return false;

        var footprint = candidate.Authority.Events.Skip(data.Authority.Events.Count)
            .Single(e => e.Action == "parcel-footprint" && e.ReferenceId == parcel.Id);
        // Admission can select a governor after the authority engine first records the footprint.
        // Record the final state before the audit seal is committed.
        footprint.Details = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["Mode"] = "continuous",
            [expansion ? "TaxExpansionOperationId" : "TaxReleaseOperationId"] = boundary.Id,
            ["Before"] = new[] { previous },
            ["After"] = state,
            ["AuthorityClock"] = candidate.Authority.Clock
        });
        return true;
    }
    private void Validate(ParcelWorldData candidate, bool authorityReady = false) => candidate.Validate(api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ, validateAuthority: authorityReady);
    public void ValidateSelection(int dimensionId, IReadOnlyList<ParcelSubplot> subplots, string? exceptParcelId = null)
    {
        EnsureProtection();
        if (exceptParcelId != null) RequireEditable(exceptParcelId);
        if (dimensionId != 0) throw new InvalidOperationException("Parcel registration currently supports the main world only.");
        ParcelWorldData.ValidateGeometry(subplots, api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ);
        foreach (var parcel in data.Parcels)
            if (parcel.Id != exceptParcelId && parcel.DimensionId == dimensionId && subplots.Any(s => parcel.Subplots.Any(s.Overlaps)))
                throw new InvalidOperationException($"Selection overlaps registered parcel '{parcel.Name}' ({parcel.Id}).");
        var projected = new ParcelRecord { Id = exceptParcelId ?? Guid.NewGuid().ToString("N"), Name = "selection", Subplots = subplots.ToList() };
        var exclude = exceptParcelId == null ? null : protection.Linked(exceptParcelId).SingleOrDefault();
        protection.CheckFree(protection.Project(projected), exclude);
    }
    public ParcelRecord Find(string reference)
    {
        EnsureProtection();
        var parcel = ReadParcel(reference) ?? throw new InvalidOperationException("Unknown parcel name or ID.");
        return Copy(parcel);
    }
    public ParcelRecord? At(int dimensionId, int x, int z)
    {
        EnsureProtection();
        var parcel = ReadParcelAt(dimensionId, x, z);
        return parcel == null ? null : Copy(parcel);
    }
    // Registered geometry reads bypass runtime reconciliation. Callers project or copy the result.
    internal ParcelRecord? ReadParcel(string reference) => data.Parcels.FirstOrDefault(p => p.Id == reference)
        ?? data.Parcels.FirstOrDefault(p => p.Name.Equals(reference, StringComparison.OrdinalIgnoreCase));
    internal ParcelRecord? ReadParcelAt(int dimensionId, int x, int z)
        => data.Parcels.FirstOrDefault(p => p.DimensionId == dimensionId && p.Subplots.Any(s => s.Contains(x, z)));

    internal string ToggleBoundaryHighlight(IServerPlayer player, Caller caller, string? reference)
    {
        if (reference == null && BoundaryHighlight.HideRegistered(player)) return "Parcel boundaries hidden.";

        RequireLoaded();
        var position = player.Entity.Pos.AsBlockPos;
        var parcel = reference == null ? ReadParcelAt(position.dimension, position.X, position.Z)
            : ReadParcel(ResolveReference(caller, reference));
        if (parcel == null) throw new InvalidOperationException(reference == null
            ? "No registered parcel at this location. Use /parcel bounds <parcel> to show a parcel by name or ID."
            : "Unknown parcel name or ID.");
        return BoundaryHighlight.ToggleRegistered(player, parcel, position);
    }

    internal void RefreshBoundaryHighlights() => BoundaryHighlight.RefreshRegistered(
        id => IsApiReadable ? data.Parcels.FirstOrDefault(p => p.Id == id) : null);

    public FactionOperationResult CheckFactionRemoval(string factionId)
    {
        if (!IsLoaded) return FactionOperationResult.Error("Parcel register must be available before faction dissolution.");
        if (data.CurrencyCredits.Any(c => c.RecipientKind == "faction" && c.RecipientUid == factionId && c.PayoutState != "paid")) return FactionOperationResult.Error("Settle pending faction sale proceeds before dissolution.");
        var owned = data.Parcels.Where(p => p.OwnerKind == "faction" && p.OwnerId == factionId).ToList();
        return owned.Count == 0 ? FactionOperationResult.Success("No owned parcels.")
            : FactionOperationResult.Error("Transfer faction-owned parcels before dissolution: " + string.Join(", ", owned.Select(p => p.Name)) + ".");
    }
    public string? ResolveOwnerAccess(string kind, string? ownerId)
    {
        ParcelWorldData.ValidateOwner(kind, ownerId);
        if (kind != "faction") return kind == "player" ? ownerId : null;
        var faction = factions?.ParcelOwnerRecord(ownerId)
            ?? throw new InvalidOperationException("The owning faction is unavailable.");
        if (faction.RemovalPending) throw new InvalidOperationException("The owning faction is pending dissolution.");
        return faction.LeaderUid;
    }
    public string OwnerDescription(ParcelRecord parcel) => OwnerDescription(parcel.OwnerKind, parcel.OwnerId);

    internal string OwnerDescription(string kind, string? ownerId)
    {
        if (kind == "unowned") return "unowned";
        if (kind == "player") return $"player: {PlayerDisplayName.Resolve(api, ownerId)}";
        string? name = factions?.ParcelOwnerRecord(ownerId)?.Name;
        return $"{kind}: {name ?? ownerId} (ID={ownerId})";
    }
    internal static string Fingerprint(ParcelRecord parcel)
    {
        // Online membership synchronization changes this projection without changing the agreement.
        // Subplot references are resolved to stable IDs before quoting; alias backfill does not change terms.
        var snapshot = JsonSerializer.SerializeToNode(parcel)!;
        snapshot.AsObject().Remove(nameof(ParcelRecord.NativeInteractionAccess));
        snapshot.AsObject().Remove(nameof(ParcelRecord.SubplotAliases));
        return snapshot.ToJsonString();
    }
    internal FactionOperationResult TransferOwnership(string parcelId, string expected, string kind, string? ownerId, string? accessUid,
        string actorUid, string expectedTaxes, string? purchaseTransactionId = null, ParcelGiftEvidence? gift = null,
        CurrencyCredit? saleCredit = null, string? administratorToken = null, ParcelJournalReceipt? journalReceipt = null)
    {
        bool committed = false;
        try
        {
            if (journalReceipt != null && (gift != null || saleCredit != null || administratorToken != null))
                throw new InvalidOperationException("Journal ownership receipts cannot share a legacy transfer/payment case.");
            if (gift != null)
            {
                gift.Validate(); RequireLoaded();
                if (purchaseTransactionId != null || data.Parcels.Any(p => p.OwnershipHistory.Any(h => h.Gift?.OfferId == gift.OfferId)))
                    throw new InvalidOperationException("Invalid or already completed gift transfer.");
            }
            if (purchaseTransactionId != null && (!Guid.TryParseExact(purchaseTransactionId, "N", out _) || HasCompletedPurchaseTransaction(purchaseTransactionId)))
                throw new InvalidOperationException("Invalid or already completed purchase transaction.");
            var previous = Find(parcelId);
            RequireEditable(parcelId);
            if (previous.IsDraft) throw new InvalidOperationException("Confirm parcel boundaries before assigning ownership.");
            if (Fingerprint(previous) != expected) throw new InvalidOperationException("Parcel changed after preview. Request a new preview.");
            if (previous.OwnerKind == kind && previous.OwnerId == ownerId) throw new InvalidOperationException("The parcel already has this owner.");
            if (ResolveOwnerAccess(kind, ownerId) != accessUid) throw new InvalidOperationException("Recipient leadership changed. Request a new preview.");
            if (saleCredit != null)
            {
                saleCredit.Validate();
                if (gift != null || purchaseTransactionId != saleCredit.Id || saleCredit.ParcelId != parcelId || previous.OwnerKind != saleCredit.RecipientKind
                    || previous.OwnerId != saleCredit.RecipientUid || actorUid != saleCredit.BuyerUid || previous.SaleOffer?.Id != saleCredit.ListingId
                    || previous.SaleOffer.Price.CurrencyId != saleCredit.CurrencyTag || previous.SaleOffer.Price.BaseUnits != saleCredit.BaseUnits)
                    throw new InvalidOperationException("Sale credit does not match the listing or buyer.");
            }
            var candidate = Copy(data);
            var next = candidate.Parcels.Single(p => p.Id == parcelId);
            double day = api.World.Calendar.TotalDays;
            var taxes = candidate.Taxes.PreviewTransfer(parcelId, kind, ownerId, day, ReadSettledTaxCycles(), ReadDissolvedTaxBills());
            CheckTaxTransferStamp(taxes, expectedTaxes);
            candidate.Taxes.RecordTransfer(previous, kind, ownerId, actorUid, day, administratorToken, taxes);
            if (saleCredit != null) candidate.CurrencyCredits.Add(Copy(saleCredit));
            var defaultPolicy = AssignRecipient(candidate, next, kind, ownerId, accessUid, actorUid, purchaseTransactionId);
            if (journalReceipt != null) CompleteJournalTransfer(candidate, purchaseTransactionId ?? throw new InvalidOperationException("Missing journal purchase ID."), journalReceipt);
            if (gift != null) next.OwnershipHistory[^1].Gift = Copy(gift);
            // Fresh projection clears old grants before applying the recipient's copied default policy.
            Validate(candidate); CommitProjection(previous, next, candidate); committed = true;
            if (administratorToken != null && accessUid != null
                && api.Server.Players.FirstOrDefault(p => p.PlayerUID == accessUid && p.ConnectionState == EnumClientState.Playing) is { } recipient)
                DeliverTaxTransferNotices(recipient);
            DeliverUpcomingTaxReminders(parcelId: parcelId);
            api.Logger.Notification($"[FactionFramework] Parcel ownership transferred: parcel={parcelId}; from={previous.OwnerKind}/{previous.OwnerId}; to={kind}/{ownerId}; actor={actorUid}; game day={api.World.Calendar.TotalDays}.");
            return FactionOperationResult.Success($"Ownership of '{next.Name}' assigned to {OwnerDescription(next)}. Access reset to "
                + (kind == "unowned" ? "public traversal only." : defaultPolicy == null ? "owner only, including traversal-enabled doors." : "recipient default policy: " + defaultPolicy.Name + "."));
        }
        catch (Exception ex)
        {
            if (gift != null && IsLoaded && data.Parcels.Any(p => p.Id == parcelId && p.OwnershipHistory.Any(h => h.Gift?.OfferId == gift.OfferId)))
                return FactionOperationResult.Success("Parcel gift ownership committed; check the server log for follow-up diagnostics.");
            if (purchaseTransactionId != null && IsLoaded && data.CompletedPurchaseTransactionIds.Contains(purchaseTransactionId))
                return FactionOperationResult.Success("Parcel purchase ownership committed; check the server log for follow-up diagnostics.");
            if (committed) return FactionOperationResult.Success("Parcel ownership committed; check the server log for follow-up diagnostics.");
            return MutationFailure("Parcel transfer rejected", ex);
        }
    }
    // Deny stale native grants while a leadership projection awaits retry. Never grant through a foreign claim.
    public EnumWorldAccessResponse CheckOwnerAccess(IPlayer player, BlockSelection selection, EnumBlockAccessFlags flags,
        ref string claimant, LandClaim claim, EnumWorldAccessResponse response)
    {
        if (selection?.Position == null || response != EnumWorldAccessResponse.Granted) return response;
        if (IsLoaded && data.Parcels.Count == 0 && rollbackFaults.Count == 0 && api.World.Claims.All.Count == 0) return response;
        var pos = selection.Position;
        var selectedBlock = api.World.BlockAccessor.GetBlock(pos);
        pos = selectedBlock.GetInterface<IMultiblockOffset>(api.World, pos)?.GetControlBlockPos(pos) ?? pos;
        var parcel = data.Parcels.FirstOrDefault(p => p.DimensionId == pos.dimension && p.Subplots.Any(s => s.Contains(pos.X, pos.Z)));
        var nativeAt = parcel == null || rollbackFaults.Count > 0 ? api.World.Claims.Get(pos) ?? Array.Empty<LandClaim>() : Array.Empty<LandClaim>();
        bool rollbackBlocked = (parcel != null && rollbackFaults.ContainsKey(parcel.Id)) || nativeAt.Any(c => ParcelNativeProtection.IsManaged(c)
            && (rollbackFaults.ContainsKey(c.Description.Substring(ParcelNativeProtection.MarkerPrefix.Length))
                || !data.Parcels.Any(p => c.Description == ParcelNativeProtection.Marker(p.Id))));
        if (IsLoaded && parcel == null && !rollbackBlocked) return response;
        if (!IsLoaded && !(api.World.Claims.Get(pos) ?? Array.Empty<LandClaim>()).Any(ParcelNativeProtection.IsManaged)) return response;
        if (player.WorldData.CurrentGameMode == EnumGameMode.Creative && (player.Role.PrivilegeLevel > 1
            || player.HasPrivilege((flags & EnumBlockAccessFlags.BuildOrBreak) != 0 ? Privilege.buildblockseverywhere : Privilege.useblockseverywhere))) return response;
        if (rollbackBlocked) { claimant = parcel?.Name ?? "Parcel rollback requires review"; return EnumWorldAccessResponse.LandClaimed; }
        if (IsLoaded && parcel?.OwnerKind == "unowned")
        {
            var required = flags;
            if (flags == EnumBlockAccessFlags.Use && selectedBlock.GetInterface<IClaimTraverseable>(api.World, pos)?.AllowTraverse() == true)
                required = EnumBlockAccessFlags.Traverse;
            if (required == EnumBlockAccessFlags.None || (ParcelPolicies.Flags(ParcelInteractionScope.Traverse) & required) == required) return response;
            claimant = parcel.Name;
            return EnumWorldAccessResponse.LandClaimed;
        }
        try
        {
            if (IsLoaded && parcel != null)
            {
                if (ResolveOwnerAccess(parcel.OwnerKind, parcel.OwnerId) == player.PlayerUID) return response;
                var scope = CurrentInteraction(parcel, player.PlayerUID);
                var required = flags;
                if (flags == EnumBlockAccessFlags.Use)
                {
                    if (api.World.BlockAccessor.GetBlock(pos).GetInterface<IClaimTraverseable>(api.World, pos)?.AllowTraverse() == true)
                        required = EnumBlockAccessFlags.Traverse;
                }
                if (required != EnumBlockAccessFlags.None && (ParcelPolicies.Flags(scope) & required) == required) return response;
            }
        }
        catch { /* Faction data unavailable: retain protection. */ }
        claimant = parcel?.Name ?? "Parcel register unavailable";
        return EnumWorldAccessResponse.LandClaimed;
    }
    public FactionOperationResult Create(string? name, int dimensionId, string actorUid, out ParcelRecord? created)
    {
        created = null;
        try
        {
            EnsureProtection();
            if (dimensionId != 0) throw new InvalidOperationException("Parcel creation currently supports the main world only.");
            if (name == null)
            {
                var names = new HashSet<string>(data.Parcels.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
                int index = 1;
                while (names.Contains("Parcel " + index)) index = checked(index + 1);
                name = "Parcel " + index;
            }
            name = ParcelWorldData.ValidateName(name);
            var candidate = Copy(data);
            double day = api.World.Calendar.TotalDays;
            var record = new ParcelRecord
            {
                Id = Guid.NewGuid().ToString("N"), Name = name, DimensionId = dimensionId, CreatedGameTotalDays = day,
                SubplotAliases = new(),
                OwnershipHistory = new() { new() { ActorUid = actorUid, GameTotalDays = day } }
            };
            candidate.Parcels.Add(record); Validate(candidate); Store(candidate); data = candidate;
            created = Copy(record);
            LogCommittedChange($"Created unowned draft parcel '{record.Name}' ({record.Id}); actor={actorUid}; game day={day}.");
            return FactionOperationResult.Success($"Created unowned parcel '{record.Name}' ({record.Id}). Draft: no confirmed boundaries yet. Add boundaries with /parcel addsubplot start.");
        }
        catch (Exception ex) { return MutationFailure("Parcel creation rejected", ex); }
    }
    internal void LogCommittedChange(string message)
    {
        try { api.Logger.Notification("[FactionFramework] {0}", message); }
        catch { /* Log subscribers cannot change the result of a committed parcel update. */ }
    }

    public void ValidateSubplot(string parcelId, ParcelSubplot subplot)
    {
        var parcel = Find(parcelId);
        ValidateSelection(parcel.DimensionId, parcel.Subplots.Append(subplot).ToList(), parcel.Id);
    }
    public FactionOperationResult AddSubplot(string parcelId, ParcelSubplot subplot, string actorUid)
    {
        try
        {
            ValidateSubplot(parcelId, subplot);
            var candidate = Copy(data);
            var parcel = candidate.Parcels.Single(p => p.Id == parcelId);
            parcel.AddSubplot(Copy(subplot)); parcel.SaleOffer = null;
            Validate(candidate); CommitProjection(data.Parcels.Single(p => p.Id == parcelId), parcel, candidate);
            LogCommittedChange($"Added subplot {subplot.Id} to parcel '{parcel.Name}' ({parcel.Id}); actor={actorUid}; area={subplot.Area} square blocks.");
            return FactionOperationResult.Success($"Registered subplot {parcel.SubplotLabel(subplot)} to '{parcel.Name}'. Parcel area: {parcel.Area} square blocks; {parcel.Subplots.Count} subplot(s). Use /parcel addsubplot start to add another. Native protection is active.");
        }
        catch (Exception ex) { return MutationFailure("Subplot registration rejected", ex); }
    }
    public FactionOperationResult Register(string id, string name, int dimensionId, IReadOnlyList<ParcelSubplot> subplots, string actorUid)
    {
        try
        {
            ValidateSelection(dimensionId, subplots);
            var candidate = Copy(data);
            double day = api.World.Calendar.TotalDays;
            var record = new ParcelRecord
            {
                Id = id, Name = ParcelWorldData.ValidateName(name), DimensionId = dimensionId, CreatedGameTotalDays = day,
                Subplots = Copy(subplots.ToList()),
                OwnershipHistory = new() { new() { ActorUid = actorUid, GameTotalDays = day } }
            };
            record.InitializeSubplotAliases();
            candidate.Parcels.Add(record); Validate(candidate); CommitProjection(null, record, candidate);
            LogCommittedChange($"Registered unowned parcel '{record.Name}' ({id}); actor={actorUid}; area={record.Area} square blocks; game day={day}.");
            return FactionOperationResult.Success($"Registered unowned parcel '{record.Name}' ({id}), {record.Area} square blocks. Native protection is active; unowned land permits traversal only.");
        }
        catch (Exception ex) { return MutationFailure("Parcel registration rejected", ex); }
    }
}
