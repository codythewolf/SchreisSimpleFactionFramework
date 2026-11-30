using System.Collections.Immutable;
using static EconomyJournalPrototype.Encoding;

namespace EconomyJournalPrototype;

// One server-side writer owns an instance. The monitor also makes a checkpoint step
// and a payment mutually exclusive; no native save is forced by a logical commit.
internal sealed class JournalEngine
{
    private readonly object gate = new();
    private readonly IStore store;
    private readonly string world;
    private readonly string currency;
    private readonly string prefix;
    private readonly Limits limits;
    private Control root;
    private byte[] rootBytes;
    private State state;
    private bool uncertain;
    private Checkpoint? checkpoint;

    internal string RootKey => prefix + "root";
    internal long Sequence { get { lock (gate) { Ready(); return state.Sequence; } } }
    internal int ReceiptCount { get { lock (gate) { Ready(); return state.Receipts.Count; } } }
    internal Control InspectControl() { lock (gate) { Ready(); return Read<Control>(rootBytes); } }
    internal Account Inspect(string id) { lock (gate) { Ready(); return state.Accounts[id]; } }

    private JournalEngine(IStore store, string world, string currency, string scope, Limits limits,
        Control root, byte[] rootBytes, State state)
    {
        this.store = store; this.world = world; this.currency = currency; this.limits = limits;
        prefix = "ssff:journal-prototype:" + scope + ":";
        this.root = root; this.rootBytes = rootBytes.ToArray(); this.state = state;
    }

    internal static JournalEngine Create(IStore store, string world, string currency,
        IEnumerable<Account> accounts, string scope = "default", Limits? limits = null)
    {
        var bounds = limits ?? new(); bounds.Validate(); ValidateScope(world, currency, scope);
        var data = new State(accounts.ToImmutableDictionary(a => a.Id, StringComparer.Ordinal),
            ImmutableDictionary<string, Receipt>.Empty.WithComparers(StringComparer.Ordinal), 0);
        foreach (var account in data.Accounts.Values) ValidateAccount(account);
        Require(data.Accounts.Count > 0, "An explicit opening checkpoint is required.");
        var control = new Control(1, world, currency, 0, data.Accounts.Count, 0, [], [], [], [], 0);
        var engine = new JournalEngine(store, world, currency, scope, bounds, control, [], data);
        if (store.Read(engine.RootKey) != null) throw new InvalidOperationException("Prototype already exists; open it instead.");
        var pages = engine.WritePages(data.Accounts.Values, bounds.PageBytes);
        control = control with { Accounts = pages };
        engine.Publish(control, data);
        return engine;
    }

    internal static JournalEngine Open(IStore store, string world, string currency,
        string scope = "default", Limits? limits = null)
    {
        var bounds = limits ?? new(); bounds.Validate(); ValidateScope(world, currency, scope);
        byte[] bytes = store.Read("ssff:journal-prototype:" + scope + ":root")
            ?? throw new RecoveryException("Prototype control record is missing. No accounts were recreated.");
        Require(bytes.Length <= bounds.RootBytes, "Oversized control record.");
        var control = Read<Control>(bytes);
        Require(control.Schema == 1 && control.World == world && control.Currency == currency,
            "Wrong world, currency or schema.");
        Require(control.Sequence >= control.CheckpointSequence && control.CheckpointSequence >= 0
            && control.AccountCount > 0 && control.ReceiptCount >= 0 && control.Accounts != null
            && control.Receipts != null && control.Segments != null && control.Tail != null,
            "Invalid control record.");
        Require(control.Segments.Length <= bounds.Segments, "Journal segment limit exceeded.");
        var engine = new JournalEngine(store, world, currency, scope, bounds, control, bytes,
            new(ImmutableDictionary<string, Account>.Empty, ImmutableDictionary<string, Receipt>.Empty, 0));
        var accountValues = engine.ReadPages<Account>(control.Accounts).ToArray();
        var receiptValues = engine.ReadPages<Receipt>(control.Receipts).ToArray();
        Require(accountValues.Length == control.AccountCount && receiptValues.Length == control.ReceiptCount,
            "Checkpoint counts do not match.");
        foreach (var account in accountValues) ValidateAccount(account);
        foreach (var receipt in receiptValues)
            Require(Guid.TryParseExact(receipt.Id, "N", out _) && IsHash(receipt.RequestHash)
                && receipt.Sequence > 0 && receipt.Sequence <= control.CheckpointSequence, "Invalid checkpoint receipt.");
        Require(receiptValues.Select(r => r.Sequence).Distinct().Count() == receiptValues.Length,
            "Duplicate checkpoint sequence.");
        // This prototype has one receipt for each committed movement and no other event kinds.
        Require(receiptValues.LongLength == control.CheckpointSequence, "Incomplete checkpoint replay protection.");
        var loaded = new State(accountValues.ToImmutableDictionary(a => a.Id, StringComparer.Ordinal),
            receiptValues.ToImmutableDictionary(r => r.Id, StringComparer.Ordinal), control.CheckpointSequence);
        foreach (var segment in control.Segments)
        {
            Require(segment.First == checked(loaded.Sequence + 1) && segment.Last >= segment.First,
                "Journal gap, overlap or ordering error.");
            var events = engine.ReadPage<Movement>(segment.Page);
            Require(events.Length > 0 && events[0].Sequence == segment.First && events[^1].Sequence == segment.Last
                && events.Length <= bounds.TailEntries && Bytes(events).Length <= bounds.TailBytes,
                "Invalid sealed journal segment.");
            foreach (var entry in events) loaded = Apply(loaded, entry, currency);
        }
        Require(control.Tail.Length <= bounds.TailEntries && Bytes(control.Tail).Length <= bounds.TailBytes,
            "Active journal limit exceeded.");
        foreach (var entry in control.Tail) loaded = Apply(loaded, entry, currency);
        Require(loaded.Sequence == control.Sequence, "Committed sequence does not match journal.");
        engine.state = loaded;
        return engine;
    }

