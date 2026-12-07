using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed record ParcelTaxTransferLine(string CycleId, string CreditorId, string Currency, long DueDay, long Amount, string Status)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GlobalMaintenance { get; init; }
}

public sealed record ParcelTaxTransferDisclosure(List<ParcelTaxTransferLine> Bills, List<ParcelTaxTransferLine> Cycles)
{
    internal string Stamp => ParcelTaxEligibilityReader.Hash(this);

    internal string Describe(System.Func<string, string> creditorName, bool clear)
    {
        string Line(ParcelTaxTransferLine line) => $"{(line.GlobalMaintenance ? "Global maintenance" : "Territorial tax")} | {creditorName(line.CreditorId)} | {line.Amount} {line.Currency} base units | day {line.DueDay} | {line.Status} | ID={line.CycleId}";
        string bills = Bills.Count == 0 ? "none" : "\n" + string.Join("\n", Bills.Select(Line)) + "\nTotals by currency: "
            + string.Join(", ", Bills.GroupBy(b => b.Currency).Select(g => $"{g.Sum(b => (decimal)b.Amount)} {g.Key} base units"));
        return $"Unpaid parcel taxes{(clear ? " to clear" : " that follow the parcel")}: {bills}\nOpen tax cycles: "
            + (Cycles.Count == 0 ? "none" : "\n" + string.Join("\n", Cycles.Select(Line)));
    }
}

public sealed record ParcelTaxTransferEvent(string Id, string ParcelId, string ParcelName, string Actor,
    string RecipientKind, string? RecipientId, double GameDay, ParcelTaxTransferDisclosure Disclosure)
{
    public bool NoticePending { get; init; }
}

public sealed partial class ParcelTaxData
{
    public List<ParcelTaxTransferEvent> Transfers { get; set; } = new();

    private bool ClearedByUnassignment(string cycleId) => Transfers.Any(t => t.RecipientKind == "unowned"
        && t.Disclosure.Bills.Any(b => b.CycleId == cycleId));

    internal ParcelTaxTransferDisclosure PreviewTransfer(string parcelId, string recipientKind, string? recipientId, double day,
        IReadOnlySet<string>? funded = null, IReadOnlyDictionary<string, TaxReceivableDisposition>? resolved = null)
    {
        var related = Cycles.Where(c => c.ParcelId == parcelId).ToDictionary(c => c.Id);
        var bills = new List<ParcelTaxTransferLine>();
        foreach (var bill in Obligations)
        {
            if (!related.TryGetValue(bill.CycleId, out var cycle)) continue;
            long amount = OutstandingAmount(bill, funded, resolved);
            if (amount > 0)
                bills.Add(Line(cycle, amount, Math.Floor(day) > cycle.DueDay ? "overdue" : "due")
                    with { CreditorId = CurrentCreditor(cycle, resolved) });
        }

        var open = UnprocessedCycles().Where(c => related.ContainsKey(c.Id)).ToArray();
        if (open.Any(c => c.DueDay <= day))
            throw new InvalidOperationException("This parcel has a tax cutoff awaiting processing. Request a new preview after it is processed.");
        var cycles = open.Select(c => Line(c, RemainingAssessment(c),
            recipientKind == "unowned" ? "ends on unassignment" : recipientKind == "faction" && recipientId == c.CreditorId
                ? "ends under the governing faction's exemption" : "estimated charge that follows the parcel")).ToList();
        return new(bills, cycles);
    }

    private static ParcelTaxTransferLine Line(ParcelTaxCycle cycle, long amount, string status)
        => new(cycle.Id, cycle.CreditorId, cycle.Terms.Currency, cycle.DueDay, amount, status)
            { GlobalMaintenance = cycle.CreditorId == MaintenanceCreditor };

    internal void RecordTransfer(ParcelRecord parcel, string recipientKind, string? recipientId, string actor, double day,
        string? administratorToken, ParcelTaxTransferDisclosure disclosure)
    {
        if (recipientKind == "unowned")
        {
            if (administratorToken == null) throw new InvalidOperationException("Unassigning ownership requires administrator confirmation.");
            foreach (var line in disclosure.Cycles)
                ClosedCycles.Add(new(line.CycleId, ParcelTaxClosureReason.OwnerUnassigned, day));
        }
        if (administratorToken != null)
            Transfers.Add(new(administratorToken, parcel.Id, parcel.Name, actor, recipientKind, recipientId, day, disclosure)
            {
                NoticePending = recipientKind != "unowned"
            });
    }

