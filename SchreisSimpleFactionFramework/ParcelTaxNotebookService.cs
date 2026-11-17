using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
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
    private readonly CurrencyJournal recovery;

    internal ParcelTaxNotebookService(ICoreServerAPI api, ParcelService parcels, FactionService factions,
        ParcelTaxCreditorLog log, CurrencyJournal recovery)
    {
        this.api = api;
        this.parcels = parcels;
        this.factions = factions;
        this.log = log;
        this.recovery = recovery;
    }

    internal void Register()
    {
        var channel = api.Network.RegisterChannel(ChannelName)
            .RegisterMessageType<TaxNotebookOpenRequest>().RegisterMessageType<TaxNotebookPage>();
        channel.SetMessageHandler<TaxNotebookOpenRequest>((player, request) =>
        {
            try { channel.SendPacket(Read(player, request.Page), player); }
            catch (Exception ex)
            {
                player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(ex.Message), EnumChatType.CommandError);
            }
        });

        api.ChatCommands.First(c => c.Key == "faction").Value.BeginSubCommand("taxnotebook")
            .WithDescription("Issue a live creditor tax notebook with a fixed scope.")
            .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("full or incoming"))
            .HandleWith(args => Text(Issue(args.Caller, (string)args[0], (string[])args[1]))).EndSubCommand();
        api.ChatCommands.First(c => c.Key == "parcel").Value.BeginSubCommand("taxnotebook")
            .WithDescription("Read a page of the held tax notebook.")
            .WithArgs(new FactionQuotedOptionsParser("optional page"))
            .HandleWith(args =>
            {
                try
                {
                    var values = (string[])args[0];
                    int page = 1;
                    if (values.Length > 1 || values.Length == 1 && !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out page))
                        throw new InvalidOperationException("Use /parcel taxnotebook [page] with a notebook held in your hotbar.");
                    var player = args.Caller.Player ?? throw new InvalidOperationException("Hold a tax notebook to read it.");
                    return Text(FactionOperationResult.Success(Read(player, page).Text));
                }
                catch (Exception ex) { return Text(FactionOperationResult.Error(ex.Message)); }
            }).EndSubCommand();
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
            if (faction.RemovalPending || faction.OwnershipTransition != null
                || !caller.HasPrivilege(Privilege.controlserver) && !FactionRanks.Has(faction, player.PlayerUID, FactionPermission.IssueParcelTaxNotebooks))
                throw new InvalidOperationException("Your direct faction rank cannot issue tax notebooks.");
            recovery.EnsureReady(player);
            var scope = options[0] == "incoming" ? ParcelTaxNotebookScope.Incoming : ParcelTaxNotebookScope.Full;
            var notebook = new ParcelTaxNotebook(Guid.NewGuid().ToString("N"), faction.Id, faction.Name, scope,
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
                    return recovery.RecordInventoryReview(caller.Player!, inventory,
                        new OperationRollbackException("Tax notebook inventory restoration requires review.", ex, rollback).ToString());
                }
            return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
        }
    }

    private static TextCommandResult Text(FactionOperationResult result) => result.Succeeded
        ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));
}
