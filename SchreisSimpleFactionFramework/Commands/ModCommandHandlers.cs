using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;


namespace FactionFramework;

internal sealed class ModCommandHandlers(
    ICoreServerAPI api,
    FactionTypeService types,
    FactionService factions,
    FactionRequirementService requirements,
    FactionCreationService creation,
    FactionRemovalService removal,
    FactionInvitationService invitations,
    FactionMembershipService membership,
    FactionSynchronizationService synchronization,
    FactionGroupService groups,
    CurrencyService currency,
    ParcelService parcels,
    ParcelAdministratorTransferService ownership,
    ParcelPurchaseService? purchases,
    ParcelSaleService? sales,
    System.Func<ParcelRecord, string>? describeJournalSale = null) : IDisposable
{

    #region Shared lifecycle and responses

    private static readonly JsonSerializerOptions AuditJson = new() { WriteIndented = true };

    private readonly ParcelProtectionRepairService repairs = new(api, parcels);
    private long boundaryHighlightListener;

    public void Dispose()
    {
        api.Event.PlayerDisconnect -= OnCurrencyDisconnect;
        api.Event.PlayerDisconnect -= OnPlayerDisconnect;
        api.Event.CanPlaceOrBreakBlock -= parcels.CanModifySurveyMarker;
        parcels.FenceSurvey.Stop();
        if (boundaryHighlightListener != 0) api.Event.UnregisterGameTickListener(boundaryHighlightListener);
        parcels.BoundaryHighlight.ClearRegistered();
        currencyQuotes.Clear();
        workspaces.Clear();
        discards.Clear();
        repairs.Clear();
    }

    private static TextCommandResult EscapedResponse(FactionOperationResult result)
    {
        string message = NativeChatText.Escape(result.Message);
        return result.Succeeded ? TextCommandResult.Success(message) : TextCommandResult.Error(message);
    }

    private static long PositiveAmount(string input, string error)
        => long.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out long amount) && amount > 0 && amount <= CurrencyMath.MaxValue
            ? amount : throw new InvalidOperationException(error);

    internal void StartSessions()
    {
        api.Event.PlayerDisconnect += OnCurrencyDisconnect;
        api.Event.PlayerDisconnect += OnPlayerDisconnect;
        api.Event.CanPlaceOrBreakBlock += parcels.CanModifySurveyMarker;
        parcels.FenceSurvey.Start();
        boundaryHighlightListener = api.Event.RegisterGameTickListener(_ => parcels.RefreshBoundaryHighlights(), 1000);
    }

    #endregion

    #region Coffer

    private const string CofferHelp = "Use /coffer create; bind <ledger> <currency>; info; unbind; invalidate <ledger> <currency>; confirm <quoteCodeOrToken>.";

    internal TextCommandResult OnCoffer(TextCommandCallingArgs args, EconomyService service)
    {
        try
        {
            var p = (string[])args[0];
            var caller = args.Caller;
            FactionOperationResult result;
            BlockEntityEconomyCoffer Look() => caller.Player?.CurrentBlockSelection is BlockSelection selection && api.World.BlockAccessor.GetBlockEntity(selection.Position)is BlockEntityEconomyCoffer be ? be : throw new InvalidOperationException("Look at a placed Coffer.");
            if (p.Length == 1 && p[0] == "create")
                result = service.AcquireCoffer(caller);
            else if (p.Length == 3 && p[0] == "bind")
                result = service.BindCoffer(caller, p[1], p[2], Look().Pos);
            else if (p.Length == 1 && p[0] == "info")
            {
                var be = Look();
                service.LocalAccess(caller.Player!, be.Pos, EnumBlockAccessFlags.Use);
                if (string.IsNullOrEmpty(be.CofferId))
                    result = FactionOperationResult.Success("Unassigned Coffer.");
                else
                {
                    var link = service.Link(be.CofferId);
                    service.Resolve(caller, link.LedgerId, EconomyRight.View, false);
                    result = FactionOperationResult.Success($"Coffer {link.Id} | Ledger: {link.LedgerId} | Currency: {link.Currency} | Placed: {link.X.HasValue}");
                }
            }
            else if (p.Length == 1 && p[0] == "unbind")
            {
                var be = Look();
                service.LocalAccess(caller.Player!, be.Pos, EnumBlockAccessFlags.BuildOrBreak);
                var link = service.Link(be.CofferId);
                service.ManagedLink(caller, link.LedgerId, link.Currency);
                result = service.PreviewInvalidation(caller, link);
            }
            else if (p.Length == 3 && p[0] == "invalidate")
                result = service.PreviewInvalidation(caller, service.ManagedLink(caller, p[1], p[2]));
            else if (p.Length == 2 && p[0] == "confirm")
                result = service.ConfirmInvalidation(caller, p[1]);
            else
                throw new InvalidOperationException(CofferHelp);
            return EscapedResponse(result);
        }
        catch (Exception ex)
        {
            return TextCommandResult.Error(NativeChatText.Escape(ex.Message));
        }
    }

    internal static TextCommandResult OnJournalCoffer(TextCommandCallingArgs args, EconomyJournal.JournalCofferCommands service)
    {
        var caller = args.Caller;
        BlockPos Look() => caller.Player?.CurrentBlockSelection?.Position ?? throw new InvalidOperationException("Look at a placed Coffer.");
        try
        {
            return EscapedResponse(((string[])args[0]) switch
            {
                ["create"] => service.Create(caller),
                ["bind", var ledger, var currency] => service.Bind(caller, ledger, currency, Look()),
                ["info"] => service.Describe(caller, Look()),
                ["unbind"] => service.PreviewLocal(caller, Look()),
                ["invalidate", var ledger, var currency] => service.PreviewRemote(caller, ledger, currency),
                ["confirm", var token] => service.Confirm(caller, token),
                _ => FactionOperationResult.Error(CofferHelp)
            });
        }
        catch (Exception error) { return EscapedResponse(FactionOperationResult.Error(error.Message)); }
    }

    #endregion

    #region Currency

    private sealed record CurrencyQuote(string Payer, string Recipient, CurrencyCost Cost, string Fingerprint, DateTimeOffset Expires);
    private readonly PreviewStore<CurrencyQuote> currencyQuotes = new(q => q.Expires, owner: q => q.Payer);
    internal TextCommandResult OnCurrency(string operation, TextCommandCallingArgs args)
    {
        try
        {
            var p = operation == "confirm" ? (string[])args[0] : Enumerable.Range(0, args.Parsers.Count).Select(i => (string)args[i]).ToArray();
            var player = args.Caller.Player;
            IPlayer Player() => player ?? throw new InvalidOperationException("This command requires a player.");
            long Number(int index) => PositiveAmount(p[index], "Use a positive whole-number base-unit amount.");
            FactionOperationResult result;
            switch (operation)
            {
                case "pay":
                    var recipient = api.World.AllOnlinePlayers.SingleOrDefault(pl => pl.PlayerName.Equals(p[0], StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("Recipient must be online; use their exact player name.");
                    var cost = new CurrencyCost
                    {
                        CurrencyId = p[1],
                        BaseUnits = Number(2)
                    };
                    var preview = new CurrencyInventoryPlan(api.World);
                    var selection = currency.Prepare(preview, Player(), cost, recipient);
                    currencyQuotes.Prune(DateTimeOffset.UtcNow);
                    currencyQuotes.RemoveWhere(q => q.Payer == Player().PlayerUID);
                    string id = PreviewConfirmation.NewToken();
                    currencyQuotes[id] = new CurrencyQuote(Player().PlayerUID, recipient.PlayerUID, cost, currency.Fingerprint, DateTimeOffset.UtcNow.AddSeconds(60));
                    result = FactionOperationResult.Success($"Pay {currency.FormatAmount(cost.CurrencyId, cost.BaseUnits)} to {recipient.PlayerName}. Deduct value {currency.FormatAmount(cost.CurrencyId, selection.Paid)}; change value {currency.FormatAmount(cost.CurrencyId, selection.Change)}. Expires in 60 seconds."
                        + PreviewConfirmation.Prompt("/currency confirm ", id, FactionCommandArguments.Quote(recipient.PlayerName)));
                    break;
                case "confirm":
                    string confirmed = WalletConfirmation.Resolve(api, currencyQuotes, p, Player().PlayerUID, DateTimeOffset.UtcNow,
                        q => q.Payer, q => q.Recipient);
                    if (!currencyQuotes.TryGetValue(confirmed, out var quote))
                    {
                        result = currency.TransactionEconomy?.RecordedWalletPayment(confirmed, Player().PlayerUID)
                            ?? FactionOperationResult.Error("Payment preview is missing or expired. Request a new preview.");
                        break;
                    }
                    if (!currencyQuotes.TryMatch(confirmed, confirmed, Player().PlayerUID, DateTimeOffset.UtcNow, out quote))
                        throw new InvalidOperationException("Payment preview is missing or expired. Request a new preview.");
                    currencyQuotes.Remove(confirmed);
                    var target = api.World.AllOnlinePlayers.SingleOrDefault(pl => pl.PlayerUID == quote.Recipient) ?? throw new InvalidOperationException("Recipient is no longer online.");
                    result = currency.Pay(Player(), target, quote.Cost, confirmed, quote.Fingerprint);
                    break;
                case "transactions":
                    var walletPayments = currency.TransactionEconomy?.Data().TransactionEvidence.Where(t => t.WalletPayment != null) ?? [];
                    var walletLines = walletPayments.Select(t =>
                        (t.Utc, Line: $"{t.Id}: {t.State}; {t.Operation}; payer={PlayerDisplayName.Actor(api, t.Actor)}; destination={PlayerDisplayName.Resolve(api, t.WalletPayment!.RecipientUid)}; {t.WalletPayment.Amount} {t.WalletPayment.Currency}; {t.Utc}{RecordAlias.TransactionHint(t.Id)}"));
                    var journalLines = currency.Journal.Transactions.Where(t => !t.EvidenceOnly).Select(t =>
                        (Utc: t.CreatedUtc, Line: $"{t.Id}: {t.State}; {t.Kind}; payer={PlayerDisplayName.Actor(api, t.PayerUid)}; destination={(t.RecipientUid == null ? "consumed server fee" : PlayerDisplayName.Resolve(api, t.RecipientUid))}; {(t.Costs == null ? $"{t.Cost?.BaseUnits ?? 0} {t.Cost?.CurrencyId}" : string.Join(", ", t.Costs.Select(c => $"{c.BaseUnits} {c.CurrencyId}")))}; {t.CreatedUtc}{RecordAlias.TransactionHint(t.Id)}"));
                    result = FactionOperationResult.Success(NativeChatText.Escape(string.Join("\n", walletLines.Concat(journalLines).OrderByDescending(t => t.Utc).Take(20).Select(t => t.Line))));
                    break;
                case "transaction":
                    string reference = p[0];
                    if (RecordAlias.IsAlias(RecordAlias.Transaction, reference))
                    {
                        var wallets = currency.TransactionEconomy?.Data().TransactionEvidence.Where(t => t.WalletPayment != null).Select(t => t.Id) ?? [];
                        reference = RecordAlias.Resolve(RecordAlias.Transaction, reference,
                            wallets.Concat(currency.Journal.Transactions.Where(t => !t.EvidenceOnly).Select(t => t.Id)));
                    }
                    var wallet = currency.TransactionEconomy?.Transaction(reference);
                    if (wallet?.WalletPayment == null) wallet = null;
                    var transaction = currency.Journal.Transactions.SingleOrDefault(t => t.Id == reference && !t.EvidenceOnly);
                    object available = (object?)wallet ?? transaction
                        ?? throw new InvalidOperationException("Unknown currency transaction ID. For ledger transactions, use /ledger transaction.");
                    result = FactionOperationResult.Success(JsonSerializer.Serialize(available, AuditJson));
                    break;
                default:
                    result = OnCurrencyCatalogue(api, args.Caller, operation, p, currency.Snapshot, currency.Edit, currency.Load,
                        id => types.TryGetType(id, out _), currency.IsLoaded);
                    if (operation == "info" && result.Succeeded) result = FactionOperationResult.Success(NativeChatText.Escape(result.Message));
                    break;
            }

            if (result.Succeeded && args.Caller.HasPrivilege(Privilege.controlserver))
                api.Logger.Notification($"[FactionFramework] Currency command: {args.Caller.Player?.PlayerUID ?? "server"} {operation} {string.Join(" ", p)}");
            return result.Succeeded ? TextCommandResult.Success(string.IsNullOrEmpty(result.Message) ? "No currency records." : result.Message) : TextCommandResult.Error(result.Message);
        }
        catch (Exception ex)
        {
            return TextCommandResult.Error(ex.Message);
        }
    }

    private static FactionOperationResult OnCurrencyCatalogue(ICoreServerAPI api, Caller caller, string operation, string[] p,
        System.Func<CurrencyCatalogue> snapshot, System.Func<Action<CurrencyCatalogue>, FactionOperationResult> edit,
        System.Func<FactionOperationResult> reload, System.Func<string, bool> knownType, bool loaded)
    {
        IPlayer Player() => caller.Player ?? throw new InvalidOperationException("This command requires a player.");
        long Number(int index) => PositiveAmount(p[index], "Use a positive whole-number base-unit amount.");
        long DisplayNumber(int index) => long.TryParse(p[index], NumberStyles.None, CultureInfo.InvariantCulture, out long value)
            && value >= 0 ? value : throw new InvalidOperationException("Use a nonnegative whole-number amount.");
        CurrencyDefinition Find(CurrencyCatalogue c) => c.Currencies.TryGetValue(p[0], out var value) ? value : throw new InvalidOperationException("Unknown currency tag.");
        CurrencyItemDefinition Item(CurrencyDefinition c) => c.Items.Find(i => i.Id == p[1]) ?? throw new InvalidOperationException("Unknown currency-item ID.");
        CurrencyDefinition Definition(string tag) => (loaded ? snapshot().Currencies.GetValueOrDefault(tag)
            : throw new InvalidOperationException("No currency catalogue is loaded.")) ?? throw new InvalidOperationException("Unknown currency tag.");
        string FormatAmount(string tag, long value) => CurrencyAmountFormatter.BaseUnits(tag, Definition(tag), value);
        string FormatEquivalent(string tag, long value, string? entry = null) => entry == null
            ? CurrencyAmountFormatter.Breakdown(tag, Definition(tag), value) : CurrencyAmountFormatter.InDenomination(tag, Definition(tag), value, entry);
        FactionOperationResult result;
        switch (operation)
        {
            case "presets":
                if (!loaded)
                    throw new InvalidOperationException("No currency catalogue is loaded. Fix the file and run /currency reload.");
                var presets = snapshot().CapturePresets.OrderBy(d => d.Key, StringComparer.Ordinal).SelectMany(d => d.Value.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{d.Key}:{v.Key} ({(v.Key.EndsWith("-*") ? "prefix" : "exact")}); required attributes: " + (v.Value.RequiredAttributes.Count == 0 ? "none (item code only)" : string.Join(", ", v.Value.RequiredAttributes)))).ToArray();
                result = FactionOperationResult.Success(presets.Length == 0 ? "No capture presets are configured." : "Loaded capture presets:\n" + string.Join("\n", presets));
                break;
            case "list":
                result = FactionOperationResult.Success(string.Join("\n", snapshot().Currencies.Select(c => $"{c.Key}: {c.Value.DisplayName} ({(c.Value.Enabled ? "enabled" : "draft/disabled")}), {c.Value.Items.Count} items.")));
                break;
            case "info":
                result = FactionOperationResult.Success(CurrencyInfoFormatter.Format(p[0], snapshot()));
                break;
            case "held":
                var stack = Player().InventoryManager.ActiveHotbarSlot?.Itemstack;
                if (stack?.Item == null)
                    throw new InvalidOperationException("Hold an item first.");
                result = FactionOperationResult.Success(stack.Item.Code + "\nAttributes: " + stack.Attributes.ToJsonToken());
                break;
            case "create":
                result = edit(c =>
                {
                    if (!c.Currencies.TryAdd(p[0], new CurrencyDefinition { DisplayName = p[1] }))
                        throw new InvalidOperationException("Currency already exists.");
                });
                break;
            case "capture":
                result = CurrencyService.Capture(Player(), p[0], edit, api.Logger);
                break;
            case "name":
                result = edit(c => Item(Find(c)).DisplayName = p[2]);
                break;
            case "units":
                result = edit(c =>
                {
                    Find(c).BaseUnitName = p[1];
                    Find(c).BaseUnitPluralName = p[2];
                });
                break;
            case "plural":
                result = edit(c => Item(Find(c)).PluralDisplayName = p[2]);
                break;
            case "amount":
                result = FactionOperationResult.Success(FormatAmount(p[0], DisplayNumber(1)) + " (equivalent: " + FormatEquivalent(p[0], DisplayNumber(1)) + ").");
                break;
            case "equivalent":
                result = FactionOperationResult.Success(FormatEquivalent(p[0], DisplayNumber(1), p[2]));
                break;
            case "enableitem":
                result = edit(c => Item(Find(c)).Enabled = bool.Parse(p[2]));
                break;
            case "attributes":
                result = edit(c => CurrencyService.SetAttributes(c, p[0], p[1], p[2], p[3]));
                break;
            case "enable":
                result = edit(c => Find(c).Enabled = bool.Parse(p[1]));
                break;
            case "value":
                if (p[3] != "confirm")
                    throw new InvalidOperationException("Changing value changes existing coins' purchasing power. Append confirm to proceed.");
                result = edit(c => Item(Find(c)).BaseUnits = Number(2));
                break;
            case "move":
                result = edit(c =>
                {
                    var list = Find(c).Items;
                    var item = Item(Find(c));
                    long position = Number(2);
                    if (position > list.Count)
                        throw new InvalidOperationException("Position exceeds catalogue size.");
                    list.Remove(item);
                    list.Insert((int)position - 1, item);
                });
                break;
            case "removeitem":
                result = edit(c =>
                {
                    var d = Find(c);
                    d.Items.Remove(Item(d));
                });
                break;
            case "remove":
                result = edit(c =>
                {
                    if (c.FoundingCosts.Values.Any(cost => cost.CurrencyId == p[0]))
                        throw new InvalidOperationException("Currency is referenced by a founding cost.");
                    if (!c.Currencies.Remove(p[0]))
                        throw new InvalidOperationException("Unknown currency tag.");
                });
                break;
            case "reload":
                result = reload();
                break;
            case "cost":
                result = edit(c =>
                {
                    if (!knownType(p[0]))
                        throw new InvalidOperationException("Unknown faction type.");
                    c.FoundingCosts[p[0]] = new CurrencyCost
                    {
                        CurrencyId = p[1],
                        BaseUnits = Number(2)
                    };
                });
                break;
            case "clearcost":
                result = edit(c =>
                {
                    if (!c.FoundingCosts.Remove(p[0]))
                        throw new InvalidOperationException("No currency founding cost exists for that type.");
                });
                break;
            case "balance":
                var inventory = new CurrencyInventoryPlan(api.World);
                inventory.Include(Player());
                var items = CurrencyService.Resolve(api.World, snapshot(), p[0]).OrderedItems().ToArray();
                long total = 0;
                foreach (var item in items)
                    total = checked(total + checked(inventory.Count(Player(), s => CurrencyService.Matches(item, s)) * item.BaseUnits!.Value));
                result = FactionOperationResult.Success($"Carried balance: {FormatAmount(p[0], total)} (hotbar and bag-provided slots).");
                break;
            default: throw new InvalidOperationException("Unknown currency command.");
        }
        return result;
    }

    internal TextCommandResult OnCurrencyCommand(TextCommandCallingArgs args, string operation) => OnCurrency(operation, args);
    private void OnCurrencyDisconnect(IServerPlayer player)
    {
        currencyQuotes.RemoveWhere(q => q.Payer == player.PlayerUID);
    }

    internal static TextCommandResult OnJournalCurrency(TextCommandCallingArgs args, string operation, ICoreServerAPI api,
        EconomyJournal.JournalEconomyCommands service, EconomyJournal.JournalRuntime runtime)
    {
        var now = DateTimeOffset.UtcNow;
        try
        {
            var caller = args.Caller;
            var result = operation switch
            {
                "pay" => service.PreviewWallet(caller, (string)args[0], (string)args[1],
                    PositiveAmount((string)args[2], "Use a positive whole-number base-unit amount."), now),
                "confirm" => service.ConfirmWalletCommand(caller, (string[])args[0], now),
                "transaction" => service.Administration.Inspect(caller, (string)args[0]),
                "transactions" => service.RecentCurrencyTransactions(caller),
                _ => OnCurrencyCatalogue(api, caller, operation,
                    Enumerable.Range(0, args.Parsers.Count).Select(i => (string)args[i]).ToArray(),
                    runtime.CurrencySnapshot, edit => runtime.EditCurrencyCatalogue(caller, operation, edit, now),
                    () => runtime.ReloadCurrencyCatalogue(caller, now), runtime.HasCurrencyFactionType, runtime.IsReady)
            };
            return EscapedResponse(result);
        }
        catch (Exception error) { return EscapedResponse(FactionOperationResult.Error(error.Message)); }
    }

    #endregion

    #region Currency Credits

    internal TextCommandResult OnCurrencyLedger(TextCommandCallingArgs a, CurrencyLedgerService service)
    {
        return EscapedResponse(service.Inspect(a.Caller, (string[])a[0]));
    }

    internal static TextCommandResult OnJournalCurrencyLedger(TextCommandCallingArgs args, EconomyJournal.JournalHistoryCommands history)
    {
        try { return EscapedResponse(history.CurrencyLedger(args.Caller, (string[])args[0])); }
        catch (Exception error) { return EscapedResponse(FactionOperationResult.Error(error.Message)); }
    }

    #endregion

    #region Diplomacy

    internal TextCommandResult OnDiplomacy(TextCommandCallingArgs args)
        => EscapedResponse(factions.DiplomacyCommand(args.Caller, (string)args[0], (string[])args[1]));

    #endregion

    #region Faction

    private static string CharterPreview(string text) => text.Length > 240 ? text[..240] + "…" : text;
    private string DefaultCharter(FactionRecord faction, bool title) => types.TryGetType(faction.TypeId, out var type) ? title ? type.CharterTitle : type.CharterText : "Unavailable";
    internal static string DescribeDirectChildren(IEnumerable<FactionRecord> records, string parentId)
    {
        var names = records.Where(f => f.ParentResidenceId == parentId).Select(f => f.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        return names.Length == 0 ? "None" : string.Join(", ", names);
    }

    internal TextCommandResult OnAcceptInvitation(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        return EscapedResponse(invitations.Accept(player, (string)args[0]));
    }

    internal TextCommandResult OnAcceptLeader(TextCommandCallingArgs args) => EscapedResponse(factions.TransferLeadership(args.Caller.Player.PlayerUID, args.Caller.Player.HasPrivilege(Privilege.controlserver), (string)args[0]));
    internal TextCommandResult OnAffiliate(TextCommandCallingArgs args) => OnAffiliationOperation(args, "affiliate");
    internal TextCommandResult OnAffiliationOperation(TextCommandCallingArgs args, string operation)
    {
        if (args.Caller.Player is not IServerPlayer player)
            return TextCommandResult.Error("This command must be run by a player.");
        return EscapedResponse(factions.ChangeAffiliation(player.PlayerUID, player.HasPrivilege(Privilege.controlserver), ((string)args[0]).Trim(), ((string)args[1]).Trim(), operation));
    }

    internal TextCommandResult OnApproveAffiliation(TextCommandCallingArgs args) => OnAffiliationOperation(args, "approve");
    internal TextCommandResult OnApproveChildFounding(TextCommandCallingArgs args) => EscapedResponse(factions.ApproveChildFounding(args.Caller.Player, (string)args[0], ((string)args[1]).ToLowerInvariant(), (string)args[2]));
    internal TextCommandResult OnApproveParent(TextCommandCallingArgs args) => OnParentOperation(args, "approve");
    internal TextCommandResult OnCancelNomination(TextCommandCallingArgs args) => EscapedResponse(factions.CancelNomination(args.Caller.Player.PlayerUID, args.Caller.Player.HasPrivilege(Privilege.controlserver), (string)args[0]));
    internal TextCommandResult OnChangeParent(TextCommandCallingArgs args) => OnParentOperation(args, "change");
    internal TextCommandResult OnCheckInvitation(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        return EscapedResponse(invitations.CheckAcceptance(player, (string)args[0]));
    }

    internal TextCommandResult OnCheckLeave(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        return EscapedResponse(membership.CheckLeave(player, args[0] as string));
    }

    internal TextCommandResult OnCheckPlayerRequirements(TextCommandCallingArgs args)
    {
        //Checks to ensure FactionTypes config is loaded. 
        if (!types.IsLoaded)
        {
            return TextCommandResult.Error("Faction configuration is unavailable. " + "Ask an administrator to check it.");
        }

        //Checks to ensure command was made by a player and not the server.
        var player = args.Caller.Player;
        if (player == null)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        //checks to ensure the passed FactionType arg is a is a valid FactionType record.
        string id = (string)args[0];
        if (!types.TryGetType(id, out var type))
        {
            return TextCommandResult.Error(NativeChatText.Escape($"Faction type '{id}' does not exist."));
        }

        //If checks pass, runs faction requirements checker and sends its output to chat.
        return EscapedResponse(requirements.CheckPlayerRequirements(player, id, type, creation.GameplayFees));
    }

    internal TextCommandResult OnCreateChildFaction(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
            return TextCommandResult.Error("This command requires a server player.");
        creation.Create(args, ((string)args[0]).ToLowerInvariant(), ((string)args[1]).Trim(), result => player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification), ((string)args[2]).Trim());
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnCreateFaction(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a server player.");
        }

        string typeId = ((string)args[0]).ToLowerInvariant();
        string name = (string)args[1];
        creation.Create(args, typeId, name, result =>
        {
            player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        });
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnDeclineInvitation(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        return EscapedResponse(invitations.Decline(player, (string)args[0]));
    }

    internal TextCommandResult OnFactionInfo(TextCommandCallingArgs args)
    {
        IPlayer player = args.Caller.Player;
        if (player == null)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        if (!factions.IsLoaded)
        {
            return TextCommandResult.Error("Faction world data is unavailable.");
        }

        var selection = factions.SelectInspectionFaction(player, args[0] as string, out var faction);
        if (!selection.Succeeded || faction == null)
            return EscapedResponse(selection);
        var definitions = types.GetTypes();
        var records = factions.GetFactions();
        var membershipModel = new FactionMembershipModel(records, definitions);
        definitions.TryGetValue(faction.TypeId, out var definition);

        string FactionName(string? id) => records.Find(record => record.Id == id)?.Name ?? "None";

        bool isLeader = faction.LeaderUid == player.PlayerUID;
        string leader = PlayerDisplayName.Resolve(api, faction.LeaderUid) + (isLeader ? " (you)" : "");
        string role = faction.MemberUids.Contains(player.PlayerUID)
            ? FactionRanks.Rank(faction, player.PlayerUID).Name + (isLeader ? "" : " (direct)")
            : membershipModel.Beneficiaries(faction.Id).ContainsKey(player.PlayerUID)
                ? FactionRanks.Required(faction, FactionRankKind.Member).Name + " (inherited)"
                : "Administrator; no membership";
        long utc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string nominee = faction.LeadershipNomination is { } nomination
            ? PlayerDisplayName.Resolve(api, nomination.NomineeUid) + (nomination.ExpiresAtUnixSeconds <= utc ? " (expired)" : " (pending acceptance)")
            : "None";
        string parentApproval = faction.ParentAdmissionApproval is { } approval
            ? FactionName(approval.ParentId) + (approval.ExpiresAtUnixSeconds <= utc ? " (expired)" : " (approved)")
            : "None";
        string type = definition == null ? faction.TypeId : $"{definition.DisplayName} ({faction.TypeId})";
        string invitationLifetime = (faction.InvitationLifetimeMinutes ?? definition?.InvitationLifetimeMinutes) is { } minutes
            ? $"{minutes} minutes" : "Unavailable";

        return EscapedResponse(FactionOperationResult.Success(string.Join("\n",
        [
            $"Faction: {faction.Name}",
            $"Status: {(faction.RemovalPending ? "Removal pending" : "Active")}",
            $"Description: {faction.Description}",
            $"Charter title: {CharterPreview(faction.CharterTitle ?? DefaultCharter(faction, true))}",
            $"Charter text: {CharterPreview(faction.CharterText ?? DefaultCharter(faction, false))}",
            $"Admission mode: {faction.Admission.Mode}",
            $"Entry rank: {FactionRanks.Resolve(faction, faction.RankData!.EntryRankId)!.Name}",
            $"Child-leader minimum: {FactionService.ChildLeaderMinimum(faction).Name} [{faction.ChildLeaderMinimumRankId}]",
            $"Invitation lifetime: {invitationLifetime}",
            $"Type: {type}",
            $"Parent: {FactionName(faction.ParentResidenceId)}",
            $"Direct children: {DescribeDirectChildren(records, faction.Id)}",
            factions.DescribeSeparation(faction),
            factions.DescribeAffiliations(faction.Id),
            $"Leader: {leader}",
            $"Direct members: {faction.MemberUids.Count}",
            $"Effective members: {membershipModel.Effective(faction.Id).Count}",
            $"Principal residence: {membershipModel.PrincipalResidence(player.PlayerUID)?.Name ?? "None"}",
            $"Your role: {role}",
            $"Leadership nominee: {nominee}",
            $"Native ownership recovery: {(faction.OwnershipTransition == null ? "None" : "Pending; use /factionsync")}",
            $"Parent admission approval: {parentApproval}"
        ])));
    }

    internal TextCommandResult OnFactionInspection(TextCommandCallingArgs args, bool tree)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        var parsed = FactionService.ParseInspectionRequest(args[0] as string, args[1] as string, out var name, out int page);
        if (!parsed.Succeeded)
            return EscapedResponse(parsed);
        return EscapedResponse(tree ? factions.DescribeTree(player, name, page) : factions.ListMembers(player, name, page));
    }

    internal TextCommandResult OnFactionParcelPolicy(TextCommandCallingArgs args)
        => EscapedResponse(factions.ConfigureParcelPolicy(args.Caller, (string)args[0], (string[])args[1]));

    internal TextCommandResult OnFactionSync(TextCommandCallingArgs args) => EscapedResponse(synchronization.Reconcile());

    internal TextCommandResult OnFactionTree(TextCommandCallingArgs args) => OnFactionInspection(args, true);
    internal TextCommandResult OnInvitePlayer(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        return EscapedResponse(invitations.Invite(player, (string)args[0], args[1] as string));
    }

    internal TextCommandResult OnIssueBlankCharter(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player || !player.HasPrivilege(Privilege.controlserver))
            return TextCommandResult.Error("Only an in-game server administrator can issue Blank Charters.");
        string typeId = ((string)args[0]).ToLowerInvariant();
        if (!types.IsLoaded || !types.TryGetType(typeId, out var type) || !type.Enabled)
            return TextCommandResult.Error("Choose a known, enabled faction type.");
        if (api.World.GetItem(new AssetLocation(ItemBlankFactionCharter.ItemCode)) is not ItemBlankFactionCharter item)
            return TextCommandResult.Error("The Blank Charter item is unavailable.");
        var stack = new ItemStack(item, 1);
        stack.Attributes.SetString(ItemBlankFactionCharter.TypeAttribute, typeId);
        if (!player.InventoryManager.TryGiveItemstack(stack, slotNotifyEffect: true))
            return TextCommandResult.Error("Make room in your inventory to receive the Blank Charter.");
        return TextCommandResult.Success($"Issued a Blank Charter for {NativeChatText.Escape(type.DisplayName)} ({typeId}).");
    }

    internal TextCommandResult OnKickDescendants(TextCommandCallingArgs args) => OnKickMember(args, true);
    internal TextCommandResult OnKickDirect(TextCommandCallingArgs args) => OnKickMember(args, false);
    internal TextCommandResult OnKickMember(TextCommandCallingArgs args, bool includeDescendants)
    {
        if (args.Caller.Player is not IServerPlayer player)
            return TextCommandResult.Error("This command must be run by a player.");
        return EscapedResponse(factions.KickMember(player, (string)args[0], (string)args[1], includeDescendants));
    }

    internal TextCommandResult OnLeaderNomination(TextCommandCallingArgs args, bool force)
    {
        var player = args.Caller.Player;
        var target = api.PlayerData.GetPlayerDataByLastKnownName((string)args[0]);
        if (target == null)
            return TextCommandResult.Error("That player is not known to this server.");
        bool admin = player.HasPrivilege(Privilege.controlserver);
        string? leaveOption = force ? null : args[2] as string;
        if (leaveOption != null && !leaveOption.Equals("leave", StringComparison.OrdinalIgnoreCase))
            return TextCommandResult.Error("Use /faction nominateleader \"player\" \"faction\" [leave].");
        return EscapedResponse(force ? factions.TransferLeadership(player.PlayerUID, admin, (string)args[1], target.PlayerUID) : factions.NominateLeader(player.PlayerUID, admin, (string)args[1], target.PlayerUID, leaveOption != null));
    }

    internal TextCommandResult OnLeaveFaction(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        FactionOperationResult result = membership.Leave(player, args[0] as string);
        player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnListFactions(TextCommandCallingArgs args)
    {
        if (!factions.IsLoaded)
        {
            return TextCommandResult.Error("Faction world data is unavailable. Check the server log.");
        }

        var records = factions.GetFactions();
        if (records.Count == 0)
        {
            return TextCommandResult.Success("No factions have been founded in this world.");
        }

        var lines = new List<string>();
        foreach (var faction in records)
        {
            lines.Add($"{faction.Name} | Type: {faction.TypeId}" + $" | Members: {faction.MemberUids.Count}");
        }

        return TextCommandResult.Success(NativeChatText.Escape(string.Join("\n", lines)));
    }

    internal TextCommandResult OnListInvitations(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        return EscapedResponse(invitations.ListInvitations(player));
    }

    internal TextCommandResult OnListMembers(TextCommandCallingArgs args) => OnFactionInspection(args, false);
    internal TextCommandResult OnListOutgoingInvitations(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        return EscapedResponse(invitations.ListOutgoingInvitations(player, args[0] as string));
    }

    internal TextCommandResult OnNominateLeader(TextCommandCallingArgs args) => OnLeaderNomination(args, false);
    internal TextCommandResult OnParentOperation(TextCommandCallingArgs args, string operation)
    {
        var player = args.Caller.Player;
        bool admin = player.HasPrivilege(Privilege.controlserver);
        return EscapedResponse(operation == "change" ? factions.ChangeParent(player.PlayerUID, admin, ((string)args[0]).Trim(), ((string)args[1]).Trim()) : factions.ApproveParent(player.PlayerUID, admin, ((string)args[0]).Trim(), ((string)args[1]).Trim(), operation == "revoke"));
    }

    internal TextCommandResult OnRecoverDeparture(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        FactionOperationResult result = membership.RecoverDeparture(player);
        player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnRecoverInvitation(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        FactionOperationResult result = invitations.RecoverAcceptance(player);
        player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnRefreshMemberList(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        return EscapedResponse(synchronization.ReconcileForAuthorizedFaction(player, args[0] as string));
    }

    internal TextCommandResult OnRemoveFaction(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        string name = (string)args[0];
        removal.Remove(args, name, result =>
        {
            api.Logger.Notification("[FactionFramework] Removal chat callback reached. " + $"Success: {result.Succeeded} | " + $"Message: {result.Message}");
            player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
            api.Logger.Notification("[FactionFramework] Removal SendMessage returned.");
        });
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnRevokeAffiliation(TextCommandCallingArgs args) => OnAffiliationOperation(args, "revoke");
    internal TextCommandResult OnRevokeChildFounding(TextCommandCallingArgs args) => EscapedResponse(factions.ApproveChildFounding(args.Caller.Player, (string)args[0], ((string)args[1]).ToLowerInvariant(), (string)args[2], true));
    internal TextCommandResult OnRevokeInvitation(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be run by a player.");
        }

        return EscapedResponse(invitations.Revoke(player, (string)args[0], args[1] as string));
    }

    internal TextCommandResult OnRevokeParent(TextCommandCallingArgs args) => OnParentOperation(args, "revoke");
    internal TextCommandResult OnSetLeader(TextCommandCallingArgs args) => OnLeaderNomination(args, true);
    internal TextCommandResult OnUnaffiliate(TextCommandCallingArgs args) => OnAffiliationOperation(args, "unaffiliate");
    #endregion

    #region Faction Admissions

    internal TextCommandResult OnAdmission(TextCommandCallingArgs args)
        => EscapedResponse(factions.AdmissionCommand(args.Caller.Player, (string)args[0], (string[])args[1]));
    internal TextCommandResult OnApplication(TextCommandCallingArgs args)
        => EscapedResponse(factions.ApplicationCommand(args.Caller.Player, (string)args[0], (string[])args[1]));
    internal TextCommandResult OnApply(TextCommandCallingArgs args)
        => EscapedResponse(factions.ApplyForMembership(args.Caller.Player, (string)args[0]));
    internal TextCommandResult OnBlockAdmission(TextCommandCallingArgs args)
        => EscapedResponse(factions.BlockAdmissionCommand(args.Caller.Player, (string)args[0], new[] { "block" }.Concat((string[])args[1]).ToArray()));
    internal TextCommandResult OnJoinOpen(TextCommandCallingArgs args)
        => EscapedResponse(factions.JoinOpenFaction(args.Caller.Player, (string)args[0]));
    internal TextCommandResult OnListAdmissionBlocks(TextCommandCallingArgs args)
        => EscapedResponse(factions.BlockAdmissionCommand(args.Caller.Player, (string)args[0], new[] { "list" }.Concat((string[])args[1]).ToArray()));
    internal TextCommandResult OnUnblockAdmission(TextCommandCallingArgs args)
        => EscapedResponse(factions.BlockAdmissionCommand(args.Caller.Player, (string)args[0], new[] { "unblock" }.Concat((string[])args[1]).ToArray()));

    #endregion

    internal TextCommandResult OnRecoverRemovalMembership(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        int groupId = (int)args[0];
        groups.RecoverRemovalMembership(args, groupId, result =>
        {
            player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        });
        return TextCommandResult.Deferred;
    }

#if SSFF_DEVELOPER_DIAGNOSTICS
    #region Faction Diagnostics

    private readonly Dictionary<string, FactionGroupService.RemovalMembershipSnapshot> membershipSnapshots = new();
    private readonly Dictionary<string, FactionNativeGroupAdapter.AddedMembership> invitationTestMemberships = new(StringComparer.Ordinal);
    // METHODS
    internal TextCommandResult OnArmAdminRemovalFailure(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        FactionOperationResult result = groups.ArmAdminRemovalFailure(player);
        return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
    }

    internal TextCommandResult OnArmMembershipRestoreFailure(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        FactionOperationResult result = groups.ArmMembershipRestoreFailure(player);
        return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
    }

    internal TextCommandResult OnCancelAdminRemovalFailure(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        FactionOperationResult result = groups.CancelAdminRemovalFailure(player);
        return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
    }

    internal TextCommandResult OnCancelCreationFailure(TextCommandCallingArgs args) => TextCommandResult.Success(factions.CancelCreationFailureTest(args.Caller.Player.PlayerUID).Message);
    internal TextCommandResult OnCancelMembershipRestoreFailure(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        FactionOperationResult result = groups.CancelMembershipRestoreFailure(player);
        return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
    }

    internal TextCommandResult OnCancelRemovalCompletionFailure(TextCommandCallingArgs args) => OnSetRemovalCompletionFailure(args, false);
    internal TextCommandResult OnCaptureMembership(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        if (membershipSnapshots.ContainsKey(player.PlayerUID))
        {
            return TextCommandResult.Error("You already have a captured membership. " + "Restore it before capturing another.");
        }

        var group = api.Groups.GetPlayerGroupByName("FFMembershipTest");
        if (group == null || group.OwnerUID != player.PlayerUID)
        {
            return TextCommandResult.Error("Create FFMembershipTest with your account first. " + "This diagnostic requires you to be its recorded owner.");
        }

        FactionOperationResult result = groups.CaptureRemovalMembership(args, group.Uid, out var snapshot);
        if (!result.Succeeded)
        {
            return TextCommandResult.Error(result.Message);
        }

        if (snapshot == null)
        {
            return TextCommandResult.Error("No membership snapshot was returned.");
        }

        membershipSnapshots.Add(player.PlayerUID, snapshot);
        return TextCommandResult.Success(result.Message);
    }

    internal TextCommandResult OnCheckNativeGroupChange(TextCommandCallingArgs args)
    {
        int groupId = (int)args[0];
        if (!api.Groups.PlayerGroupsById.ContainsKey(groupId))
        {
            return TextCommandResult.Error($"Native group {groupId} does not exist.");
        }

        FactionOperationResult result = factions.CheckDirectNativeGroupChange(groupId);
        return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
    }

    internal TextCommandResult OnCheckRemovalRecovery(TextCommandCallingArgs args)
    {
        FactionOperationResult result = factions.CheckPlayerMembershipRecoveries((int)args[0]);
        return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
    }

    internal TextCommandResult OnConfirmTestGroupRemoval(TextCommandCallingArgs args) => OnRemoveTestGroup(args, true);
    internal TextCommandResult OnCreateTestGroup(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a server player.");
        }

        groups.CreateOwnedGroup(args, "FFServiceTest", (result, groupId) =>
        {
            string status = result.Succeeded ? "SUCCESS" : "ERROR";
            player.SendMessage(GlobalConstants.GeneralChatGroup, $"{status}: {result.Message}", EnumChatType.Notification);
        });
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnFailNextCreation(TextCommandCallingArgs args)
    {
        FactionOperationResult result = factions.ArmCreationFailureTest(args.Caller.Player.PlayerUID);
        return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
    }

    internal TextCommandResult OnFailRemovalCompletion(TextCommandCallingArgs args) => OnSetRemovalCompletionFailure(args, true);
    internal TextCommandResult OnInspectGroups(TextCommandCallingArgs args)
    {
        IPlayer player = args.Caller.Player;
        if (player == null)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        var groups = api.Groups.PlayerGroupsById;
        var memberships = player.GetGroups();
        var lines = new List<string>
        {
            $"Registered native groups: {groups.Count}",
            $"Your native memberships: {memberships.Length}"};
        foreach (var membership in memberships)
        {
            lines.Add($"Membership: {membership.GroupName}" + $" | ID: {membership.GroupUid}" + $" | Level: {membership.Level}");
            if (!groups.TryGetValue(membership.GroupUid, out var group))
            {
                lines.Add("  No matching group record was found.");
                continue;
            }

            bool callerIsOwner = group.OwnerUID == player.PlayerUID;
            lines.Add($"  Registered name: {group.Name}" + $" | Owner is you: {callerIsOwner}" + $" | Join policy: {group.JoinPolicy}");
        }

        return TextCommandResult.Success(NativeChatText.Escape(string.Join("\n", lines)));
    }

    internal TextCommandResult OnRemoveTestGroup(TextCommandCallingArgs args, bool confirm)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a server player.");
        }

        var group = api.Groups.GetPlayerGroupByName("FFServiceTest");
        if (group == null)
        {
            return TextCommandResult.Error("The disposable group FFServiceTest does not exist.");
        }

        groups.DisbandOwnedGroup(args, group.Uid, confirm, result =>
        {
            string status = result.Succeeded ? "SUCCESS" : "ERROR";
            string next = result.Succeeded && !confirm ? " Use /factiongroupdebug confirmremove to confirm." : "";
            player.SendMessage(GlobalConstants.GeneralChatGroup, $"{status}: {result.Message}{next}", EnumChatType.Notification);
        });
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnRequestTestGroupRemoval(TextCommandCallingArgs args) => OnRemoveTestGroup(args, false);
    internal TextCommandResult OnRestoreMembership(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        if (!membershipSnapshots.TryGetValue(player.PlayerUID, out var snapshot))
        {
            return TextCommandResult.Error("You do not have a captured membership.");
        }

        groups.RestoreRemovalMembership(args, snapshot, result =>
        {
            if (result.Succeeded)
            {
                membershipSnapshots.Remove(player.PlayerUID);
            }

            player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        });
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnSetRemovalCompletionFailure(TextCommandCallingArgs args, bool enabled)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        if (!player.HasPrivilege(Privilege.controlserver))
        {
            return TextCommandResult.Error("This diagnostic requires administrator privileges.");
        }

        string name = (string)args[0];
        FactionOperationResult result = factions.SetRemovalCompletionFailureTest(name, enabled);
        return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
    }

    internal TextCommandResult OnTestAcceptanceRecovery(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        FactionOperationResult result = invitations.TestAcceptanceRecovery(player);
        player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnTestDepartureRecovery(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        FactionOperationResult result = membership.TestDepartureRollback(player, simulateRestorationFailure: true);
        player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnTestDepartureRollback(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        FactionOperationResult result = membership.TestDepartureRollback(player);
        player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnTestFactionAccess(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This diagnostic requires a server player.");
        }

        if (!player.HasPrivilege(Privilege.controlserver) || !player.HasPrivilege(Privilege.manageotherplayergroups))
        {
            return TextCommandResult.Error("This diagnostic requires controlserver " + "and manageotherplayergroups privileges.");
        }

        if (!factions.IsLoaded || player.ConnectionState != EnumClientState.Playing)
        {
            return TextCommandResult.Error("Faction data must be loaded and you must be fully connected.");
        }

        int access = (int)args[0];
        if (access != -1 && access != 1 && access != 3)
        {
            return TextCommandResult.Error("Use -1 for no native membership, " + "1 for Member, or 3 for Owner.");
        }

        FactionRecord? faction = factions.GetPlayerFaction(player.PlayerUID);
        if (faction == null || faction.Name != "FFAdminRemovalTest" || faction.LeaderUid != player.PlayerUID || faction.MemberUids.Count != 1 || !faction.MemberUids.Contains(player.PlayerUID))
        {
            return TextCommandResult.Error("This diagnostic requires a faction named " + "'FFAdminRemovalTest' with you as its leader " + "and only member.");
        }

        if (faction.RemovalPending || faction.MembershipRecovery != null)
        {
            return TextCommandResult.Error("Resolve the faction's pending removal or recovery first.");
        }

        if (!faction.NativeGroupId.HasValue || !api.Groups.PlayerGroupsById.TryGetValue(faction.NativeGroupId.Value, out var group))
        {
            return TextCommandResult.Error("The test faction's native group is missing.");
        }

        if (!Guid.TryParse(faction.Id, out Guid factionId))
        {
            return TextCommandResult.Error("The test faction identifier is invalid.");
        }

        string expectedName = FactionNativeGroupNaming.Build(group.Uid, faction.Name);
        if (group.Name != expectedName || group.OwnerUID != player.PlayerUID)
        {
            return TextCommandResult.Error("The native group does not match the test faction.");
        }

        FactionOperationResult recoveryCheck = factions.CheckPlayerMembershipRecoveries(group.Uid);
        if (!recoveryCheck.Succeeded)
        {
            return TextCommandResult.Error(recoveryCheck.Message);
        }

        if (groups.HasPendingMembershipRecovery(group.Uid))
        {
            return TextCommandResult.Error("Resolve the group's administrator membership recovery first.");
        }

        var currentMembership = player.GetGroup(group.Uid);
        if (currentMembership != null && (currentMembership.GroupUid != group.Uid || (currentMembership.Level != EnumPlayerGroupMemberShip.Member && currentMembership.Level != EnumPlayerGroupMemberShip.Owner)))
        {
            return TextCommandResult.Error("The existing native membership has unexpected identity or access. " + "No membership was changed.");
        }

        EnumPlayerGroupMemberShip? requestedLevel = access == -1 ? null : (EnumPlayerGroupMemberShip)access;
        groups.SetRemovalCallerMembership(args, group.Uid, requestedLevel, result =>
        {
            player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        });
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnTestInvitationJoin(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        if (invitationTestMemberships.ContainsKey(player.PlayerUID))
        {
            return TextCommandResult.Error("You already have a test membership awaiting rollback. " + "Run /factiongroupdebug testinviterollback.");
        }

        if (!factions.IsLoaded)
        {
            return TextCommandResult.Error("Faction data must be loaded before running this test.");
        }

        var group = api.Groups.GetPlayerGroupByName("FFMembershipTest");
        if (group == null || group.OwnerUID != player.PlayerUID)
        {
            return TextCommandResult.Error("This test requires FFMembershipTest " + "with your player as its recorded owner.");
        }

        foreach (var faction in factions.GetFactions())
        {
            if (faction.NativeGroupId == group.Uid)
            {
                return TextCommandResult.Error("The test group is linked to a faction. " + "This diagnostic will not change it.");
            }
        }

        var adapter = new FactionNativeGroupAdapter(api);
        FactionNativeGroupAdapter.AddedMembership? added = null;
        try
        {
            FactionOperationResult result = adapter.AddMember(player, group.Uid, out added);
            if (added != null)
            {
                invitationTestMemberships[player.PlayerUID] = added;
            }

            if (!result.Succeeded)
            {
                return TextCommandResult.Error(result.Message);
            }

            adapter.RefreshPlayerGroups(player);
            return TextCommandResult.Success("Test membership added. Check the FFMembershipTest " + "chat channel, then return to General and run " + "/factiongroupdebug testinviterollback.");
        }
        catch (Exception exception)
        {
            // Preserve the rollback record even if a later step throws.
            if (added != null)
            {
                invitationTestMemberships[player.PlayerUID] = added;
            }

            api.Logger.Error("[FactionFramework] Invitation join diagnostic failed: " + exception);
            return TextCommandResult.Error("The join diagnostic encountered an error. " + "Check the server log." + (added != null ? " Run /factiongroupdebug testinviterollback " + "to clean up the attempted membership." : ""));
        }
    }

    internal TextCommandResult OnTestInvitationRollback(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        if (!invitationTestMemberships.TryGetValue(player.PlayerUID, out var added))
        {
            return TextCommandResult.Error("You have no invitation-test membership " + "awaiting rollback in this session.");
        }

        var adapter = new FactionNativeGroupAdapter(api);
        try
        {
            FactionOperationResult result = adapter.RollbackAddedMember(added);
            if (!result.Succeeded)
            {
                return TextCommandResult.Error(result.Message);
            }

            adapter.RefreshPlayerGroups(player);
            invitationTestMemberships.Remove(player.PlayerUID);
            return TextCommandResult.Success("Test membership rolled back. " + "The FFMembershipTest group still exists, " + "but your membership and its chat channel " + "should now be absent.");
        }
        catch (Exception exception)
        {
            api.Logger.Error("[FactionFramework] Invitation rollback diagnostic " + "failed: " + exception);
            return TextCommandResult.Error("The rollback diagnostic encountered an error. " + "Its rollback record has been retained. " + "Check the server log before retrying.");
        }
    }

    internal TextCommandResult OnTestMembership(TextCommandCallingArgs args)
    {
        if (args.Caller.Player is not IServerPlayer player)
        {
            return TextCommandResult.Error("This command must be used by a player.");
        }

        const string testGroupName = "FFMembershipTest";
        var group = api.Groups.GetPlayerGroupByName(testGroupName);
        if (group == null)
        {
            return TextCommandResult.Error("First create the disposable group with " + "/group create FFMembershipTest.");
        }

        if (group.OwnerUID != player.PlayerUID)
        {
            return TextCommandResult.Error("This diagnostic only operates on a test group " + "whose recorded owner is you.");
        }

        int access = (int)args[0];
        EnumPlayerGroupMemberShip? requestedLevel = access == -1 ? null : (EnumPlayerGroupMemberShip)access;
        groups.SetRemovalCallerMembership(args, group.Uid, requestedLevel, result =>
        {
            player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), EnumChatType.Notification);
        });
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnTestOfflineCleanup(TextCommandCallingArgs args)
    {
        const int targetGroupId = 501;
        const int unrelatedGroupId = 502;
        PlayerGroupMembership MakeMembership(int groupId)
        {
            return new PlayerGroupMembership
            {
                GroupUid = groupId,
                GroupName = $"DiagnosticGroup{groupId}",
                Level = EnumPlayerGroupMemberShip.Member
            };
        }

        var offlineMemberships = new Dictionary<int, PlayerGroupMembership>
        {
            [targetGroupId] = MakeMembership(targetGroupId),
            [unrelatedGroupId] = MakeMembership(unrelatedGroupId)
        };
        var connectedMemberships = new Dictionary<int, PlayerGroupMembership>
        {
            [targetGroupId] = MakeMembership(targetGroupId)
        };
        var membershipsByPlayer = new Dictionary<string, Dictionary<int, PlayerGroupMembership>>
        {
            ["test-offline"] = offlineMemberships,
            ["test-connected"] = connectedMemberships
        };
        var connectedPlayerUids = new HashSet<string>
        {
            "test-connected"
        };
        // Test 1: A connected player's reference blocks all cleanup.
        var blocked = FactionMembershipCleanup.RemoveOfflineReferences(targetGroupId, membershipsByPlayer, connectedPlayerUids, out int blockedCount);
        if (blocked.Succeeded || blockedCount != 0 || offlineMemberships.Count != 2 || !offlineMemberships.ContainsKey(targetGroupId) || !offlineMemberships.ContainsKey(unrelatedGroupId) || connectedMemberships.Count != 1 || !connectedMemberships.ContainsKey(targetGroupId))
        {
            return TextCommandResult.Error("FAIL: Connected-player protection changed data " + "or failed to reject cleanup.");
        }

        // Test 2: With both players offline, remove both target references.
        connectedPlayerUids.Clear();
        var cleaned = FactionMembershipCleanup.RemoveOfflineReferences(targetGroupId, membershipsByPlayer, connectedPlayerUids, out int cleanedCount);
        if (!cleaned.Succeeded || cleanedCount != 2 || offlineMemberships.Count != 1 || !offlineMemberships.ContainsKey(unrelatedGroupId) || offlineMemberships.ContainsKey(targetGroupId) || connectedMemberships.Count != 0)
        {
            return TextCommandResult.Error("FAIL: Offline cleanup did not remove exactly " + "the two target references.");
        }

        // Test 3: Running cleanup again must be harmless.
        var repeated = FactionMembershipCleanup.RemoveOfflineReferences(targetGroupId, membershipsByPlayer, connectedPlayerUids, out int repeatedCount);
        if (!repeated.Succeeded || repeatedCount != 0 || offlineMemberships.Count != 1 || !offlineMemberships.ContainsKey(unrelatedGroupId) || connectedMemberships.Count != 0)
        {
            return TextCommandResult.Error("FAIL: Repeated cleanup was not harmless.");
        }

        // Test 4: A connected player without the target reference
        // must not prevent cleanup of someone else's offline reference.
        offlineMemberships[targetGroupId] = MakeMembership(targetGroupId);
        connectedPlayerUids.Add("test-connected");
        var unrelatedConnection = FactionMembershipCleanup.RemoveOfflineReferences(targetGroupId, membershipsByPlayer, connectedPlayerUids, out int finalCount);
        if (!unrelatedConnection.Succeeded || finalCount != 1 || offlineMemberships.Count != 1 || !offlineMemberships.ContainsKey(unrelatedGroupId) || connectedMemberships.Count != 0)
        {
            return TextCommandResult.Error("FAIL: An unrelated connected player blocked cleanup " + "or cleanup changed unrelated memberships.");
        }

        return TextCommandResult.Success("PASS: All four in-memory cleanup tests succeeded. " + "No game player records were used or changed.");
    }

    #endregion
#endif

    #region Faction Ranks

    internal TextCommandResult OnFactionRankCommand(TextCommandCallingArgs args, string operation) => OnRankOperation(args, operation);
    internal TextCommandResult OnRankOperation(TextCommandCallingArgs args, string operation)
    {
        string[] parts = operation switch
        {
            "rank" or "promotion" or "childleader" => new[]
            {
                (string)args[0]
            }.Concat(args[1] as string[] ?? Array.Empty<string>()).ToArray(),
            "setrank" or "config" => new[]
            {
                (string)args[0],
                (string)args[1],
                (string)args[2]
            },
            "access" or "audit" => args[1] is string option ? new[]
            {
                (string)args[0],
                option
            }

            : new[]
            {
                (string)args[0]
            },
            _ => new[]
            {
                (string)args[0]
            }
        };
        if (parts.Any(p => string.IsNullOrWhiteSpace(p)))
            return TextCommandResult.Error("Faction names and options must be nonempty. Enclose values containing spaces in double quotes.");
        var actor = args.Caller.Player;
        FactionOperationResult result;
        switch (operation)
        {
            case "ranks" when parts.Length == 1:
                result = factions.DescribeRanks(actor, parts[0]);
                break;
            case "childleader":
                result = factions.ChildLeaderPolicy(actor, parts[0], parts.Skip(1).ToArray());
                break;
            case "approvechildleader" when parts.Length == 1:
                result = factions.ApproveChildLeader(actor, parts[0], false);
                break;
            case "revokechildleader" when parts.Length == 1:
                result = factions.ApproveChildLeader(actor, parts[0], true);
                break;
            case "rank" when parts.Length >= 2:
                result = factions.ConfigureRanks(actor, parts[0], parts.Skip(1).ToArray());
                break;
            case "setrank" when parts.Length == 3:
                result = factions.AssignRank(actor, parts[0], parts[1], parts[2]);
                break;
            case "config" when parts.Length == 3:
                result = factions.ConfigureFaction(actor, parts[0], parts[1], parts[2]);
                break;
            case "access" when parts.Length <= 2:
                result = factions.DescribeAccess(actor, parts[0], parts.Length == 2 ? parts[1] : null);
                break;
            case "promotion":
                result = parts.Length == 1 ? factions.InspectPromotion(actor, parts[0]) : factions.ConfigurePromotion(actor, parts[0], parts.Skip(1).ToArray());
                break;
            case "submitpromotion" when parts.Length == 1 && actor is Vintagestory.API.Server.IServerPlayer player:
                result = factions.SubmitPromotion(player, parts[0]);
                break;
            case "audit" when parts.Length <= 2:
                int page = 1;
                if (parts.Length == 2 && (!int.TryParse(parts[1], out page) || page < 1))
                    return TextCommandResult.Error("Page must be positive.");
                result = factions.ReadAudit(actor, parts[0], page);
                break;
            default:
                return TextCommandResult.Error($"Invalid arguments for /faction {operation}. Quote each name or value containing spaces and use the documented argument order.");
        }

        return EscapedResponse(result);
    }

    #endregion

    #region Faction Tags

    internal TextCommandResult OnCreateFactionTag(TextCommandCallingArgs args) => EscapedResponse(types.SetCharterTagText((string)args[0], (string)args[1]));
    internal TextCommandResult OnListTags(TextCommandCallingArgs args)
    {
        if (!types.IsLoaded)
        {
            return TextCommandResult.Error("Faction configuration is unavailable.");
        }

        var tags = types.GetCharterTags();
        if (tags.Count == 0)
        {
            return TextCommandResult.Success("No charter tags are configured.");
        }

        var lines = new List<string>
        {
            "Configured charter tags:"
        };
        foreach (var entry in tags)
        {
            string placeholder = "{" + entry.Key + "}";
            CharterTagDefinition definition = entry.Value;
            if (definition.Text != null)
            {
                lines.Add($"{placeholder} | Text: \"{definition.Text}\"");
            }
            else
            {
                lines.Add($"{placeholder} | Source: {definition.Source}");
            }
        }

        return TextCommandResult.Success(NativeChatText.Escape(string.Join("\n", lines)));
    }

    internal TextCommandResult OnRemoveFactionTag(TextCommandCallingArgs args) => EscapedResponse(types.RemoveCharterTag((string)args[0]));
    internal TextCommandResult OnSetFactionTag(TextCommandCallingArgs args) => EscapedResponse(types.BindCharterTagSource((string)args[0], (string)args[1]));
    #endregion

    #region Faction Types

    internal TextCommandResult OnCheckRequirements(TextCommandCallingArgs args)
    {
        if (!types.IsLoaded)
        {
            return TextCommandResult.Error("No valid configuration is loaded. " + "Fix the config file and run /factiontype reload first.");
        }

        string id = (string)args[0];
        if (!types.TryGetType(id, out var type))
        {
            return TextCommandResult.Error(NativeChatText.Escape($"Faction type '{id}' does not exist."));
        }

        return EscapedResponse(requirements.CheckConfiguredItems(id, type));
    }

    internal TextCommandResult OnCreateFactionType(TextCommandCallingArgs args) => EscapedResponse(types.CreateType((string)args[0]));
    internal TextCommandResult OnListTypes(TextCommandCallingArgs args)
    {
        if (!types.IsLoaded)
        {
            return TextCommandResult.Error("Faction configuration failed to load. Check the server log.");
        }

        var definitions = types.GetTypes();
        if (definitions.Count == 0)
        {
            return TextCommandResult.Success("No faction types are configured.");
        }

        var lines = new List<string>();
        foreach (var entry in definitions)
        {
            FactionTypeDefinition type = entry.Value;
            string status = type.Enabled ? "enabled" : "disabled";
            lines.Add($"{entry.Key}: {type.DisplayName}" + $" | Max members: {type.MaxMembers}" + $" | {status}");
        }

        return TextCommandResult.Success(NativeChatText.Escape(string.Join("\n", lines)));
    }

    internal TextCommandResult OnReloadFactionTypes(TextCommandCallingArgs args) => EscapedResponse(types.Reload());
    internal TextCommandResult OnRemoveFactionRequirement(TextCommandCallingArgs args) => EscapedResponse(types.RemoveRequirement((string)args[0], (string)args[1]));
    internal TextCommandResult OnSetFactionRequirement(TextCommandCallingArgs args) => EscapedResponse(types.SetRequirement((string)args[0], (string)args[1], (int)args[2], (string)args[3] == "consume"));
    internal TextCommandResult OnSetFactionType(TextCommandCallingArgs args) => EscapedResponse(types.SetProperty((string)args[0], (string)args[1], (string)args[2]));
    internal TextCommandResult OnShowType(TextCommandCallingArgs args)
    {
        if (!types.IsLoaded)
        {
            return TextCommandResult.Error("No valid configuration is loaded. " + "Fix the config file and run /factiontype reload first.");
        }

        string id = (string)args[0];
        if (!types.TryGetType(id, out var type))
        {
            return TextCommandResult.Error(NativeChatText.Escape($"Faction type '{id}' does not exist. Use /factiontype list to see available IDs."));
        }

        var lines = new List<string>
        {
            $"Faction type: {id}",
            $"Display name: {type.DisplayName}",
            $"Enabled: {type.Enabled}",
            $"Category: {type.Category}",
            $"AllowedParentTypeIds: {string.Join(", ", type.AllowedParentTypeIds)}",
            $"ChildFoundingApprovalLifetimeMinutes: {type.ChildFoundingApprovalLifetimeMinutes}",
            $"ParentAdmissionApprovalLifetimeMinutes: {type.ParentAdmissionApprovalLifetimeMinutes}",
            $"AffiliationApprovalLifetimeMinutes: {type.AffiliationApprovalLifetimeMinutes}",
            $"LeadershipNominationLifetimeMinutes: {type.LeadershipNominationLifetimeMinutes}",
            $"Maximum direct members: {type.MaxMembers}",
            $"InvitationLifetimeMinutes: {type.InvitationLifetimeMinutes}",
            $"AdmissionMode default: {type.AdmissionDefaults.Mode}",
            $"ApplicationLifetimeMinutes default: {type.AdmissionDefaults.ApplicationLifetimeMinutes}",
            $"KickBlockMinutes default: {type.AdmissionDefaults.KickBlockMinutes}",
            $"Charter title: {type.CharterTitle}",
            $"Charter text: {type.CharterText}"};
        if (type.Requirements.Count == 0)
        {
            lines.Add("Creation requirements: none");
        }
        else
        {
            lines.Add("Creation requirements:");
            foreach (var requirement in type.Requirements)
            {
                string action = requirement.Consume ? "consumed" : "required but kept";
                lines.Add($"- {requirement.Quantity} x {requirement.ItemCode}" + $" ({action})");
            }
        }

        var fees = creation.GameplayFees;
        var currencyCost = fees == null ? requirements.Currency?.FoundingCost(id) : fees.FoundingCost(id);
        if (currencyCost != null)
            lines.Add($"Currency founding cost: {(fees == null ? requirements.Currency!.FormatAmount(currencyCost.CurrencyId, currencyCost.BaseUnits) : fees.FormatAmount(currencyCost.CurrencyId, currencyCost.BaseUnits))} (consumed).");
        return TextCommandResult.Success(NativeChatText.Escape(string.Join("\n", lines)));
    }

    #endregion

    #region Influence

    internal static TextCommandResult OnInfluence(TextCommandCallingArgs args, InfluenceService service)
    {
        return EscapedResponse(service.Handle(args.Caller, (string)args[0], (string[])args[1]));
    }

    #endregion

    #region Ledger

    internal static TextCommandResult OnJournalLedger(TextCommandCallingArgs args, EconomyJournal.JournalEconomyCommands? economy,
        EconomyJournal.JournalTaxCommands? billing)
    {
        var parts = (string[])args[0];
        var caller = args.Caller;
        string? operation = parts.FirstOrDefault();
        const string ledgerHelp = "Use /ledger info <ledger> [page]; deposit <ledger> <currency> [quantity]; "
            + "withdraw <ledger> <currency> <groupIdOrAlias> <quantity>; pay <sourceLedger> <recipientLedger> <currency> <baseUnits>; history <ledger> [page].\n"
            + "Ledger references: me, player:<nameOrUid>, faction:<nameOrId>, server, or ledger ID. Quote references containing spaces.";
        string help = economy == null ? "" : ledgerHelp;
        if (economy?.HasDissolution == true)
            help += "\nFaction dissolution: /ledger disposal <faction-ledger> policy|share|removeshare ...; /ledger dissolve <faction-ledger> [forgive|treasury].";
        if (economy != null && caller.HasPrivilege(Privilege.controlserver))
            help += "\nAdministrator tools: freeze <ledger> true|false <reason>; adjust <ledger> <currency> add|remove <catalogueId|groupId> <quantity> <reason>; "
                + "transaction <id>; export <id>; recover <id> <reason>; reconcilepayments; reload; archive info|preview|run."
                + (economy.HasCatalogueCommands ? " Reconcile the currency catalogue with /ledger reconcilecatalogue." : "");
        if (billing != null)
        {
            if (operation is "billing" or "taxresolve" or "taxrefund")
                return EscapedResponse(billing.LedgerCommand(caller, parts));
            help = economy == null ? EconomyJournal.JournalTaxCommands.LedgerHelp(caller)
                : help + "\n" + EconomyJournal.JournalTaxCommands.LedgerHelp(caller);
        }
        if (operation is null or "help") return EscapedResponse(FactionOperationResult.Success(help));
        if (economy == null) return EscapedResponse(FactionOperationResult.Error(help));

        long Number(string value) => PositiveAmount(value, "Use a positive whole number within the technical limit.");
        var now = DateTimeOffset.UtcNow;
        var admin = economy.Administration;
        try
        {
            if (parts is ["dissolve", var closingLedger, "confirm", var token] && economy.HasDissolution)
                return OnJournalDissolutionConfirm(args, economy, closingLedger, token, now);
            var result = parts switch
            {
                ["info", var ledger] => FactionOperationResult.Success(economy.Describe(caller, ledger, 1, now)),
                ["info", var ledger, var page] => FactionOperationResult.Success(economy.Describe(caller, ledger, checked((int)Number(page)), now)),
                ["history", var ledger] => economy.History.Ledger(caller, ledger, 1),
                ["history", var ledger, var page] => economy.History.Ledger(caller, ledger, checked((int)Number(page))),
                ["deposit", var ledger, var tag] => economy.Deposit(caller, ledger, tag, null, now),
                ["deposit", var ledger, var tag, var quantity] => economy.Deposit(caller, ledger, tag, Number(quantity), now),
                ["withdraw", var ledger, var tag, var group, var quantity] => economy.Withdraw(caller, ledger, tag, group, Number(quantity), now),
                ["pay", var source, var target, var tag, var amount] => economy.Pay(caller, source, target, tag, Number(amount), now),
                ["freeze", var ledger, var frozen, var reason] => admin.Freeze(caller, ledger, bool.Parse(frozen), reason, now),
                ["adjust", var ledger, var tag, var mode, var entry, var quantity, var reason] => admin.Adjust(caller, ledger, tag, mode, entry, Number(quantity), reason, now),
                ["transaction", var id] => admin.Inspect(caller, id),
                ["export", var id] => admin.Export(caller, id),
                ["recover", var id, var reason] => admin.Recover(caller, id, reason, now),
                ["reconcilepayments"] => admin.ReconcileParcels(caller, now),
                ["reload"] => admin.Reload(caller),
                ["reconcilecatalogue"] when economy.HasCatalogueCommands => economy.ReloadCatalogue(caller, now),
                ["disposal" or "dissolve", var ledger, .. var options] when economy.HasDissolution
                    => economy.Dissolution(caller, ledger, options, operation == "disposal", now),
                ["archive", "info" or "preview" or "run"] => admin.Archive(caller, parts[1], now),
                _ => FactionOperationResult.Error(help)
            };
            return EscapedResponse(result);
        }
        catch (Exception error) { return EscapedResponse(FactionOperationResult.Error(error.Message)); }
    }

    private static TextCommandResult OnJournalDissolutionConfirm(TextCommandCallingArgs args, EconomyJournal.JournalEconomyCommands economy,
        string ledger, string token, DateTimeOffset utc)
    {
        var (faction, fullToken) = economy.ConfirmDissolution(args.Caller, ledger, token, utc);
        if (!economy.StartsFactionRemoval)
            return EscapedResponse(FactionOperationResult.Success("Dissolution approved. Run /faction remove to continue."));
        economy.StartFactionRemoval(args, faction, fullToken, result => ((IServerPlayer)args.Caller.Player!).SendMessage(
            GlobalConstants.GeneralChatGroup, NativeChatText.Escape(result.Message), result.Succeeded ? EnumChatType.Notification : EnumChatType.CommandError));
        return TextCommandResult.Deferred;
    }

    internal TextCommandResult OnLedger(TextCommandCallingArgs args, EconomyService service)
    {
        try
        {
            var p = (string[])args[0];
            var caller = args.Caller;
            long Number(int i) => PositiveAmount(p[i], "Use a positive whole number within the technical limit.");
            FactionOperationResult result;
            if (p.Length == 0 || p[0] == "help")
            {
                string help = "Use /ledger info <ledger>; deposit <ledger> <currency> [quantity]; withdraw <ledger> <currency> <groupIdOrAlias> <quantity>; pay <sourceLedger> <recipientLedger> <currency> <baseUnits>; history <ledger> [page]; disposal <factionLedger> policy|share|removeshare ...; dissolve <factionLedger> [confirm quoteCodeOrToken].\nLedger references: me, player:<nameOrUid>, faction:<nameOrId>, server, or ledger ID. Quote references containing spaces.";
                if (caller.HasPrivilege(Privilege.controlserver))
                    help += "\nAdministrator tools: freeze <ledger> true|false <reason>; adjust <ledger> <currency> add|remove <catalogueId|groupId> <quantity> <reason>; transaction <id>; export <id>; recover <id> <reason>; reload; reconcilecatalogue; reconcilepayments; archive info|preview|run.";
                help += "\nInventory tax refunds: /ledger taxrefund [billIdOrAlias].";
                help += "\nBilling progress: /ledger billing status. Administrators may use /ledger billing pause|resume.";
                help += "\nFor unpaid taxes owed to a dissolving faction: /ledger dissolve <faction-ledger> forgive|treasury.";
                if (caller.HasPrivilege(Privilege.controlserver))
                    help += "\nHeld tax payments: /ledger taxresolve list|info|confirm or /ledger taxresolve <billIdOrAlias> treasury|refund <reason>.";
                return TextCommandResult.Success(NativeChatText.Escape(help));
            }

            switch (p[0])
            {
                case "billing" when p.Length == 2:
                    result = service.BillingControl(caller, p[1]);
                    break;
                case "taxresolve":
                    result = service.ResolveHeldTax(caller, p[1..]);
                    break;
                case "taxrefund":
                    result = service.CollectTaxRefund(caller, p[1..]);
                    break;
                case "archive" when p.Length == 2 && p[1] is "info" or "preview" or "run":
                    result = service.ArchiveHistory(caller, preview: p[1] != "run");
                    break;
                case "reconcilepayments" when p.Length == 1:
                    if (!caller.HasPrivilege(Privilege.controlserver))
                        throw new InvalidOperationException("Administrator privilege required.");
                    result = service.ReconcileParcelPayments?.Invoke() ?? FactionOperationResult.Error("Parcel payment reconciliation unavailable.");
                    break;
                case "info" when p.Length is 2 or 3:
                    result = FactionOperationResult.Success(service.Describe(caller, p[1], p.Length == 3 ? checked((int)Number(2)) : 1));
                    break;
                case "deposit" when p.Length is 3 or 4:
                    result = service.Deposit(caller, p[1], p[2], p.Length == 4 ? Number(3) : null);
                    break;
                case "withdraw" when p.Length == 5:
                    result = service.Withdraw(caller, p[1], p[2], p[3], Number(4));
                    break;
                case "pay" when p.Length == 5:
                    result = service.Pay(caller, p[1], p[2], p[3], Number(4));
                    break;
                case "history" when p.Length is 2 or 3:
                    var l = service.InspectLedger(caller, p[1]);
                    int page = p.Length == 3 ? checked((int)Number(2)) : 1;
                    var historyData = service.Data();
                    var historyIds = historyData.TransactionEvidence.Where(t => t.LedgerIds.Contains(l.Id)
                        && (t.State == TransactionState.Posted || caller.HasPrivilege(Privilege.controlserver) || t.Actor == caller.Player?.PlayerUID))
                        .OrderByDescending(t => t.Utc).ThenByDescending(t => t.Id).Skip(checked((page - 1) * 20)).Take(20).Select(t => t.Id);
                    var rows = service.History(historyData, historyIds);
                    result = FactionOperationResult.Success("Ledger history, page " + page + ":\n" + string.Join("\n", rows.Select(t =>
                    {
                        string reason = service.HistoryReason(t, l);
                        if (t.Outcome.Length > 0) reason += " " + t.Outcome;
                        return $"{t.Id} | {t.Utc} | {t.Operation} ({t.State}) | Actor: {PlayerDisplayName.Actor(api, t.Actor)} | {(reason.Length <= 600 ? reason : reason[..600] + "...")}{RecordAlias.TransactionHint(t.Id)}\n" + string.Join("\n", t.Changes.Where(c => c.LedgerId == l.Id).Take(10).Select(c => $"{c.Currency}/{c.GroupId}: {c.Before} -> {c.After}; entry={c.EntryId}; unit value={c.UnitValue}"));
                    })));
                    break;
                case "disposal" when p.Length >= 4:
                    result = service.ConfigureDisposal(caller, p[1], p.Skip(2).ToArray());
                    break;
                case "dissolve" when p.Length == 2 || p.Length == 3 && p[2] is "forgive" or "treasury":
                    result = service.PreviewDissolution(caller, p[1], p.Length == 2 ? null : p[2] == "forgive" ? TaxReceivableDisposition.Forgive : TaxReceivableDisposition.Treasury);
                    break;
                case "dissolve" when p.Length == 4 && p[2] == "confirm":
                    result = service.AcceptDissolution(caller, p[1], p[3]);
                    if (result.Succeeded)
                    {
                        var closing = service.Resolve(caller, p[1], EconomyRight.View, false);
                        string factionName = service.Faction(closing.OwnerId).Name;
                        if (service.RemoveFaction == null)
                            throw new InvalidOperationException("Faction removal service unavailable.");
                        service.RemoveFaction(args, factionName, r =>
                        {
                            if (!r.Succeeded && !r.RequiresRecovery && factions.GetFactions().Any(f => f.Id == closing.OwnerId && !f.RemovalPending))
                            {
                                var rollback = service.Data();
                                rollback.Ledgers.Single(l => l.Id == closing.Id).Dissolution = null;
                                var released = service.Commit(rollback, "dissolution-cancelled", EconomyService.Actor(caller), new[] { closing.Id }, "Removal prerequisites rejected; approval released.");
                                if (!released.Succeeded)
                                    r = released;
                            }

                            if (caller.Player is IServerPlayer player)
                                player.SendMessage(Vintagestory.API.Config.GlobalConstants.GeneralChatGroup, NativeChatText.Escape(r.Message), r.Succeeded ? EnumChatType.Notification : EnumChatType.CommandError);
                        });
                        return TextCommandResult.Deferred;
                    }

                    break;
                case "freeze" when p.Length == 4:
                    result = service.Freeze(caller, p[1], bool.Parse(p[2]), p[3]);
                    break;
                case "adjust" when p.Length == 7:
                    result = service.Adjust(caller, p[1], p[2], p[3], p[4], Number(5), p[6]);
                    break;
                case "transaction" when p.Length == 2:
                    if (!caller.HasPrivilege(Privilege.controlserver))
                        throw new InvalidOperationException("Administrator privilege required.");
                    string text = JsonSerializer.Serialize(service.Transaction(p[1]) ?? throw new InvalidOperationException("Unknown transaction ID."), AuditJson);
                    result = FactionOperationResult.Success(text.Length <= 16000 ? text : text[..15000] + "\nRecord truncated for chat; use /ledger export " + p[1]);
                    break;
                case "export" when p.Length == 2:
                    if (!caller.HasPrivilege(Privilege.controlserver))
                        throw new InvalidOperationException("Administrator privilege required.");
                    var export = service.Transaction(p[1]) ?? throw new InvalidOperationException("Unknown transaction ID.");
                    string path = System.IO.Path.Combine(api.GetOrCreateDataPath("FactionFrameworkEconomyAudit"), export.Id + ".json");
                    AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(export, AuditJson), overwrite: true);
                    result = FactionOperationResult.Success("Audit record exported to " + path);
                    break;
                case "recover" when p.Length == 3:
                    if (!caller.HasPrivilege(Privilege.controlserver))
                        throw new InvalidOperationException("Administrator privilege required.");
                    if (string.IsNullOrWhiteSpace(p[2]) || p[2].Length > 1000)
                        throw new InvalidOperationException("A recovery reason of 1-1000 characters is required.");
                    string recoveryId = RecordAlias.Resolve(RecordAlias.Transaction, p[1], currency.Journal.Transactions.Select(t => t.Id));
                    result = currency.Journal.RecoverEconomy(recoveryId);
                    if (result.Succeeded)
                    {
                        service.ReconcileTransactionReceipts();
                        EconomyService.Require(service.Commit(service.Data(), "transaction-recovery", EconomyService.Actor(caller), Array.Empty<string>(), recoveryId + ": " + p[2]));
                    }
                    break;
                case "reload" when p.Length == 1:
                    result = service.ReloadConfig(caller);
                    break;
                case "reconcilecatalogue" when p.Length == 1:
                    if (!caller.HasPrivilege(Privilege.controlserver))
                        throw new InvalidOperationException("Administrator privilege required.");
                    if (!service.IsInitialized)
                    {
                        service.Initialize();
                        service.Ready();
                    }

                    result = currency.Load();
                    if (result.Succeeded)
                    {
                        service.Initialize();
                        service.Ready();
                    }

                    break;
                default:
                    return TextCommandResult.Error("Unknown ledger operation or argument count. Use /ledger help. To inspect stored funds, use /ledger info me.");
            }

            return EscapedResponse(result);
        }
        catch (Exception ex)
        {
            return TextCommandResult.Error(NativeChatText.Escape(ex.Message));
        }
    }

    #endregion

    #region Membership Tax

    internal TextCommandResult OnMemberTax(TextCommandCallingArgs args, MembershipTaxCommands service)
    {
        return EscapedResponse(service.Handle(args.Caller, (string)args[0], (string[])args[1]));
    }

    #endregion

    #region Parcel Boundaries

    internal static TextCommandResult OnParcelBoundary(TextCommandCallingArgs args, string command, ParcelBoundaryService service)
    {
        var result = command == "expansion" ? service.Configure(args.Caller, (string[])args[0]) : command == "expand" ? service.Expand(args.Caller, (string[])args[0]) : command == "releaseall" ? service.ReleaseAll(args.Caller, (string[])args[0]) : command == "subdivide" ? service.Subdivide(args.Caller, (string[])args[0]) : command == "assemble" ? service.Assemble(args.Caller, (string[])args[0]) : service.Release(args.Caller, (string[])args[0]);
        return EscapedResponse(result);
    }

    #endregion

    #region Parcel Documents

    internal TextCommandResult OnParcelDocument(TextCommandCallingArgs a, ParcelDocumentService service)
    {
        var p = (string[])a[0];
        var result = p.Length == 1 && p[0] == "inspect" ? service.Inspect(a.Caller) : p.Length == 2 && p[0] == "issue" ? service.Issue(a.Caller, p[1]) : FactionOperationResult.Error("Use /parcel document issue <parcelNameOrId|@held> or /parcel document inspect.");
        return EscapedResponse(result);
    }

    #endregion

    #region Parcel Gifts

    internal TextCommandResult OnParcelGift(TextCommandCallingArgs args, ParcelGiftService service)
    {
        var result = service.Handle(args.Caller, (string[])args[0]);
        return EscapedResponse(result);
    }

    #endregion

    #region Parcel Sales

    internal static TextCommandResult OnJournalParcelSale(TextCommandCallingArgs args, EconomyJournal.JournalParcelCommands service)
    {
        try { return EscapedResponse(service.List(args.Caller, (string[])args[0])); }
        catch (Exception error) { return EscapedResponse(FactionOperationResult.Error(error.Message)); }
    }

    internal TextCommandResult OnParcelSale(TextCommandCallingArgs a, ParcelSaleService service)
    {
        var r = service.List(a.Caller, (string[])a[0]);
        return r.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(r.Message)) : TextCommandResult.Error(NativeChatText.Escape(r.Message));
    }

    #endregion

    #region Parcel Tax Policies

    internal TextCommandResult OnParcelMaintenance(TextCommandCallingArgs args, ParcelTaxCommands service)
    {
        var result = service.HandleMaintenance(args.Caller, (string[])args[0]);
        string message = NativeChatText.Escape(result.Message);
        return result.Succeeded ? TextCommandResult.Success(message) : TextCommandResult.Error(message);
    }

    internal TextCommandResult OnParcelTaxNotice(TextCommandCallingArgs args, ParcelTaxCommands service)
    {
        try
        {
            var values = (string[])args[0];
            if (values.Length != 0)
            {
                if (values.Length != 1 || !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out int days))
                    return TextCommandResult.Error("Use /parcel taxnotice [nonnegative whole in-game days].");
                parcels.SetTaxReminderLeadDays(days);
            }

            int lead = parcels.TaxReminderLeadDays;
            return TextCommandResult.Success(lead == 0 ? "Upcoming parcel tax reminders are disabled." : $"Parcel tax reminders begin {lead} in-game day(s) before a bill is due.");
        }
        catch (Exception ex)
        {
            return TextCommandResult.Error(NativeChatText.Escape(ex.Message));
        }
    }

    internal TextCommandResult OnParcelTaxPolicy(TextCommandCallingArgs args, ParcelTaxCommands service)
    {
        return EscapedResponse(service.Handle(args.Caller, (string)args[0], (string[])args[1]));
    }

    #endregion

    #region Parcels

    private sealed class Workspace
    {
        public string ParcelId = "";
        public ParcelCornerSelection? Temporary;
    }

    private readonly Dictionary<string, Workspace> workspaces = new();
    private sealed record DiscardQuote(string Token, string ParcelId, string Snapshot, DateTimeOffset Expires);
    private readonly PreviewStore<DiscardQuote> discards = new(q => q.Expires, q => q.Token);
    private string Bounds(ParcelSubplot subplot)
    {
        var min = RelativePosition(subplot.MinX, subplot.MinZ);
        var max = RelativePosition(subplot.MaxX, subplot.MaxZ);
        return $"X {min.X}..{max.X}, Z {min.Z}..{max.Z}";
    }

    private string Coordinates(BlockPos position)
    {
        var relative = position.ToLocalPosition(api);
        return $"X {relative.X}, Z {relative.Z}";
    }

    private string Describe(ParcelRecord parcel) => $"{parcel.Name} (ID={parcel.Id})\nStatus: {Status(parcel)} | Owner: {parcels.OwnerDescription(parcel)} | Dimension: {parcel.DimensionId}\n" + $"Area: {parcel.Area} square blocks | subplots: {parcel.Subplots.Count}\n" + $"Created: in-game day {parcel.CreatedGameTotalDays:0.###} | Registered by: {PlayerDisplayName.Actor(api, parcel.OwnershipHistory[0].ActorUid)}\n" + $"Ownership history: {parcel.OwnershipHistory.Count} event(s) | Latest actor: {PlayerDisplayName.Actor(api, parcel.OwnershipHistory[^1].ActorUid)} | In-game day: {parcel.OwnershipHistory[^1].GameTotalDays:0.###}\n" + (parcel.OwnerKind == "faction" ? $"Parcel policy: {parcel.LastAppliedPolicyId ?? "none"} | Copied rules: {parcel.PrivilegeRules.Count}\n" : "") + (parcel.PurchaseOffer == null ? "" : "Purchase: " + (parcel.PurchaseOffer.Enabled ? "offer enabled" : "offer disabled") + " | Inspect with /parcel offer <parcel> info\n") + "Coordinates:\n" + Geometry(parcel) + $"\nNative protection: {parcels.ProtectionStatus(parcel.Id)}.";
    internal FactionOperationResult Discard(Caller caller, string[] p)
    {
        try
        {
            if (!caller.HasPrivilege(Privilege.controlserver))
                throw new InvalidOperationException("Only server administrators may discard parcel drafts.");
            string actor = caller.Player?.PlayerUID ?? "server";
            discards.Prune(DateTimeOffset.UtcNow);
            if (p.Length == 2 && p[0] == "confirm")
            {
                if (!discards.TryGetValue(actor, out var quote) || PreviewConfirmation.IsExpired(quote.Expires, DateTimeOffset.UtcNow))
                    throw new InvalidOperationException("Draft discard preview missing or expired.");
                if (p[1] != quote.Token && parcels.DraftDiscardTarget(caller, p[1]).Id != quote.ParcelId)
                    throw new InvalidOperationException("Confirmation must match the draft in your preview.");
                discards.Remove(actor);
                var result = parcels.DiscardDraft(caller, quote.ParcelId, quote.Snapshot);
                if (result.Succeeded)
                {
                    foreach (string key in workspaces.Where(w => w.Value.ParcelId == quote.ParcelId).Select(w => w.Key).ToArray())
                        workspaces.Remove(key);
                    discards.RemoveWhere(q => q.ParcelId == quote.ParcelId);
                }

                return result;
            }

            if (p.Length != 1)
                throw new InvalidOperationException("Use /parcel discard <draftNameOrId>, then /parcel discard confirm <draftNameOrToken>. Quote names containing spaces.");
            var target = parcels.DraftDiscardTarget(caller, p[0]);
            string token = PreviewConfirmation.NewToken();
            discards[actor] = new(token, target.Id, ParcelService.Fingerprint(target), DateTimeOffset.UtcNow.AddSeconds(60));
            return FactionOperationResult.Success($"Discard EMPTY DRAFT '{target.Name}' (ID={target.Id}). This deletes the record without an archive or refund. No land will be released.\nConfirm within 60 seconds by typing: /parcel discard confirm {FactionCommandArguments.Quote(target.Name)}\nFull-token confirmation:\n/parcel discard confirm {token}");
        }
        catch (Exception error)
        {
            return FactionOperationResult.Error("Draft discard rejected: " + error.Message);
        }
    }

    private string Geometry(ParcelRecord parcel) => string.Join("\n", parcel.Subplots.Select(s =>
    {
        var start = RelativePosition(s.MinX, s.MinZ);
        var end = RelativePosition(s.MaxX, s.MaxZ);
        return $"{parcel.SubplotLabel(s)}: Start: [X: {start.X}, Z: {start.Z}] End: [X: {end.X}, Z: {end.Z}] - {s.Area} sq. blocks"
            + Marker("Start", s.StartMarker) + Marker("End", s.EndMarker);

        string Marker(string corner, ParcelMarkerCorner? marker)
        {
            if (marker == null) return "";
            var relative = marker.Position(parcel.DimensionId).ToLocalPosition(api);
            string state = marker.RelocationId == null ? "locked" : "awaiting replacement";
            return $"\n   {corner} marker: [X: {relative.X}, Y: {relative.Y}, Z: {relative.Z}] ({state})";
        }
    }));
    internal TextCommandResult OnBuyParcel(TextCommandCallingArgs args)
    {
        var values = (string[])args[0];
        var result = sales?.HandlesBuy(args.Caller, values) == true ? sales.Buy(args.Caller, values) : purchases?.Buy(args.Caller, values) ?? FactionOperationResult.Error("Purchase service unavailable.");
        return EscapedResponse(result);
    }

    internal TextCommandResult OnCreateParcel(TextCommandCallingArgs args) => OnParcel("create", args);
    internal TextCommandResult OnDiscardParcel(TextCommandCallingArgs args)
    {
        var result = Discard(args.Caller, (string[])args[0]);
        return EscapedResponse(result);
    }

    internal TextCommandResult OnParcel(string operation, TextCommandCallingArgs args)
    {
        try
        {
            string Value() => Reference(args.Caller, (string)args[0]);
            IPlayer Player() => args.Caller.Player ?? throw new InvalidOperationException("This command requires a player.");
            Workspace Active()
            {
                if (!workspaces.TryGetValue(Player().PlayerUID, out var workspace))
                    throw new InvalidOperationException("Create a parcel with /parcel create or select one with /parcel select <nameOrId> first.");
                parcels.Find(workspace.ParcelId); // Fail closed if data or the selected parcel becomes unavailable.
                return workspace;
            }

            ParcelCornerSelection Temporary(Workspace workspace) => workspace.Temporary ?? throw new InvalidOperationException("No temporary subplot. Use /parcel addsubplot start first.");
            ParcelSubplot ValidateTemporary(Workspace workspace)
            {
                var bounds = Temporary(workspace).Bounds();
                parcels.ValidateSubplot(workspace.ParcelId, bounds);
                return bounds;
            }

            string message;
            switch (operation)
            {
                case "repairhistory":
                    var repairsHistory = parcels.ProtectionRepairHistory(args.Caller, (string)args[0]);
                    string auditText = repairsHistory.Count == 0 ? "No protection repairs recorded for this parcel." : "Protection repair audit (latest 20):\n" + string.Join("\n", repairsHistory.TakeLast(20).Reverse().Select(e => $"{e.Id} | Parcel: {e.ParcelId} | Actor: {PlayerDisplayName.Actor(api, e.ActorUid)} [UID: {e.ActorUid}] | UTC: {e.CompletedUtc} | In-game day: {e.GameTotalDays:0.###}"));
                    return TextCommandResult.Success(NativeChatText.Escape(auditText));
                case "sync":
                    var sync = parcels.ReconcileProtection();
                    return sync.Succeeded ? TextCommandResult.Success(sync.Message) : TextCommandResult.Error(sync.Message);
                case "list":
                    var records = parcels.Snapshot().Parcels;
                    message = records.Count == 0 ? "No parcels are registered." : "Parcels:\n" + string.Join("\n", records.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => $"{p.Name} ({p.Id}): {Status(p)}; {parcels.OwnerDescription(p)}; {p.Area} square blocks; {p.Subplots.Count} subplot(s)."));
                    break;
                case "changes":
                    var changed = parcels.Find(Value());
                    message = $"Boundary history for '{changed.Name}' (ID={changed.Id}):\n" + (changed.BoundaryHistory.Count == 0 ? "No expansion or subplot-release events recorded." : string.Join("\n", changed.BoundaryHistory.Select(e => $"{e.Id}: {e.Operation} | In-game day {e.GameTotalDays:0.###} | Actor: {PlayerDisplayName.Actor(api, e.ActorUid)} | Area: {e.AreaBefore} -> {e.AreaAfter} | Added IDs: {string.Join(",", e.AddedSubplotIds)} | Removed IDs: {string.Join(",", e.RemovedSubplotIds)} | Transaction: {e.TransactionId ?? "none"}")));
                    if (changed.SubdivisionHistory.Count > 0)
                        message += "\nSubdivisions:\n" + string.Join("\n", changed.SubdivisionHistory.Select(e => $"{e.Id}: source={e.SourceParcelId} | created={e.CreatedParcelId} | In-game day {e.GameTotalDays:0.###} | Actor: {PlayerDisplayName.Actor(api, e.ActorUid)} | Area: {e.AreaBefore} -> {e.RemainingArea} + {e.CreatedArea} | Moved IDs: {string.Join(",", e.MovedSubplotIds)}"));
                    if (changed.AssemblyHistory.Count > 0)
                        message += "\nAssemblies:\n" + string.Join("\n", changed.AssemblyHistory.Select(e => $"{e.Id}: survivor={e.SurvivorParcelId} | In-game day {e.GameTotalDays:0.###} | Actor: {PlayerDisplayName.Actor(api, e.ActorUid)} | Area: {e.AreaBefore} -> {e.AreaAfter} | Absorbed: {string.Join("; ", e.Absorbed.Select(a => a.ParcelId + " [" + a.Area + " square blocks; subplot IDs: " + string.Join(",", a.SubplotIds) + "]"))}"));
                    break;
                case "history":
                    var historical = parcels.Find(Value());
                    message = $"Ownership history for '{historical.Name}' (ID={historical.Id}):\n" + string.Join("\n", historical.OwnershipHistory.Select((h, i) => $"{i + 1}. In-game day {h.GameTotalDays:0.###} | Owner: {parcels.OwnerDescription(h.OwnerKind, h.OwnerId)} | Actor: {PlayerDisplayName.Actor(api, h.ActorUid)}" + (h.Gift == null ? "" : $" | Gift: {h.Gift.OfferId} | Offered by: {PlayerDisplayName.Resolve(api, h.Gift.GiverUid)}")));
                    break;
                case "info":
                    var inspected = parcels.Find(Value());
                    message = Describe(inspected);
                    if (inspected.SaleOffer != null && (describeJournalSale?.Invoke(inspected) ?? sales?.Describe(inspected)) is { } listing)
                        message += "\n" + listing;
                    break;
                case "bounds":
                    if (Player() is not IServerPlayer viewer) throw new InvalidOperationException("This command requires an in-game player.");
                    message = parcels.ToggleBoundaryHighlight(viewer, args.Caller, args[0] as string);
                    break;
                case "here":
                    var position = Player().Entity.Pos.AsBlockPos;
                    var here = parcels.At(position.dimension, position.X, position.Z);
                    message = here == null ? "No registered parcel at this location." : Describe(here);
                    break;
                case "create":
                    var createdResult = parcels.Create(args[0] as string, Player().Entity.Pos.AsBlockPos.dimension, Player().PlayerUID, out var created);
                    if (!createdResult.Succeeded)
                        return TextCommandResult.Error(createdResult.Message);
                    workspaces[Player().PlayerUID] = new Workspace
                    {
                        ParcelId = created!.Id
                    };
                    message = createdResult.Message;
                    break;
                case "select":
                    var selected = parcels.Find(Value());
                    workspaces[Player().PlayerUID] = new Workspace
                    {
                        ParcelId = selected.Id
                    };
                    message = $"Selected parcel '{selected.Name}' ({selected.Id}). Use /parcel addsubplot start to add boundaries.";
                    break;
                case "subplot-start":
                    var workspace = Active();
                    var first = Player().Entity.Pos.AsBlockPos;
                    var parcel = parcels.Find(workspace.ParcelId);
                    ParcelCornerSelection.ValidateStart(first, parcel.DimensionId, api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ,
                        "Start corner must be inside the parcel's world dimension and map bounds.");
                    workspace.Temporary = new(parcels.NewAliasedId(RecordAlias.TemporarySubplot), first, "Set the end corner with /parcel addsubplot end first.",
                        "Both corners must be in the same dimension.");
                    message = $"Temporary subplot {workspace.Temporary.Id} created for '{parcel.Name}' (alias {workspace.Temporary.Alias}). Start: {Coordinates(first)} (relative to world spawn). Move to the end corner and run /parcel addsubplot end.";
                    break;
                case "subplot-end":
                    var ending = Active();
                    Temporary(ending).SetEnd(Player().Entity.Pos.AsBlockPos);
                    var valid = ValidateTemporary(ending);
                    message = $"Subplot boundary is valid: {valid.Area} square blocks; {Bounds(valid)} (relative to world spawn). " + "Review with /parcel addsubplot info or register it with /parcel addsubplot confirm.";
                    break;
                case "subplot-info":
                    var inspecting = Active();
                    var temp = Temporary(inspecting);
                    var target = parcels.Find(inspecting.ParcelId);
                    message = $"Temporary subplot {temp.Id} (alias {temp.Alias}) for '{target.Name}' ({target.Id})\nCoordinates: relative to world spawn\nStart: {Coordinates(temp.Start)}, dimension {temp.Start.dimension}\n";
                    if (temp.End == null)
                        message += "End: unset. Use /parcel addsubplot end.";
                    else
                    {
                        message += $"End: {Coordinates(temp.End)}, dimension {temp.End.dimension}\n";
                        try
                        {
                            var bounds = ValidateTemporary(inspecting);
                            message += $"Area: {bounds.Area} square blocks. Boundary is valid. Use /parcel addsubplot confirm.";
                        }
                        catch (Exception ex)
                        {
                            message += "Boundary is invalid: " + ex.Message + " Adjust it with /parcel addsubplot end or start again.";
                        }
                    }

                    break;
                case "subplot-confirm":
                    var confirming = Active();
                    var result = parcels.AddSubplot(confirming.ParcelId, ValidateTemporary(confirming), Player().PlayerUID);
                    if (!result.Succeeded)
                        return TextCommandResult.Error(result.Message);
                    confirming.Temporary = null;
                    message = result.Message;
                    break;
                case "subplot-cancel":
                    Active().Temporary = null;
                    message = "Temporary subplot discarded. Confirmed parcel boundaries are unchanged.";
                    break;
                default:
                    throw new InvalidOperationException("Unknown parcel command.");
            }

            return TextCommandResult.Success(NativeChatText.Escape(message));
        }
        catch (Exception ex)
        {
            return TextCommandResult.Error(NativeChatText.Escape(ex.Message));
        }
    }

    internal static TextCommandResult OnJournalBuyParcel(TextCommandCallingArgs args, EconomyJournal.JournalParcelCommands service)
    {
        try { return EscapedResponse(service.Buy(args.Caller, (string[])args[0], DateTimeOffset.UtcNow)); }
        catch (Exception error) { return EscapedResponse(FactionOperationResult.Error(error.Message)); }
    }

    internal static TextCommandResult OnJournalParcelOffer(TextCommandCallingArgs args, EconomyJournal.JournalParcelCommands service)
        => EscapedResponse(service.Offers.Offer(args.Caller, (string)args[0], (string[])args[1]));

    internal TextCommandResult OnParcelCommand(TextCommandCallingArgs args, string operation) => OnParcel(operation, args);
    internal TextCommandResult OnParcelMarker(TextCommandCallingArgs args)
        => EscapedResponse(parcels.MarkerCommand(args.Caller, (string[])args[0]));
    internal TextCommandResult OnParcelOffer(TextCommandCallingArgs args)
    {
        var result = purchases?.Offer(args.Caller, (string)args[0], (string[])args[1]) ?? FactionOperationResult.Error("Purchase service unavailable.");
        return EscapedResponse(result);
    }

    internal TextCommandResult OnParcelOwner(TextCommandCallingArgs args)
    {
        var result = ownership?.Handle(args.Caller, (string[])args[0]) ?? FactionOperationResult.Error("Ownership service unavailable.");
        return EscapedResponse(result);
    }

    internal TextCommandResult OnParcelPolicyOrRules(TextCommandCallingArgs args, string action)
    {
        FactionOperationResult result;
        try
        {
            string reference = Reference(args.Caller, (string)args[0]);
            result = action == "policy" ? parcels.ParcelPolicyCommand(args.Caller, reference, (string[])args[1]) : parcels.ParcelRulesCommand(args.Caller, reference, (string[])args[1]);
        }
        catch (Exception ex)
        {
            result = FactionOperationResult.Error(ex.Message);
        }

        return EscapedResponse(result);
    }

    internal TextCommandResult OnParcelSubplot(TextCommandCallingArgs args, string operation) => OnParcel(operation, args);
    private void OnPlayerDisconnect(IServerPlayer player)
    {
        parcels.FenceSurvey.Disarm(player);
        parcels.BoundaryHighlight.ForgetRegistered(player);
        workspaces.Remove(player.PlayerUID);
        discards.Remove(player.PlayerUID);
        repairs.Forget(player.PlayerUID);
        ownership?.Forget(player.PlayerUID);
        purchases?.Forget(player.PlayerUID);
    }

    internal TextCommandResult OnRenameParcel(TextCommandCallingArgs args)
    {
        FactionOperationResult result;
        try
        {
            result = parcels.RenameParcel(args.Caller, Reference(args.Caller, (string)args[0]), (string)args[1]);
        }
        catch (Exception ex)
        {
            result = FactionOperationResult.Error(ex.Message);
        }

        return EscapedResponse(result);
    }

    internal TextCommandResult OnRepairParcel(TextCommandCallingArgs args)
    {
        var result = repairs.Handle(args.Caller, (string[])args[0]);
        return EscapedResponse(result);
    }

    private string Reference(Caller caller, string value) => parcels.ResolveReference(caller, value);
    private Vec3i RelativePosition(int x, int z) => new BlockPos(x, 0, z, 0).ToLocalPosition(api);
    private static string Status(ParcelRecord parcel) => parcel.IsDraft ? "draft (no confirmed boundaries)" : "registered";

    #endregion

    #region Separation

    internal TextCommandResult OnFriendlySeparation(TextCommandCallingArgs args)
    {
        var options = args[1] as string[] ?? System.Array.Empty<string>();
        bool leave = options.Length > 0 && options[0].Equals("leaveparents", System.StringComparison.OrdinalIgnoreCase);
        if (options.Length > (leave ? 2 : 1))
            return TextCommandResult.Error("Use /faction separate \"child\" [leaveparents] [quoteCodeOrToken].");
        string? token = options.Length > (leave ? 1 : 0) ? options[leave ? 1 : 0] : null;
        return EscapedResponse(factions.SeparateFaction(args.Caller.Player, (string)args[0], false, token, leave));
    }

    internal TextCommandResult OnSecede(TextCommandCallingArgs args) => EscapedResponse(factions.SeparateFaction(args.Caller.Player, (string)args[0], true, args[1] as string));
    internal TextCommandResult OnSecessionPolicy(TextCommandCallingArgs args) => EscapedResponse(factions.ConfigureSeparation(args.Caller.Player, args[0] as string[] ?? System.Array.Empty<string>()));
    internal TextCommandResult OnSeparationStatus(TextCommandCallingArgs args, string command) => EscapedResponse(command is "traitor" or "cleartraitor" ? factions.ManageTraitor(args.Caller.Player, (string)args[0], command == "cleartraitor") : factions.ApproveSeparation(args.Caller.Player, (string)args[0], command == "revokeseparation"));

    #endregion

    #region Tax Log

    internal static TextCommandResult OnTaxForgive(TextCommandCallingArgs args, ParcelTaxCreditorLog service, EconomyService? economy = null)
    {
        return EscapedResponse(service.Forgive(args.Caller, (string[])args[0], economy));
    }

    internal static TextCommandResult OnTaxLog(TextCommandCallingArgs args, ParcelTaxCreditorLog service)
    {
        return EscapedResponse(service.Handle(args.Caller, (string)args[0], (string[])args[1]));
    }

    #endregion

    #region Tax Notebooks

    internal static TextCommandResult OnIssueTaxNotebook(TextCommandCallingArgs args, ParcelTaxNotebookService service) => EscapedResponse(service.Issue(args.Caller, (string)args[0], (string[])args[1]));
    internal static TextCommandResult OnReadTaxNotebook(TextCommandCallingArgs args, ParcelTaxNotebookService service)
    {
        try
        {
            var values = (string[])args[0];
            int page = 1;
            if (values.Length > 1 || values.Length == 1 && !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out page))
                throw new InvalidOperationException("Use /parcel taxnotebook [page] with a notebook held in your hotbar.");
            var player = args.Caller.Player ?? throw new InvalidOperationException("Hold a tax notebook to read it.");
            return EscapedResponse(FactionOperationResult.Success(service.Read(player, page).Text));
        }
        catch (Exception ex)
        {
            return EscapedResponse(FactionOperationResult.Error(ex.Message));
        }
    }

    #endregion

    #region Tax Payments

    internal static TextCommandResult OnMemberTaxBills(TextCommandCallingArgs args, ParcelTaxPaymentCommands service) => EscapedResponse(service.InspectMembership(args.Caller, (string[])args[0]));
    internal static TextCommandResult OnMemberTaxPay(TextCommandCallingArgs args, ParcelTaxPaymentCommands service) => EscapedResponse(service.Pay(args.Caller, (string[])args[0], membership: true));
    internal static TextCommandResult OnParcelTaxBills(TextCommandCallingArgs args, ParcelTaxPaymentCommands service) => EscapedResponse(service.Inspect(args.Caller, (string[])args[0]));
    internal static TextCommandResult OnParcelTaxPay(TextCommandCallingArgs args, ParcelTaxPaymentCommands service) => EscapedResponse(service.Pay(args.Caller, (string[])args[0]));
    internal static TextCommandResult OnJournalUpkeep(TextCommandCallingArgs args, EconomyJournal.JournalTaxCommands service)
        => EscapedResponse(service.Upkeep(args.Caller, (string)args[0], (string[])args[1]));

    #endregion

    #region Territory

    internal TextCommandResult OnFactionEstablishment(TextCommandCallingArgs args, ParcelAuthorityService service) => EscapedResponse(service.HandleEstablishment(args.Caller, (string)args[0], (string[])args[1]));
    internal TextCommandResult OnParcelAuthority(TextCommandCallingArgs args, ParcelAuthorityService service) => EscapedResponse(service.HandleAuthority(args.Caller, (string[])args[0]));

    #endregion

    #region Wilderness

    internal static TextCommandResult OnParcelWilderness(TextCommandCallingArgs args, string command, ParcelWildernessService service)
    {
        var result = command == "claim" ? service.Claim(args.Caller, (string[])args[0]) : service.Configure(args.Caller, (string[])args[0]);
        return EscapedResponse(result);
    }

    #endregion
}