    internal Receipt Pay(Payment request)
    {
        lock (gate)
        {
            Ready(); ValidatePayment(request, currency);
            string hash = Hash(request);
            if (state.Receipts.TryGetValue(request.Id, out var receipt))
            {
                Require(receipt.RequestHash == hash, "Transaction ID belongs to a different request.");
                return receipt;
            }
            var payer = state.Accounts[request.From]; var payee = state.Accounts[request.To];
            var debited = payer.Coins; var credited = payee.Coins;
            long remaining = request.Amount;
            // Exact stored-coin movement only. Full production payment/change planning is outside this prototype.
            foreach (var pair in payer.Coins.OrderByDescending(p => p.Value.UnitValue).ThenBy(p => p.Key, StringComparer.Ordinal))
            {
                long quantity = Math.Min(pair.Value.Quantity, remaining / pair.Value.UnitValue);
                if (quantity == 0) continue;
                remaining = checked(remaining - checked(quantity * pair.Value.UnitValue));
                debited = quantity == pair.Value.Quantity ? debited.Remove(pair.Key)
                    : debited.SetItem(pair.Key, pair.Value with { Quantity = pair.Value.Quantity - quantity });
                long old = credited.TryGetValue(pair.Key, out var target) ? target.Quantity : 0;
                credited = credited.SetItem(pair.Key, pair.Value with { Quantity = checked(old + quantity) });
            }
            Require(remaining == 0, "Insufficient exact currency; no payment was published.");
            var changes = new[] {
                new Change(payer.Id, payer.Version, Hash(payer), payer with { Version = checked(payer.Version + 1), Coins = debited }),
                new Change(payee.Id, payee.Version, Hash(payee), payee with { Version = checked(payee.Version + 1), Coins = credited }) };
            var movement = new Movement(checked(state.Sequence + 1), request, changes);
            var candidate = Apply(state, movement, currency);
            Require(Bytes(new[] { movement }).Length <= limits.TailBytes, "Movement exceeds active journal byte limit.");
            var tail = root.Tail.Append(movement).ToArray();
            if (tail.Length > limits.TailEntries || Bytes(tail).Length > limits.TailBytes)
            {
                SealTail();
                tail = [movement];
            }
            Publish(root with { Tail = tail, Sequence = candidate.Sequence }, candidate);
            return candidate.Receipts[request.Id];
        }
    }

    // Captures immutable roots in O(1). Enumeration and serialization happen in later bounded steps.
    internal void BeginCheckpoint()
    {
        lock (gate)
        {
            Ready(); if (checkpoint != null) throw new InvalidOperationException("Checkpoint already in progress.");
            SealTail();
            checkpoint = new Checkpoint(state);
        }
    }

    internal bool StepCheckpoint(int maxRecords = 64)
    {
        if (maxRecords < 1) throw new ArgumentOutOfRangeException(nameof(maxRecords));
        lock (gate)
        {
            Ready(); var job = checkpoint ?? throw new InvalidOperationException("No checkpoint in progress.");
            // Each step reads at most maxRecords records. An individual account is still indivisible.
            if (!job.CopyStep(maxRecords, this)) return false;
            var next = root with {
                CheckpointSequence = job.Snapshot.Sequence, AccountCount = job.Snapshot.Accounts.Count,
                ReceiptCount = job.Snapshot.Receipts.Count, Accounts = job.AccountPages.ToArray(), Receipts = job.ReceiptPages.ToArray(),
                Segments = root.Segments.Where(s => s.First > job.Snapshot.Sequence).ToArray() };
            Publish(next, state);
            checkpoint = null; job.Dispose();
            // No segment/page deletion: save acknowledgement and retirement are deliberately unimplemented.
            return true;
        }
    }

