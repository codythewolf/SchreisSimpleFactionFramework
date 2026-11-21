using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed record ParcelTaxReminderReceipt(string CycleId, int OwnershipEventCount, string RecipientUid);

public sealed partial class ParcelTaxData
{
    public int ReminderLeadDays { get; set; } = 3;
    public List<ParcelTaxReminderReceipt> ReminderReceipts { get; set; } = new();

    internal IEnumerable<ParcelTaxCycle> UpcomingReminders(double day)
        => UnprocessedCycles().Where(c => c.ScheduledPolicy != null && c.OpenedDay <= day && day < c.DueDay
            && c.DueDay - day <= ReminderLeadDays);

    private void ValidateReminders(Dictionary<string, ParcelTaxCycle> cycles)
    {
        if (ReminderLeadDays < 0 || ReminderReceipts == null)
            throw new InvalidOperationException("Invalid parcel tax reminder settings.");
        var seen = new HashSet<ParcelTaxReminderReceipt>();
        foreach (var receipt in ReminderReceipts)
            if (receipt == null || !IsId(receipt.CycleId) || !cycles.TryGetValue(receipt.CycleId, out var cycle)
                || cycle.ScheduledPolicy == null || receipt.OwnershipEventCount < 2 || string.IsNullOrWhiteSpace(receipt.RecipientUid)
                || receipt.RecipientUid.Any(char.IsControl) || !seen.Add(receipt))
                throw new InvalidOperationException("Invalid parcel tax reminder receipt.");
    }
}

public sealed partial class ParcelService
{
    internal System.Func<string, long, string>? FormatTaxReminderAmount { get; set; }

    internal int TaxReminderLeadDays
    {
        get { RequireLoaded(); return data.Taxes.ReminderLeadDays; }
    }

    internal void SetTaxReminderLeadDays(int days)
    {
        EnsureProtection();
        if (days < 0) throw new ArgumentOutOfRangeException(nameof(days));
        if (data.Taxes.ReminderLeadDays == days) return;
        var candidate = Copy(data);
        candidate.Taxes.ReminderLeadDays = days;
        Store(candidate, taxWrite: true);
        data = candidate;
        DeliverUpcomingTaxReminders();
    }

    internal void DeliverTaxRemindersOnLogin(IServerPlayer player)
    {
        if (TaxScheduler?.Synchronize() == true) DeliverUpcomingTaxReminders(player);
    }

    internal void DeliverUpcomingTaxReminders(IServerPlayer? player = null, string? parcelId = null)
    {
        if (!IsLoaded || storingRegister || TaxScheduler?.Ready != true || (!HasActiveTaxPolicies && factions?.TracksMembershipTaxClock != true)
            || data.Taxes.ReminderLeadDays == 0 || data.Taxes.PendingClockChange != null
            || HasActiveTaxPolicies && data.Taxes.ObservedHoursPerDay != api.World.Calendar.HoursPerDay)
            return;

        try
        {
            var online = player == null
                ? api.Server.Players.Where(p => p.ConnectionState == EnumClientState.Playing).ToDictionary(p => p.PlayerUID)
                : new Dictionary<string, IServerPlayer> { [player.PlayerUID] = player };
            if (online.Count == 0) return;

            double day = api.World.Calendar.TotalDays;
            var parcels = data.Parcels.Where(p => parcelId == null || p.Id == parcelId).ToDictionary(p => p.Id);
            var receipts = data.Taxes.ReminderReceipts.ToHashSet();
            var delivered = new List<ParcelTaxReminderReceipt>();
            var membershipDelivered = new List<string>();
            var notices = new List<(string Recipient, long Due, string Text)>();
            foreach (var cycle in data.Taxes.UpcomingReminders(day).OrderBy(c => c.DueDay).ThenBy(c => c.Id, StringComparer.Ordinal))
            {
                if (!parcels.TryGetValue(cycle.ParcelId, out var parcel)) continue;
                string? recipient = parcel.OwnerKind == "player" ? parcel.OwnerId
                    : parcel.OwnerKind == "faction" ? factions?.ParcelOwnerRecord(parcel.OwnerId)?.LeaderUid : null;
                if (recipient == null || !online.ContainsKey(recipient)) continue;
                var receipt = new ParcelTaxReminderReceipt(cycle.Id, parcel.OwnershipHistory.Count, recipient);
                if (receipts.Contains(receipt)) continue;
                long amount = data.Taxes.RemainingAssessment(cycle);
                if (amount == 0) continue;

                bool maintenance = cycle.CreditorId == ParcelTaxData.MaintenanceCreditor;
                string creditor = maintenance ? "Server treasury" : factions?.ParcelOwnerRecord(cycle.CreditorId)?.Name ?? cycle.CreditorId;
                string payer = parcel.OwnerKind == "faction" ? $" | Payer: {OwnerDescription(parcel)}" : "";
                string formatted = $"{amount} {cycle.Terms.Currency} base units";
                try { formatted = FormatTaxReminderAmount?.Invoke(cycle.Terms.Currency, amount) ?? formatted; }
                catch (InvalidOperationException) { /* Keep the recorded currency tag if its display name is unavailable. */ }
                notices.Add((recipient, cycle.DueDay,
                    $"Upcoming {(maintenance ? "global maintenance" : "parcel tax")} for '{parcel.Name}' (ID={parcel.Id}){payer}\n"
                    + $"Estimated amount: {formatted} | Creditor: {creditor} | Due: elapsed game day {cycle.DueDay}."));
                delivered.Add(receipt);
            }

            var membershipCycles = factions?.UpcomingMembershipReminders(day, data.Taxes.ReminderLeadDays) ?? Array.Empty<MembershipTaxCycle>();
            var matchingDays = notices.Select(n => (n.Recipient, n.Due)).ToHashSet();
            foreach (var cycle in membershipCycles.OrderBy(c => c.DueDay).ThenBy(c => c.Id, StringComparer.Ordinal))
            {
                if (!online.ContainsKey(cycle.PlayerUid) || parcelId != null && !matchingDays.Contains((cycle.PlayerUid, cycle.DueDay))) continue;
                string creditor = factions?.ParcelOwnerRecord(cycle.FactionId)?.Name ?? cycle.FactionId;
                string amount = $"{cycle.Amount} {cycle.Currency} base units";
                try { amount = FormatTaxReminderAmount?.Invoke(cycle.Currency, cycle.Amount) ?? amount; }
                catch (InvalidOperationException) { /* Retain the stored currency tag. */ }
                notices.Add((cycle.PlayerUid, cycle.DueDay,
                    $"Upcoming membership dues for '{creditor}' | Amount: {amount} | Due: elapsed game day {cycle.DueDay}."));
                membershipDelivered.Add(cycle.Id);
            }
            foreach (var group in notices.GroupBy(n => (n.Recipient, n.Due)))
                online[group.Key.Recipient].SendMessage(GlobalConstants.GeneralChatGroup,
                    NativeChatText.Escape(string.Join("\n", group.Select(n => n.Text))), EnumChatType.Notification);
            if (delivered.Count != 0)
            {
                var candidate = Copy(data);
                candidate.Taxes.ReminderReceipts.AddRange(delivered);
                Store(candidate, taxWrite: true);
                data = candidate;
            }
            if (membershipDelivered.Count != 0) factions!.RecordMembershipReminders(membershipDelivered);
        }
        catch (Exception ex) { api.Logger.Warning("[FactionFramework] Could not finish parcel tax reminders: " + ex.Message); }
    }
}
