using Atlas.Api;
using FactionFramework;
using FactionFramework.EconomyJournal;
using System.Collections.Immutable;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using static EconomyJournalPrototype.EconomyBenchmarkFixture;
using Xunit;

namespace EconomyJournalPrototype;

internal interface IEconomyBenchmarkBackend : IDisposable
{
    IParcelBillingBackend Billing { get; }
    ParcelTaxScheduler StartBilling(ParcelTaxClockCommands clock);
    long Revision { get; }
    long Balance(Party owner, string currency);
    void Pay(ITestPlayer payer, ITestPlayer recipient, string currency, long amount, string id);
    void Freeze(Party owner, bool frozen);
    string Buy(ITestPlayer buyer, string parcel);
    void Bind(ITestPlayer player, string currency, BlockPos pos);
    void Open(ITestPlayer player, BlockEntityEconomyCoffer block);
    void CofferAction(ITestPlayer player, BlockPos pos, CofferRequest request);
    void Close(BlockPos pos);
    (long Funded, long Held, long Delivered) Payment(string bill);
}

internal sealed class BenchmarkLegacy : IEconomyBenchmarkBackend
{
    private readonly ICoreServerAPI api;
    private readonly FactionService factions;
    private readonly ParcelService parcels;
    private readonly CurrencyService currency;
    private readonly EconomyService economy;
    private readonly ParcelSaleService sales;
    private ParcelTaxScheduler? scheduler;

    internal BenchmarkLegacy(ICoreServerAPI api, FactionService factions, ParcelService parcels, FactionTypeService types)
    {
        this.api = api; this.factions = factions; this.parcels = parcels;
        currency = new(api, types, factions);
        Good(currency.Load());
        economy = new(api, factions, currency) { TaxParcels = parcels };
        currency.Journal.EconomyActionCommitted = economy.HasCommitted;
        currency.Journal.WalletActionCommitted = economy.HasWalletPosting;
        currency.Journal.RequireWalletReceipts = economy.RequireWalletReceipts;
        currency.Journal.SaleActionCommitted = parcels.HasCompletedSale;
        currency.Journal.TaxInventoryActionCommitted = economy.HasTaxInventoryFunding;
        factions.InventoryJournal = currency.Journal;
        currency.Journal.Load();
        economy.Initialize();
        Assert.True(economy.IsInitialized);
        economy.StartCoffers();
        var ledger = new CurrencyLedgerService(parcels, currency, economy);
        sales = new(api, parcels, factions, currency, ledger);
    }

    internal void Seed(IEnumerable<Party> owners, ITestPlayer a, ITestPlayer b, string tag, int history)
    {
        var economyData = economy.Data();
        foreach (var party in owners)
        {
            var owner = Owner(party);
            var ledger = new EconomyLedger { Id = RuntimeFixture.Id(), OwnerKind = owner.Kind, OwnerId = owner.Id };
            foreach (var (currencyTag, definition) in currency.Snapshot().Currencies)
                foreach (var entry in definition.Items)
                    economy.Add(ledger, currencyTag, entry, currency.CreateStack(entry), QuantityPerCoin);
            economyData.Ledgers.Add(ledger);
        }
        Good(economy.Commit(economyData, "administrator-adjustment", "server", economyData.Ledgers.Select(l => l.Id), "benchmark opening holdings"));
        if (history == 0) return;
        var world = factions.InfluenceSnapshot();
        var source = world.Economy.Ledgers.Single(l => l.OwnerId == a.Player.PlayerUID);
        var target = world.Economy.Ledgers.Single(l => l.OwnerId == b.Player.PlayerUID);
        EconomyChange Change(EconomyLedger ledger, long before, long after)
        {
            var coin = ledger.Currencies.Single(c => c.Tag == tag).Coins.Single(c => c.UnitValue == 1);
            return new() { LedgerId = ledger.Id, Currency = tag, GroupId = coin.Id, EntryId = coin.EntryId, BeforeEntryId = coin.EntryId,
                Template = coin.Template, BeforeTemplate = coin.Template, Before = before, After = after, UnitValue = 1, BeforeUnitValue = 1 };
        }
        for (int i = 0; i < history; i++)
        {
            bool reverse = i % 2 != 0;
            var from = reverse ? target : source;
            var to = reverse ? source : target;
            long fromBefore = QuantityPerCoin + (reverse ? 1 : 0), toBefore = QuantityPerCoin - (reverse ? 1 : 0);
            world.Economy.Transactions.Add(new() { Id = RuntimeFixture.Id(), Utc = HistoryUtc.AddSeconds(i).ToString("O"), Actor = from.OwnerId,
                Operation = "payment", Reason = "benchmark history", State = TransactionState.Posted, LedgerIds = [from.Id, to.Id],
                Changes = [Change(from, fromBefore, fromBefore - 1), Change(to, toBefore, toBefore + 1)],
                Legs = [new("ledger:" + from.Id, tag, -1), new("ledger:" + to.Id, tag, 1)] });
        }
        Assert.Equal(0, history % 2);
        world.Economy.Validate();
        api.WorldManager.SaveGame.StoreData(FactionService.FactionDataKey, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(world));
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
    }

