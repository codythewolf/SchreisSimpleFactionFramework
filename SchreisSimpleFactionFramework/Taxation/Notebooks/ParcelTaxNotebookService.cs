using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using FactionFramework.EconomyJournal;
using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework;

public enum ParcelTaxNotebookScope { Full, Incoming }

public sealed record ParcelTaxNotebook(
    [property: JsonRequired] string Id,
    [property: JsonRequired] string CreditorId,
    [property: JsonRequired] string CreditorName,
    [property: JsonRequired] ParcelTaxNotebookScope Scope,
    [property: JsonRequired] string IssuerUid,
    [property: JsonRequired] double IssuedDay)
{
    public TaxLogScope TaxScope { get; init; }
}

[ProtoContract]
public sealed class TaxNotebookOpenRequest
{
    [ProtoMember(1)] public int Page { get; set; }
}

[ProtoContract]
public sealed class TaxNotebookPage
{
    [ProtoMember(1)] public string NotebookId { get; set; } = "";
    [ProtoMember(2)] public string Title { get; set; } = "";
    [ProtoMember(3)] public string Text { get; set; } = "";
}

public sealed partial class ParcelTaxData
{
    public Dictionary<string, ParcelTaxNotebook> Notebooks { get; set; } = new();

    private void ValidateNotebooks()
    {
        if (Notebooks == null || Notebooks.Any(e => e.Value == null || !IsId(e.Key) || e.Value.Id != e.Key
            || !IsId(e.Value.CreditorId) || string.IsNullOrWhiteSpace(e.Value.CreditorName) || !Enum.IsDefined(e.Value.Scope) || !Enum.IsDefined(e.Value.TaxScope)
            || string.IsNullOrWhiteSpace(e.Value.IssuerUid) || !double.IsFinite(e.Value.IssuedDay) || e.Value.IssuedDay < 0))
            throw new InvalidOperationException("Invalid saved parcel tax notebook.");
    }
}

public sealed partial class ParcelService
{
    internal void RegisterTaxNotebook(ParcelTaxNotebook notebook)
    {
        EnsureProtection();
        var candidate = Copy(data);
        candidate.Taxes.Notebooks.Add(notebook.Id, notebook);
        Store(candidate, taxWrite: true);
        data = candidate;
    }

    internal ParcelTaxNotebook FindTaxNotebook(string id)
    {
        RequireLoaded();
        return data.Taxes.Notebooks.GetValueOrDefault(id)
            ?? throw new InvalidOperationException("This notebook has no issued reference in this world.");
    }
}

internal sealed class ParcelTaxNotebookService
{
    internal const string ChannelName = "ssfftaxnotebook";
    internal const string ItemCode = "schreissimplefactionframework:taxnotebook";
    internal const string IdAttribute = "ssffTaxNotebookId";
    internal const string LabelAttribute = "ssffTaxNotebookLabel";

    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly FactionService factions;
    private readonly ParcelTaxCreditorLog log;
    private readonly Action<IPlayer> requireInventoryReady;
    private readonly CurrencyJournal? legacyRecovery;

    internal ParcelTaxNotebookService(ICoreServerAPI api, ParcelService parcels, FactionService factions,
        ParcelTaxCreditorLog log, CurrencyJournal recovery)
        : this(api, parcels, factions, log, recovery.EnsureReady) => legacyRecovery = recovery;

    internal ParcelTaxNotebookService(ICoreServerAPI api, ParcelService parcels, FactionService factions,
        ParcelTaxCreditorLog log, JournalInventoryProvider inventory)
        : this(api, parcels, factions, log, inventory.RequireReadyForNew) { }