    private void SealTail()
    {
        if (root.Tail.Length == 0) return;
        if (root.Segments.Length >= limits.Segments)
            throw new InvalidOperationException("Checkpoint must complete before more journal segments can be published.");
        var page = WritePage(root.Tail, limits.TailBytes);
        var segment = new Segment(page, root.Tail[0].Sequence, root.Tail[^1].Sequence);
        Publish(root with { Segments = root.Segments.Append(segment).ToArray(), Tail = [] }, state);
    }

    private void Publish(Control candidate, State next)
    {
        byte[] bytes = Bytes(candidate);
        Require(bytes.Length <= limits.RootBytes, "Control record byte limit exceeded.");
        byte[]? observed = store.Read(RootKey);
        Require(rootBytes.Length == 0 ? observed == null : observed != null && observed.AsSpan().SequenceEqual(rootBytes),
            "Published root changed; stale writer rejected.");
        try { store.Write(RootKey, bytes); }
        catch (Exception failure)
        {
            try
            {
                if (rootBytes.Length == 0) throw new RecoveryException("Initialization outcome must be reopened.");
                store.Write(RootKey, rootBytes);
                Require(store.Read(RootKey)?.AsSpan().SequenceEqual(rootBytes) == true, "Root restoration did not verify.");
            }
            catch (Exception restoration)
            {
                uncertain = true;
                throw new RecoveryException("Publication outcome is uncertain; reopen and reconcile before use.",
                    new AggregateException(failure, restoration));
            }
            throw new IOException("Publication rejected and prior root restored.", failure);
        }
        root = candidate; rootBytes = bytes; state = next;
    }

    private Page[] WritePages<T>(IEnumerable<T> records, int byteLimit)
    {
        var pages = new List<Page>(); var batch = new List<T>(); int estimated = 2;
        foreach (var record in records)
        {
            int length = Bytes(record).Length;
            Require(length + 2 <= byteLimit, "One checkpoint record exceeds page limit.");
            if (batch.Count > 0 && estimated + length + 1 > byteLimit)
            { pages.Add(WritePage(batch.ToArray(), byteLimit)); batch.Clear(); estimated = 2; }
            batch.Add(record); estimated = checked(estimated + length + 1);
        }
        if (batch.Count > 0) pages.Add(WritePage(batch.ToArray(), byteLimit));
        return pages.ToArray();
    }

    private Page WritePage<T>(T[] values, int byteLimit)
    {
        byte[] bytes = Bytes(values); Require(bytes.Length <= byteLimit, "Page byte limit exceeded.");
        string key = prefix + "blob/" + Guid.NewGuid().ToString("N");
        store.Write(key, bytes);
        Require(store.Read(key)?.AsSpan().SequenceEqual(bytes) == true, "Staged page verification failed.");
        return new(key, HashBytes(bytes), values.Length);
    }