    public IParcelBillingBackend Billing => economy;
    public ParcelTaxScheduler StartBilling(ParcelTaxClockCommands clock)
    {
        scheduler = new(api, parcels, clock, economy, factions);
        factions.SynchronizeMembershipTaxes = () => scheduler.Synchronize();
        scheduler.Start();
        return scheduler;
    }
    public long Revision => economy.Read().Revision;
    private string Ledger(Party owner) => economy.Read().LedgerId(Owner(owner).Kind, owner.Id)!;
    public long Balance(Party owner, string tag) => economy.Read().Currency(Ledger(owner), tag)?.Value ?? 0;
    public void Pay(ITestPlayer payer, ITestPlayer recipient, string tag, long amount, string id)
        => Good(economy.Pay(RuntimeFixture.As(payer), "me", "player:" + recipient.Player.PlayerUID, tag, amount, id));
    public void Freeze(Party owner, bool frozen) => Good(economy.Freeze(RuntimeFixture.Admin, Ledger(owner), frozen, "benchmark creditor availability"));
    public string Buy(ITestPlayer buyer, string parcel)
    {
        var caller = RuntimeFixture.As(buyer);
        var preview = sales.Buy(caller, [parcel, "ledger", "me"]);
        Good(preview);
        string token = preview.Message.Split('\n').Single(line => line.StartsWith("/parcel buy confirm ", StringComparison.Ordinal)).Split(' ')[^1];
        Good(sales.Buy(caller, ["confirm", token]));
        return token;
    }
    public void Bind(ITestPlayer player, string tag, BlockPos pos) => Good(economy.BindCoffer(RuntimeFixture.As(player), "me", tag, pos));
    public void Open(ITestPlayer player, BlockEntityEconomyCoffer block) => economy.OpenCoffer(player.Player, block.Pos, block.CofferId);
    public void CofferAction(ITestPlayer player, BlockPos pos, CofferRequest request) => economy.CofferAction(player.Player, pos, request);
    public void Close(BlockPos pos) => economy.CloseAt(pos);
    public (long Funded, long Held, long Delivered) Payment(string bill)
    {
        var payment = factions.TaxPaymentsSnapshot().FirstOrDefault(t => t.CycleId == bill);
        return payment == null ? default : (payment.Amount, payment.Held ? payment.Amount : 0, payment.Held ? 0 : payment.Amount);
    }
    public void Dispose()
    {
        if (scheduler != null) factions.SynchronizeMembershipTaxes = null;
        scheduler?.Dispose();
        sales.Dispose();
        economy.Dispose();
    }
}

internal sealed class BenchmarkJournal : IEconomyBenchmarkBackend
{
    private readonly JournalRuntime host;
    private readonly bool ownsRuntime;
    internal BenchmarkJournal(JournalRuntime host) => this.host = host;