    private void ValidateTransfers(Dictionary<string, ParcelTaxCycle> cycles)
    {
        var ids = new HashSet<string>();
        var cleared = new HashSet<string>();
        var ended = new HashSet<string>();
        var issued = Obligations.ToDictionary(b => b.CycleId);
        foreach (var transfer in Transfers)
        {
            if (transfer == null || !IsId(transfer.Id) || !ids.Add(transfer.Id) || !IsId(transfer.ParcelId)
                || string.IsNullOrWhiteSpace(transfer.Actor) || transfer.Actor.Any(char.IsControl)
                || string.IsNullOrWhiteSpace(transfer.ParcelName) || transfer.Disclosure?.Bills == null || transfer.Disclosure.Cycles == null
                || transfer.RecipientKind == "unowned" && transfer.NoticePending)
                throw new InvalidOperationException("Invalid parcel tax transfer evidence.");
            CheckDay(transfer.GameDay);
            ParcelWorldData.ValidateOwner(transfer.RecipientKind, transfer.RecipientId);
            var seen = new HashSet<string>();
            foreach (var line in transfer.Disclosure.Bills.Concat(transfer.Disclosure.Cycles))
                if (line == null || !IsId(line.CycleId) || !seen.Add(line.CycleId) || !cycles.TryGetValue(line.CycleId, out var cycle)
                    || cycle.ParcelId != transfer.ParcelId || line.GlobalMaintenance != (cycle.CreditorId == MaintenanceCreditor)
                    || cycle.CreditorId != line.CreditorId
                        && (line.CreditorId != "server" || !issued.ContainsKey(line.CycleId)) || cycle.Terms.Currency != line.Currency
                    || cycle.DueDay != line.DueDay || line.Amount < 0 || line.Amount > cycle.Amount || string.IsNullOrWhiteSpace(line.Status))
                    throw new InvalidOperationException("Tax transfer evidence contradicts its assessment.");
            foreach (var line in transfer.Disclosure.Bills)
                if (line.Amount <= 0 || !issued.TryGetValue(line.CycleId, out var bill) || line.Amount > bill.Amount
                    || transfer.RecipientKind == "unowned" && (!cleared.Add(line.CycleId)
                        || line.Amount != AmountAfterReleases(bill)))
                    throw new InvalidOperationException("Invalid issued bill in tax transfer evidence.");
            if (transfer.RecipientKind == "unowned")
                foreach (var line in transfer.Disclosure.Cycles)
                    if (!ended.Add(line.CycleId) || !ClosedCycles.Any(c => c.CycleId == line.CycleId
                        && c.Reason == ParcelTaxClosureReason.OwnerUnassigned && c.RecordedDay == transfer.GameDay))
                        throw new InvalidOperationException("Invalid unassignment cycle closure.");
        }
        if (ClosedCycles.Any(c => c.Reason == ParcelTaxClosureReason.OwnerUnassigned && !ended.Contains(c.CycleId)))
            throw new InvalidOperationException("Missing unassignment evidence for a closed cycle.");
    }
}

public sealed partial class ParcelService
{
    internal ParcelTaxTransferDisclosure PreviewTaxTransfer(string parcelId, string kind, string? ownerId)
        => data.Taxes.PreviewTransfer(parcelId, kind, ownerId, api.World.Calendar.TotalDays, ReadSettledTaxCycles(), ReadDissolvedTaxBills());

    internal void RequireTaxTransferDisclosure(string parcelId, string kind, string? ownerId, string stamp)
        => CheckTaxTransferStamp(PreviewTaxTransfer(parcelId, kind, ownerId), stamp);

    private static void CheckTaxTransferStamp(ParcelTaxTransferDisclosure current, string expected)
    {
        if (current.Stamp != expected)
            throw new InvalidOperationException("Parcel tax obligations or billing cycles changed. Request a new preview or gift offer.");
    }

    internal string DescribeTaxTransfer(ParcelTaxTransferDisclosure disclosure, bool clear = false)
        => disclosure.Describe(id => id == "server" ? "Server treasury"
            : factions?.ParcelOwnerRecord(id)?.Name is string name ? $"{name} (ID={id})" : id, clear);

    internal void DeliverTaxTransferNotices(IServerPlayer player)
    {
        if (!IsLoaded) return;
        try
        {
            var pending = data.Taxes.Transfers.Where(t => t.NoticePending
                && (t.RecipientKind == "player" ? t.RecipientId : factions?.ParcelOwnerRecord(t.RecipientId)?.LeaderUid) == player.PlayerUID).ToArray();
            if (pending.Length == 0) return;
            foreach (var notice in pending)
                player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(
                    $"Administrator {PlayerDisplayName.Actor(api, notice.Actor)} assigned parcel '{notice.ParcelName}' (ID={notice.ParcelId}) to {OwnerDescription(new() { OwnerKind = notice.RecipientKind, OwnerId = notice.RecipientId })}.\n"
                    + "Tax terms at transfer:\n" + DescribeTaxTransfer(notice.Disclosure)), EnumChatType.Notification);

            var delivered = pending.Select(t => t.Id).ToHashSet();
            var candidate = Copy(data);
            candidate.Taxes.Transfers = candidate.Taxes.Transfers.Select(t => delivered.Contains(t.Id) ? t with { NoticePending = false } : t).ToList();
            Store(candidate, taxWrite: true);
            data = candidate;
        }
        catch (Exception ex) { api.Logger.Warning("[FactionFramework] Parcel transfer notice will retry: " + ex.Message); }
    }
}