    private IEnumerable<T> ReadPages<T>(IEnumerable<Page> pages)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            Require(seen.Add(page.Key), "Repeated checkpoint page.");
            foreach (var value in ReadPage<T>(page)) yield return value;
        }
    }

    private T[] ReadPage<T>(Page page)
    {
        Require(page.Count > 0 && IsHash(page.Hash) && page.Key.StartsWith(prefix + "blob/", StringComparison.Ordinal)
            && Guid.TryParseExact(page.Key[(prefix.Length + 5)..], "N", out _), "Invalid page reference.");
        byte[] bytes = store.Read(page.Key) ?? throw new RecoveryException("Required checkpoint/journal page is missing.");
        Require(bytes.Length <= Math.Max(limits.PageBytes, limits.TailBytes) && HashBytes(bytes) == page.Hash,
            "Checkpoint/journal page is corrupt or oversized.");
        var values = Read<T[]>(bytes);
        Require(values.Length == page.Count, "Page record count mismatch.");
        return values;
    }

    private static State Apply(State current, Movement movement, string currency)
    {
        ValidatePayment(movement.Request, currency);
        Require(movement.Sequence == checked(current.Sequence + 1) && !current.Receipts.ContainsKey(movement.Request.Id),
            "Duplicate or out-of-order movement.");
        Require(movement.Changes is { Length: 2 } && movement.Changes[0].Id == movement.Request.From
            && movement.Changes[1].Id == movement.Request.To, "Movement must contain exactly its debit and credit.");
        var accounts = current.Accounts;
        foreach (var change in movement.Changes)
        {
            Require(accounts.TryGetValue(change.Id, out var before) && before.Version == change.BeforeVersion
                && Hash(before) == change.BeforeHash, "Movement before-image mismatch.");
            ValidateAccount(change.After);
            Require(change.After.Id == change.Id && change.After.Version == checked(change.BeforeVersion + 1),
                "Invalid account version transition.");
            long expected = change.Id == movement.Request.From ? -movement.Request.Amount : movement.Request.Amount;
            Require(checked(change.After.Value - before!.Value) == expected, "Debit or credit differs from payment amount.");
            accounts = accounts.SetItem(change.Id, change.After);
        }
        // Exact coin identities must also be conserved, not merely the summed face value.
        var beforeCoins = Combine(movement.Changes.Select(c => current.Accounts[c.Id]));
        var afterCoins = Combine(movement.Changes.Select(c => c.After));
        Require(beforeCoins.Count == afterCoins.Count && beforeCoins.All(p => afterCoins.GetValueOrDefault(p.Key) == p.Value),
            "Coin identity or quantity was not conserved.");
        var receipt = new Receipt(movement.Request.Id, Hash(movement.Request), movement.Sequence);
        return new(accounts, current.Receipts.Add(receipt.Id, receipt), movement.Sequence);
    }

    private static Dictionary<string, long> Combine(IEnumerable<Account> accounts)
    {
        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var account in accounts)
            foreach (var pair in account.Coins) values[pair.Key] = checked(values.GetValueOrDefault(pair.Key) + pair.Value.Quantity);
        return values;
    }

    private static void ValidateAccount(Account account)
    {
        Require(!string.IsNullOrWhiteSpace(account.Id) && account.Version >= 0 && account.Coins != null, "Invalid account.");
        foreach (var pair in account.Coins!)
            Require(pair.Value != null && !string.IsNullOrWhiteSpace(pair.Value.Entry) && pair.Value.Attributes != null
                && pair.Value.UnitValue > 0 && pair.Value.Quantity > 0 && pair.Key == pair.Value.Identity, "Invalid stored coin.");
        _ = account.Value;
    }

    private static void ValidatePayment(Payment request, string currency)
        => Require(Guid.TryParseExact(request.Id, "N", out _) && !string.IsNullOrWhiteSpace(request.Actor)
            && !string.IsNullOrWhiteSpace(request.From) && !string.IsNullOrWhiteSpace(request.To)
            && request.From != request.To && request.Currency == currency && request.Amount > 0, "Invalid payment request.");

    private static void ValidateScope(string world, string currency, string scope)
    {
        if (string.IsNullOrWhiteSpace(world) || string.IsNullOrWhiteSpace(currency)
            || scope.Length is < 1 or > 80 || scope.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new ArgumentException("Invalid world, currency or prototype scope.");
    }
    private static bool IsHash(string hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);
    private void Ready() { if (uncertain) throw new RecoveryException("Writer is blocked after uncertain publication."); }

    private sealed class Checkpoint(State snapshot) : IDisposable
    {
        internal State Snapshot { get; } = snapshot;
        internal List<Page> AccountPages { get; } = new();
        internal List<Page> ReceiptPages { get; } = new();
        private readonly IEnumerator<Account> accounts = snapshot.Accounts.Values.GetEnumerator();
        private readonly IEnumerator<Receipt> receipts = snapshot.Receipts.Values.GetEnumerator();
        private bool accountsDone;
        private bool receiptsDone;

        internal bool CopyStep(int maxRecords, JournalEngine engine)
        {
            var accountBatch = new List<Account>(); var receiptBatch = new List<Receipt>();
            for (int i = 0; i < maxRecords; i++)
            {
                if (!accountsDone)
                {
                    if (accounts.MoveNext()) { accountBatch.Add(accounts.Current); continue; }
                    accountsDone = true;
                }
                if (!receiptsDone)
                {
                    if (receipts.MoveNext()) { receiptBatch.Add(receipts.Current); continue; }
                    receiptsDone = true;
                }
                break;
            }
            // Append references only after every page in this step has been written successfully.
            // A failed step is abandoned, never retried with an advanced enumerator.
            try
            {
                var a = engine.WritePages(accountBatch, engine.limits.PageBytes);
                var r = engine.WritePages(receiptBatch, engine.limits.PageBytes);
                AccountPages.AddRange(a); ReceiptPages.AddRange(r);
            }
            catch { engine.checkpoint = null; Dispose(); throw; }
            return accountsDone && receiptsDone;
        }
        public void Dispose() { accounts.Dispose(); receipts.Dispose(); }
    }
}