    private ParcelTaxNotebookService(ICoreServerAPI api, ParcelService parcels, FactionService factions,
        ParcelTaxCreditorLog log, Action<IPlayer> requireInventoryReady)
    {
        this.api = api;
        this.parcels = parcels;
        this.factions = factions;
        this.log = log;
        this.requireInventoryReady = requireInventoryReady;
    }
    internal void RegisterNetwork(Func<bool>? isAvailable = null)
    {
        var channel = api.Network.RegisterChannel(ChannelName)
            .RegisterMessageType<TaxNotebookOpenRequest>().RegisterMessageType<TaxNotebookPage>();
        channel.SetMessageHandler<TaxNotebookOpenRequest>((player, request) =>
        {
            if (isAvailable?.Invoke() == false) return;
            try { channel.SendPacket(Read(player, request.Page), player); }
            catch (Exception ex)
            {
                player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(ex.Message), EnumChatType.CommandError);
            }
        });
    }


    internal static string? HeldId(IPlayer player)
    {
        var stack = player.InventoryManager.ActiveHotbarSlot?.Itemstack;
        return stack?.Item?.Code.ToString() == ItemCode ? stack.Attributes.GetString(IdAttribute) : null;
    }

    internal TaxNotebookPage Read(IPlayer player, int page)
    {
        if (page < 1) throw new InvalidOperationException("Use a positive tax notebook page number.");
        string? id = HeldId(player);
        if (!ParcelTaxData.IsId(id)) throw new InvalidOperationException("Select an issued tax notebook in your hotbar.");
        var notebook = parcels.FindTaxNotebook(id!);
        string name = factions.ParcelOwnerRecord(notebook.CreditorId)?.Name ?? notebook.CreditorName;
        bool incoming = notebook.Scope == ParcelTaxNotebookScope.Incoming;
        return new TaxNotebookPage
        {
            NotebookId = notebook.Id,
            Title = $"{name} tax notebook",
            Text = log.Read(notebook.CreditorId, name, incoming, page, notebook.TaxScope) + "\nHold this notebook and use /parcel taxnotebook <page> to read another log page."
        };
    }

    internal FactionOperationResult Issue(Caller caller, string reference, string[] options)
    {
        CurrencyInventoryPlan? inventory = null;
        ParcelTaxNotebook? notebook = null;
        bool applied = false;
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("Issuing a notebook requires a player inventory.");
            var taxScope = ParcelTaxCreditorLog.ParseScope(options.FirstOrDefault());
            if (options.FirstOrDefault() is "parcel" or "membership" or "both") options = options[1..];
            if (options is not ["full"] && options is not ["incoming"])
                throw new InvalidOperationException("Use /faction taxnotebook <faction> [parcel|membership|both] <full|incoming>.");
            var faction = factions.GetFactions().FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Unknown faction.");
            FactionAuthorization.RequirePermission(faction, caller, FactionPermission.IssueParcelTaxNotebooks);
            requireInventoryReady(player);
            var scope = options[0] == "incoming" ? ParcelTaxNotebookScope.Incoming : ParcelTaxNotebookScope.Full;
            notebook = new ParcelTaxNotebook(Guid.NewGuid().ToString("N"), faction.Id, faction.Name, scope,
                player.PlayerUID, api.World.Calendar.TotalDays) { TaxScope = taxScope };
            var item = api.World.GetItem(new AssetLocation(ItemCode)) ?? throw new InvalidOperationException("The tax notebook item is unavailable.");
            var stack = new ItemStack(item, 1);
            stack.Attributes.SetString(IdAttribute, notebook.Id);
            string label = taxScope == TaxLogScope.Parcel ? options[0] : $"{taxScope.ToString().ToLowerInvariant()} {options[0]}";
            stack.Attributes.SetString(LabelAttribute, $"{faction.Name} Tax Notebook ({label})");
            inventory = new CurrencyInventoryPlan(api.World);
            inventory.Include(player);
            try { inventory.Insert(player, stack, 1); }
            catch (InvalidOperationException) { throw new InvalidOperationException("Make room in your inventory for the tax notebook."); }
            inventory.ValidateUnchanged();
            parcels.RegisterTaxNotebook(notebook);
            inventory.ValidateUnchanged();
            applied = true;
            inventory.Apply();
            inventory.Notify(api);
            return FactionOperationResult.Success($"Issued a {label} tax notebook for '{faction.Name}'. Hold it and use it to read the live log.");
        }
        catch (Exception ex)
        {
            if (applied)
                try { inventory!.Restore(); inventory.Notify(api); }
                catch (Exception rollback)
                {
                    inventory!.Notify(api);
                    var failure = new OperationRollbackException("Tax notebook inventory restoration requires review.", ex, rollback);
                    if (legacyRecovery != null) return legacyRecovery.RecordInventoryReview(caller.Player!, inventory, failure.ToString());
                    // Each notebook is a unique reference granted into an empty slot. No currency is moved.
                    api.Logger.Error($"[FactionFramework] Notebook {notebook!.Id} issuance for {notebook.IssuerUid} requires review: {failure}");
                    return FactionOperationResult.RecoveryRequired(failure.Message);
                }
            return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
        }
    }

}
