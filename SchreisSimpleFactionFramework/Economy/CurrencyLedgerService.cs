using System;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class CurrencyLedgerService
{
    private readonly ParcelService parcels;private readonly CurrencyService currency;
    private readonly EconomyService economy;
    internal EconomyService Economy => economy;
    public CurrencyLedgerService(ParcelService parcels,CurrencyService currency,EconomyService economy){this.parcels=parcels;this.currency=currency;this.economy=economy;}
    public void ReconcileLedgerCredits()
    {
        if(!currency.Journal.IsAvailable)return;
        CurrencyCredit[] credits;
        try{credits=parcels.Credits().Where(c=>c.PayoutState=="pending").ToArray();}
        catch{return; /* The unavailable register retains its existing recovery fault. */}
        foreach(var credit in credits)
        {
            try
            {
                economy.RecoverSale(credit.Id, parcels);
                economy.CreditParcelSeller(credit);
                string payout=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("parcel-ledger-proceeds/"+credit.Id)))[..32].ToLowerInvariant();
                EconomyService.Require(parcels.SettleCredit(credit.Id,credit.RecipientUid,payout));
            }
            catch(Exception ex) { economy.RecordSaleFailure(credit.Id, ex.Message); }
        }
    }
    public bool IsCurrencyReferenced(string tag)
    {
        if (!currency.Journal.IsAvailable) throw new InvalidOperationException("Currency journal unavailable; cannot validate outstanding references.");
        return parcels.Credits().Any(c => c.CurrencyTag == tag
                && (c.PayoutState != "paid" || economy.FindSale(c.Id)?.State != TransactionState.Posted))
            || currency.Journal.Transactions.Any(t => (t.Cost?.CurrencyId == tag || t.Costs?.Any(c => c.CurrencyId == tag) == true)
                && t.State is "prepared" or "review");
    }

    public string Describe(CurrencyCredit credit)
    {
        var definition = JsonSerializer.Deserialize<CurrencyDefinition>(credit.CurrencySnapshot)!;
        string amount = CurrencyAmountFormatter.BaseUnits(credit.CurrencyTag, definition, credit.BaseUnits);
        var sale = economy.FindSale(credit.Id);
        string transaction = sale?.State.ToString() ?? "needs review";
        string state = sale?.State switch
        {
            TransactionState.Posted => "paid",
            TransactionState.Pending or TransactionState.Held when credit.PayoutState == "pending" => "pending",
            _ => "needs review"
        };
        return $"{credit.Id}: parcelsale | transaction={transaction} | payout={state}{RecordAlias.TransactionHint(credit.Id)}\nParcel: {credit.ParcelId} | Buyer: {economy.DisplayActor(credit.BuyerUid)} | Recipient: {parcels.OwnerDescription(credit.RecipientKind, credit.RecipientUid)} | Delivery: ledger\nValue: {amount} (tag={credit.CurrencyTag}) | Created: {credit.CreatedUtc}\nPayout ID: {credit.PayoutId ?? "none"} | Paid: {credit.PaidUtc ?? "not yet"}\n{sale?.Outcome ?? credit.LastMessage}";
    }

    public FactionOperationResult Inspect(Caller caller,string[] p)
    {
        try
        {
            bool admin=caller.HasPrivilege(Privilege.controlserver);string? uid=caller.Player?.PlayerUID;
            if(!admin&&string.IsNullOrWhiteSpace(uid))throw new InvalidOperationException("Ledger inspection requires an identified player or administrator privilege.");
            CurrencyCredit[] credits;string warning="";
            try{credits=parcels.Credits().Where(c=>admin||c.BuyerUid==uid||c.RecipientUid==uid).ToArray();}
            catch(Exception ex){credits=Array.Empty<CurrencyCredit>();warning="World credit register unavailable: "+ex.Message+"\n";}
            var journal=currency.Journal.Transactions.Where(t=>!t.EvidenceOnly&&(admin||t.PayerUid==uid||t.RecipientUid==uid||t.CreditPlan?.RecipientUid==uid||credits.Any(c=>c.Id==t.Id||c.Id==t.ReferenceId))).ToArray();
            string? id = p is [var reference] && reference != "list" ? reference : null;
            if (id != null && RecordAlias.IsAlias(RecordAlias.Transaction, id))
                id = RecordAlias.Resolve(RecordAlias.Transaction, id, economy.VisiblePostingIds(admin, uid).Concat(journal.Select(t => t.Id))
                    .Concat(credits.SelectMany(credit => new[] { credit.Id, credit.PayoutId }).OfType<string>()));
            EconomyTransaction[] recorded = [];
            try { recorded = economy.PostingHistory(admin, uid, id).ToArray(); }
            catch (Exception ex) { warning += "Transaction register unavailable: " + ex.Message + "\n"; }
            if (id != null)
            {
                var credit=credits.FirstOrDefault(c=>c.Id==id||c.PayoutId==id);if(credit!=null)return FactionOperationResult.Success(Describe(credit));
                var posting = recorded.SingleOrDefault(t => t.Id == id);
                if (posting != null) return FactionOperationResult.Success(DescribePosting(posting));
                var txn=journal.SingleOrDefault(t=>t.Id==id)??throw new InvalidOperationException("Transaction not found or not available to you.");
                string? recipient = txn.CreditPlan?.RecipientUid ?? txn.RecipientUid;
                string recipientName = recipient == null ? "none" : economy.DisplayActor(recipient);
                return FactionOperationResult.Success(warning+$"{txn.Id}: {txn.Kind} | {txn.State} | Reference: {txn.ReferenceId??txn.ActionId}{RecordAlias.TransactionHint(txn.Id)}\nInventory participant/payer: {economy.DisplayActor(txn.PayerUid)} | Payment source: {txn.PaymentLedgerId??"carried inventory"} | Recipient: {recipientName}\nCurrency value: {JournalAmount(txn)}\nCreated: {txn.CreatedUtc}\n{txn.Message}");
            }
            if(p.Length>1)throw new InvalidOperationException("Use /currency ledger [transactionId].");
            var lines=credits.Select(c=>(Date:c.CreatedUtc,Text:Describe(c))).Concat(journal.Where(t=>!credits.Any(c=>c.Id==t.Id)).Select(t=>(Date:t.CreatedUtc,Text:$"{t.Id}: {t.Kind} | {t.State} | {JournalAmount(t)} | Reference: {t.ReferenceId??t.ActionId}{RecordAlias.TransactionHint(t.Id)}")))
                .Concat(recorded.Select(t => (Date: t.Utc, Text: DescribePosting(t))))
                .OrderByDescending(r=>r.Date).Take(30).Select(r=>r.Text).ToArray();
            return FactionOperationResult.Success(warning+(lines.Length==0?"No ledger entries available.":"Transaction ledger (latest 30):\n"+string.Join("\n",lines)));
        }
        catch(Exception ex){return FactionOperationResult.Error("Ledger inspection rejected: "+ex.Message);}
    }
    private string DescribePosting(EconomyTransaction entry)
    {
        if (entry.WalletPayment is { } payment)
            return $"{entry.Id}: carried payment | {entry.State} | {payment.Amount} {payment.Currency} base units{RecordAlias.TransactionHint(entry.Id)}\nPayer: {economy.DisplayActor(entry.Actor)} | Recipient: {economy.DisplayActor(payment.RecipientUid)}\n{entry.Outcome}";
        var fee = entry.Fee!;
        string value = fee.Costs.Count == 0 ? "no currency charge"
            : string.Join(", ", fee.Costs.Select(c => $"{c.BaseUnits} {c.CurrencyId} base units"));
        return $"{entry.Id}: {entry.Operation} | {entry.State} | {value} | Reference: {fee.ReferenceId}{RecordAlias.TransactionHint(entry.Id)}\n{entry.Outcome}";
    }
    private static string JournalAmount(CurrencyTransaction t)
    {
        if(t.Costs!=null)
        {
            try { var c=JsonSerializer.Deserialize<CurrencyCatalogue>(t.CatalogueSnapshot)!;return t.Costs.Count==0?"no currency component":string.Join(", ",t.Costs.Select(cost=>CurrencyAmountFormatter.BaseUnits(cost.CurrencyId,c.Currencies[cost.CurrencyId],cost.BaseUnits))); }
            catch { return string.Join(", ",t.Costs.Select(cost=>$"{cost.BaseUnits} {cost.CurrencyId} base units")); }
        }
        if(t.Cost==null)return "no currency component";
        try{var catalogue=JsonSerializer.Deserialize<CurrencyCatalogue>(t.CatalogueSnapshot)!;return CurrencyAmountFormatter.BaseUnits(t.Cost.CurrencyId,catalogue.Currencies[t.Cost.CurrencyId],t.Cost.BaseUnits);}
        catch{return $"{t.Cost.BaseUnits} {t.Cost.CurrencyId} base units";}
    }
}