    internal BenchmarkJournal(ICoreServerAPI api, FactionService factions, ParcelService parcels,
        Func<CurrencyCatalogue> catalogue, EconomyConfig pacing, bool fresh, int maxJournalPages = 1024, int checkpointRecordsPerStep = 128,
        JournalBillingPublication billingPublication = JournalBillingPublication.SaveImage)
    {
        ownsRuntime = true;
        host = new(api, catalogue, factions.ParcelOwnerRecord,
            new(AllowFreshInitialization: fresh, AutomaticArchives: false, InventoryAdapters: true, CofferAdapters: true,
                ParcelAdapters: true, CheckpointAfterPages: 512, BillingPublication: billingPublication),
            limits: new(RecordsPerStep: checkpointRecordsPerStep, MaxJournalPages: maxJournalPages),
            parcelService: parcels, billingDomain: new(factions, parcels, pacing));
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
    }
    internal JournalRuntime Host => host;
    internal JournalBillingNativeSave? NativeBillingSave => host.BillingNativeSave;
    internal static void PrepareHistory(ICoreServerAPI api, FactionService factions, IJournalStorage native,
        IEnumerable<Party> owners, CurrencyCatalogue catalogue, Party a, Party b, string tag, int history)
    {
        Assert.False(factions.HasLegacyFinancialRecords);
        Assert.Null(native.Read(JournalPersistence.RootKey));
        var setup = new CoordinatorStore();
        var planner = new JournalCurrencyPlanner(api.World);
        var policy = new JournalLedgerPolicy(api, factions.ParcelOwnerRecord, planner, setup.EnsureReady);
        string world = api.WorldManager.SaveGame.SavegameIdentifier;
        var bank = JournalCoordinator.Create(setup, policy, new(world, 0, JsonSerializer.Serialize(catalogue), [], [], [], [], []),
            legacyFinancialDataExists: false);
        var ledgers = new JournalLedgerAdapter(bank, policy, planner, () => { }, _ => { });
        void Checkpoint()
        {
            var previous = bank.Manifest.CheckpointPages;
            Assert.True(bank.BeginCheckpoint());
            while (!bank.StepCheckpoint()) { }
            var retained = bank.Manifest.CheckpointPages.Select(page => page.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var page in previous.Where(page => !retained.Contains(page.Key))) setup.Data.Remove(page.Key);
        }
        var admin = RuntimeFixture.Admin;
        var utc = HistoryUtc.AddMinutes(-1);
        foreach (var owner in owners)
        {
            string ledger = RuntimeFixture.Id();
            ledgers.Register(admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, owner, utc);
            ledgers.Freeze(admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, true, "benchmark opening holdings", utc);
            foreach (var (currency, definition) in catalogue.Currencies)
                foreach (var entry in definition.Items)
                    ledgers.Issue(admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, currency, entry.Id, QuantityPerCoin, "benchmark opening holdings", utc);
            ledgers.Freeze(admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, false, "benchmark opening holdings ready", utc);
            if (bank.Manifest.JournalPages.Length >= 512) Checkpoint();
        }
        if (!bank.Manifest.JournalPages.IsEmpty) Checkpoint();
        foreach (var page in bank.Manifest.CheckpointPages) setup.Data.Remove(page.Key);
        string source = bank.Read().Ledger(a)!.Id, target = bank.Read().Ledger(b)!.Id;
        var state = JournalState.Load(bank.Snapshot());
        StoredPage? head = bank.Manifest.HistoryHead;
        var segment = new List<StoredPage>(128);
        for (int i = 0; i < history; i++)
        {
            bool reverse = i % 2 != 0;
            string id = RuntimeFixture.Id();
            var payer = reverse ? b : a;
            var payee = reverse ? a : b;
            var transfer = new JournalLedgerPayment(reverse ? target : source, reverse ? source : target, tag, 1);
            utc = HistoryUtc.AddSeconds(i);
            var opened = new JournalRequest(id, id, payer.Id, "ledger.payment-open", JournalLedgerAdapter.Json(transfer));
            Add(opened, new TransactionOpened(JournalLedgerAdapter.Terms(JournalTransactionKind.Transfer, id, payer, payee, tag, 1)));
            var attempt = opened with { Id = JournalLedgerAdapter.AttemptId(id), Action = "ledger.payment-attempt" };
            Add(attempt, new FundingCommitted(planner.Transfer(new(state), attempt.Id, transfer.Source, transfer.Target, tag, 1), false, null));
        }
        FlushSegment();
        foreach (var page in setup.Data.Where(pair => pair.Key != JournalPersistence.RootKey)) native.WriteImmutable(page.Key, page.Value);
        var prepared = JournalPersistence.PrepareCheckpoint(state.Snapshot());
        foreach (var page in prepared.CopyPages()) native.WriteImmutable(page.Key, page.Value);
        native.CompareExchangeRoot(null, JournalPersistence.EncodeManifest(prepared.Manifest with { HistoryHead = head }));

        // Create retained history for the fixture once. The production reducer validates
        // each transfer and reports use the normal runtime writer after loading this image.
        void Add(JournalRequest request, JournalPayload payload)
        {
            long sequence = checked(state.Sequence + 1);
            var receipt = new RequestReceipt(request.Id, request.TransactionId, request.Actor, JournalRequests.Fingerprint(request),
                sequence, sequence, RequestOutcome.Accepted);
            var entry = new JournalEvent(sequence, request.TransactionId, request.Id, request.Actor, utc, JournalTransactionKind.Transfer, payload);
            var commit = new JournalCommit(request, receipt, [entry]);
            state = JournalReducer.Apply(state, commit);
            var page = JournalPersistence.PrepareCommit(world, commit);
            native.WriteImmutable(page.Reference.Key, page.CopyBytes());
            segment.Add(page.Reference);
            if (segment.Count == 128) FlushSegment();
        }
        void FlushSegment()
        {
            if (segment.Count == 0) return;
            long first = segment[0].FirstSequence, last = segment[^1].LastSequence;
            byte[] bytes = JournalPersistence.EncodeHistory(world, first, last, new(head, segment.ToImmutableArray()));
            string hash = JournalPersistence.HashBytes(bytes);
            head = new(JournalPersistence.Prefix + "page:" + hash, hash, bytes.Length, JournalBlockKind.History, first, last, segment.Count);
            native.WriteImmutable(head.Key, bytes);
            segment.Clear();
        }
    }
    public IParcelBillingBackend Billing => host.BillingCalendar!;
    internal bool PrepareCheckpoint() => host.PrepareCheckpoint();
    public ParcelTaxScheduler StartBilling(ParcelTaxClockCommands clock) => host.StartBillingCalendar(clock);
    public long Revision => host.Read().Sequence;
    private string Ledger(Party owner) => host.Read().Ledger(owner)!.Id;
    public long Balance(Party owner, string tag) => host.Read().Balance(Ledger(owner), tag);
    public void Pay(ITestPlayer payer, ITestPlayer recipient, string tag, long amount, string id) => Post(payer, recipient, tag, amount, id, DateTimeOffset.UtcNow);
    private void Post(ITestPlayer payer, ITestPlayer recipient, string tag, long amount, string id, DateTimeOffset utc)
        => Assert.True(host.Ledgers.Pay(RuntimeFixture.As(payer), id, id, Ledger(Player(payer)), Ledger(Player(recipient)), tag, amount, utc).Paid);
    public void Freeze(Party owner, bool frozen)
        => host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), Ledger(owner), frozen, "benchmark creditor availability", DateTimeOffset.UtcNow);
    public string Buy(ITestPlayer buyer, string parcel)
    {
        var caller = RuntimeFixture.As(buyer);
        var quote = host.Parcels!.Preview(caller, parcel, Player(buyer), Ledger(Player(buyer)), DateTimeOffset.UtcNow);
        var result = host.Parcels.Confirm(caller, quote.Id, DateTimeOffset.UtcNow);
        Assert.True(result.Status == JournalParcelStatus.Completed, result.ToString());
        return quote.Id;
    }
    public void Bind(ITestPlayer player, string tag, BlockPos pos) => host.Coffers!.Bind(RuntimeFixture.As(player), Ledger(Player(player)), tag, pos);
    public void Open(ITestPlayer player, BlockEntityEconomyCoffer block) => host.Coffers!.OpenCoffer(player.Player, block.Pos, block.CofferId);
    public void CofferAction(ITestPlayer player, BlockPos pos, CofferRequest request) => host.Coffers!.CofferAction(player.Player, pos, request);
    public void Close(BlockPos pos) => host.Coffers!.CloseAt(pos);
    public (long Funded, long Held, long Delivered) Payment(string bill)
    {
        var payment = host.Billing!.Read(bill)?.Currencies.Values.SingleOrDefault();
        return payment == null ? default : (payment.Collected, payment.AvailableHeld, payment.Delivered);
    }
    public void Dispose() { if (ownsRuntime) host.Dispose(); }
}
