using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed class ModCommandRegistration(ICoreServerAPI api, ModCommandHandlers handlers, FactionService factions,
    ServerCommandScope? scope = null)
{
    private static IChatCommand CreateRoot(ICoreServerAPI api, ServerCommandScope? scope, string name, params string[] aliases)
    {
        var root = scope?.CreateRoot(name, aliases) ?? api.ChatCommands.Create(name);
        return aliases.Length == 0 ? root : root.WithAlias(aliases);
    }

    internal void RegisterCommon(ParcelAuthorityService authority, ParcelDocumentService documents, ParcelGiftService gifts,
        ParcelTaxCommands parcelTax, MembershipTaxCommands membershipTax)
    {
        RegisterParcels();
        RegisterParcelDocuments(documents);
        RegisterParcelGifts(gifts);
        CreateRoot(api, scope, "factionsync")
            .WithDescription("Reconcile faction native groups with current effective membership.")
            .RequiresPrivilege(Privilege.controlserver)
            .HandleWith(handlers.OnFactionSync);
        RegisterFactionTypes();
        RegisterFactionTags();
        RegisterFaction();
        RegisterFactionAdmissions();
        api.ChatCommands.Get("faction")
            .BeginSubCommand("diplomacy")
                .WithDescription("Inspect inherited diplomacy or manage independent-faction alliances, hostility, peace and hosting approval.")
                .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("diplomacy operation"))
                .HandleWith(factions.AuditedHandler(handlers.OnDiplomacy, "faction diplomacy"))
            .EndSubCommand();
        api.ChatCommands.Get("faction")
            .BeginSubCommand("parcelpolicy")
                .WithDescription("Manage reusable faction parcel policies. Names containing spaces require quotes.")
                .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("policy operation"))
                .HandleWith(factions.AuditedHandler(handlers.OnFactionParcelPolicy, "faction parcelpolicy"))
            .EndSubCommand();
        RegisterTerritory(authority);
        RegisterParcelTaxPolicies(parcelTax);
        RegisterMembershipTax(membershipTax);
#if SSFF_DEVELOPER_DIAGNOSTICS
        RegisterFactionDiagnostics();
#endif
    }

    internal void RegisterLegacyEconomy(EconomyService economy, CurrencyLedgerService credits, InfluenceService influence,
        ParcelBoundaryService boundaries, ParcelWildernessService wilderness, ParcelSaleService sales,
        ParcelTaxCreditorLog taxLog, ParcelTaxNotebookService notebooks, ParcelTaxPaymentCommands taxPayments)
    {
        RegisterParcelPurchase(api.ChatCommands.Get("parcel"), handlers.OnParcelOffer, handlers.OnBuyParcel);
        RegisterParcelSales(sales);
        RegisterWilderness(wilderness);
        RegisterParcelBoundaries(boundaries);
        RegisterLedger(economy);
        RegisterCoffer(economy);
        RegisterCurrency();
        RegisterCurrencyCredits(credits);
        RegisterInfluence(influence);
        RegisterTaxPayments(api, taxPayments);
        RegisterTaxLog(api, args => ModCommandHandlers.OnTaxLog(args, taxLog));
        RegisterTaxForgiveness(api, args => ModCommandHandlers.OnTaxForgive(args, taxLog, economy));
        RegisterTaxNotebooks(api, args => ModCommandHandlers.OnIssueTaxNotebook(args, notebooks), args => ModCommandHandlers.OnReadTaxNotebook(args, notebooks));
    }

    private void RegisterFactionAdmissions()
    {
        void Add(string command, string description, OnCommandDelegate handler, bool options)
        {
            var registration = api.ChatCommands.Get("faction").BeginSubCommand(command).WithDescription(description);
            if (options) registration.WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("operation"));
            else registration.WithArgs(new FactionQuotedArgumentParser("faction"));
            registration.HandleWith(factions.AuditedHandler(handler, "faction " + command)).EndSubCommand();
        }
        Add("admission", "Inspect or configure faction admission policy. Durations use real-time minutes.", handlers.OnAdmission, true);
        Add("application", "Inspect, withdraw, list, approve or reject membership applications.", handlers.OnApplication, true);
        Add("apply", "Apply for direct membership in an application-based faction.", handlers.OnApply, false);
        Add("block", "Block a known player's future admission. Use faction, player, and optional quoted reason.", handlers.OnBlockAdmission, true);
        Add("blocks", "Inspect active faction admission restrictions.", handlers.OnListAdmissionBlocks, true);
        Add("join", "Join an open faction using its configured entry rank.", handlers.OnJoinOpen, false);
        Add("unblock", "Clear a player's admission restrictions. Optional selector: all, manual or kick.", handlers.OnUnblockAdmission, true);
    }

    private void RegisterFaction()
    {
        CreateRoot(api, scope, "faction")
            .WithDescription("Player faction commands. Enclose each name or value containing spaces in double quotes.")
            .RequiresPrivilege(Privilege.chat)
            .RequiresPlayer()

            .BeginSubCommand("requirements")
                .WithAlias("reqs")
                .WithDescription("Check the items needed to found a faction.")
                .WithArgs(new FactionQuotedArgumentParser("type", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnCheckPlayerRequirements, "faction requirements"))
            .EndSubCommand()

            .BeginSubCommand("list")
                .WithDescription("List factions in this world.")
                .HandleWith(factions.AuditedHandler(handlers.OnListFactions, "faction list"))
            .EndSubCommand()

            .BeginSubCommand("charter")
                .WithDescription("Administrator commands for faction founding charters.")
                .RequiresPrivilege(Privilege.controlserver)
                .BeginSubCommand("issue")
                    .WithDescription("Issue a Blank Charter for an enabled faction type to your inventory.")
                    .WithArgs(new FactionQuotedArgumentParser("type", mandatory: true, last: true))
                    .HandleWith(handlers.OnIssueBlankCharter)
                .EndSubCommand()
            .EndSubCommand()

            .BeginSubCommand("create")
                .WithAlias("found")
                .WithDescription("Found a faction of the specified type.")
                .WithArgs(new FactionQuotedArgumentParser("type", mandatory: true, last: false), new FactionQuotedArgumentParser("name", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnCreateFaction, "faction create"))
            .EndSubCommand()

            .BeginSubCommand("createchild")
                .WithDescription("Found beneath a parent: /faction createchild type \"child name\" \"parent name\".")
                .WithArgs(new FactionQuotedArgumentParser("type", mandatory: true, last: false), new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("parent name"))
                .HandleWith(factions.AuditedHandler(handlers.OnCreateChildFaction, "faction createchild"))
            .EndSubCommand()

            .BeginSubCommand("approvechild")
                .WithDescription("Approve one child founding: /faction approvechild [player] [type] [parent name].")
                .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("type", mandatory: true, last: false), new FactionQuotedArgumentParser("parent name", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnApproveChildFounding, "faction approvechild"))
            .EndSubCommand()

            .BeginSubCommand("revokechildapproval")
                .WithDescription("Revoke child founding approval: [player] [type] [parent name].")
                .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("type", mandatory: true, last: false), new FactionQuotedArgumentParser("parent name", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnRevokeChildFounding, "faction revokechildapproval"))
            .EndSubCommand()

            .BeginSubCommand("parent")
                .WithDescription("Join or transfer to a parent: \"child name\" \"destination parent name\".")
                .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("parent name"))
                .HandleWith(factions.AuditedHandler(handlers.OnChangeParent, "faction parent"))
            .EndSubCommand()

            .BeginSubCommand("separate")
                .WithDescription("Preview friendly separation after parent approval; repeat with the displayed quote code or full token.")
                .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedOptionsParser("options"))
                .HandleWith(factions.AuditedHandler(handlers.OnFriendlySeparation, "faction separate"))
            .EndSubCommand()

            .BeginSubCommand("approveparent")
                .WithDescription("Destination leader approval: child name parent name.")
                .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("parent name"))
                .HandleWith(factions.AuditedHandler(handlers.OnApproveParent, "faction approveparent"))
            .EndSubCommand()

            .BeginSubCommand("revokeparent")
                .WithDescription("Withdraw admission approval: child name parent name.")
                .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("parent name"))
                .HandleWith(factions.AuditedHandler(handlers.OnRevokeParent, "faction revokeparent"))
            .EndSubCommand()

            .BeginSubCommand("approveaffiliation")
                .WithDescription("Residence leader approval: association name residence name.")
                .WithArgs(new FactionQuotedArgumentParser("association name", last: false), new FactionQuotedArgumentParser("residence name"))
                .HandleWith(factions.AuditedHandler(handlers.OnApproveAffiliation, "faction approveaffiliation"))
            .EndSubCommand()

            .BeginSubCommand("affiliate")
                .WithDescription("Association leader establishes an approved organisational link: association name residence name.")
                .WithArgs(new FactionQuotedArgumentParser("association name", last: false), new FactionQuotedArgumentParser("residence name"))
                .HandleWith(factions.AuditedHandler(handlers.OnAffiliate, "faction affiliate"))
            .EndSubCommand()

            .BeginSubCommand("unaffiliate")
                .WithDescription("Either leader ends an affiliation: association name residence name.")
                .WithArgs(new FactionQuotedArgumentParser("association name", last: false), new FactionQuotedArgumentParser("residence name"))
                .HandleWith(factions.AuditedHandler(handlers.OnUnaffiliate, "faction unaffiliate"))
            .EndSubCommand()

            .BeginSubCommand("revokeaffiliation")
                .WithDescription("Either leader withdraws pending affiliation approval: association name residence name.")
                .WithArgs(new FactionQuotedArgumentParser("association name", last: false), new FactionQuotedArgumentParser("residence name"))
                .HandleWith(factions.AuditedHandler(handlers.OnRevokeAffiliation, "faction revokeaffiliation"))
            .EndSubCommand()

            .BeginSubCommand("nominateleader")
                .WithDescription("Nominate a different direct member. Optional leave explicitly departs on recipient acceptance.")
                .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("faction name", mandatory: true, last: false), new FactionQuotedArgumentParser("leave", mandatory: false))
                .HandleWith(factions.AuditedHandler(handlers.OnNominateLeader, "faction nominateleader"))
            .EndSubCommand()

            .BeginSubCommand("setleader")
                .WithDescription("Administrator-only leadership transfer to an existing direct member without acceptance.")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnSetLeader, "faction setleader"))
            .EndSubCommand()

            .BeginSubCommand("acceptleader")
                .WithDescription("Accept your unexpired leadership nomination in the named faction.")
                .WithArgs(new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnAcceptLeader, "faction acceptleader"))
            .EndSubCommand()

            .BeginSubCommand("cancelnomination")
                .WithDescription("Withdraw or decline a leadership nomination in the named faction.")
                .WithArgs(new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnCancelNomination, "faction cancelnomination"))
            .EndSubCommand()

            .BeginSubCommand("info")
                .WithAlias("myfaction", "factioninfo")
                .WithDescription("Show information about your faction.")
                .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnFactionInfo, "faction info"))
            .EndSubCommand()

            .BeginSubCommand("remove")
                .WithAlias("delete", "disband")
                .WithDescription("Remove a faction you lead, or any faction as an administrator.")
                .WithArgs(new FactionQuotedArgumentParser("name", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnRemoveFaction, "faction remove"))
            .EndSubCommand()

            .BeginSubCommand("invite")
                .WithDescription("Invite a known player to your faction.")
                .WithArgs(new FactionQuotedArgumentParser("playername", mandatory: true, last: false), new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnInvitePlayer, "faction invite"))
            .EndSubCommand()

            .BeginSubCommand("invitations")
                .WithAlias("invites")
                .WithDescription("List your unexpired faction invitations.")
                .HandleWith(factions.AuditedHandler(handlers.OnListInvitations, "faction invitations"))
            .EndSubCommand()

            .BeginSubCommand("checkinvite")
                .WithDescription("Check whether you can accept a faction invitation.")
                .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnCheckInvitation, "faction checkinvite"))
            .EndSubCommand()

            .BeginSubCommand("accept")
                .WithDescription("Accept an invitation to join a faction.")
                .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnAcceptInvitation, "faction accept"))
            .EndSubCommand()

            .BeginSubCommand("decline")
                .WithDescription("Decline an invitation to join a faction.")
                .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnDeclineInvitation, "faction decline"))
            .EndSubCommand()

            .BeginSubCommand("revoke")
                .WithDescription("Withdraw an invitation from your faction.")
                .WithArgs(new FactionQuotedArgumentParser("playername", mandatory: true, last: false), new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnRevokeInvitation, "faction revoke"))
            .EndSubCommand()

            .BeginSubCommand("invited")
                .WithDescription("List your faction's outgoing invitations.")
                .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnListOutgoingInvitations, "faction invited"))
            .EndSubCommand()

            .BeginSubCommand("recoverinvite")
                .WithDescription("Retry native group synchronization.")
                .HandleWith(factions.AuditedHandler(handlers.OnRecoverInvitation, "faction recoverinvite"))
            .EndSubCommand()

            .BeginSubCommand("members")
                .WithDescription("List direct and inherited members: /faction members [faction name] [page].")
                .WithArgs(new FactionQuotedArgumentParser("faction name", mandatory: false, last: false), new FactionQuotedArgumentParser("page", mandatory: false))
                .HandleWith(factions.AuditedHandler(handlers.OnListMembers, "faction members"))
            .EndSubCommand()

            .BeginSubCommand("tree")
                .WithDescription("Show a faction and its descendants: /faction tree [faction name] [page].")
                .WithArgs(new FactionQuotedArgumentParser("faction name", mandatory: false, last: false), new FactionQuotedArgumentParser("page", mandatory: false))
                .HandleWith(factions.AuditedHandler(handlers.OnFactionTree, "faction tree"))
            .EndSubCommand()

            .BeginSubCommand("refreshmemberlist")
                .WithAlias("refreshmembers")
                .WithDescription("Reconcile native group membership with current effective faction membership.")
                .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnRefreshMemberList, "faction refreshmemberlist"))
            .EndSubCommand()

            .BeginSubCommand("checkleave")
                .WithDescription("Check whether you can leave your faction.")
                .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnCheckLeave, "faction checkleave"))
            .EndSubCommand()

            .BeginSubCommand("leave")
                .WithDescription("Leave your faction.")
                .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnLeaveFaction, "faction leave"))
            .EndSubCommand()

            .BeginSubCommand("kick")
                .WithDescription("Remove one direct membership: /faction kick [player] [faction name]. Inherited access may remain.")
                .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnKickDirect, "faction kick"))
            .EndSubCommand()

            .BeginSubCommand("kickdown")
                .WithDescription("Remove direct memberships throughout a faction's subtree: /faction kickdown [player] [faction name].")
                .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                .HandleWith(factions.AuditedHandler(handlers.OnKickDescendants, "faction kickdown"))
            .EndSubCommand()

            .BeginSubCommand("recoverleave")
                .WithDescription("Retry native group synchronization.")
                .HandleWith(factions.AuditedHandler(handlers.OnRecoverDeparture, "faction recoverleave"))
            .EndSubCommand()

            .BeginSubCommand("recovermembership")
                .WithDescription("Retry an unresolved administrator membership restoration for a native group.")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(api.ChatCommands.Parsers.IntRange("groupId", 1, int.MaxValue))
                .HandleWith(handlers.OnRecoverRemovalMembership)
            .EndSubCommand();
        RegisterFactionRanks();
        RegisterSeparation();
    }

    private void RegisterFactionRanks()
    {
        var root = api.ChatCommands.Get("faction");
        foreach (string command in new[]
        {
            "rank",
            "ranks",
            "setrank",
            "config",
            "access",
            "audit",
            "promotion",
            "submitpromotion",
            "childleader",
            "approvechildleader",
            "revokechildleader"
        })
        {
            string operation = command;
            string description = command switch
            {
                "ranks" => "List ranks, precedence, entry rank and delegated permissions: faction name.",
                "childleader" => "Configure direct child leaders' parent rank: parent preview rank; then set rank with the displayed quote code or full token.",
                "approvechildleader" => "Approve a nominated child successor's exact parent rank: child faction name.",
                "revokechildleader" => "Withdraw a child successor's parent-rank approval: child faction name.",
                "rank" => "Configure ranks: faction action rank or name options. Actions: create, rename, precedence, permission, assignable, entry, previewdelete, delete.",
                "setrank" => "Assign a direct member's rank: faction player rank name or ID.",
                "config" => "Configure a faction: faction Name/Description/CharterTitle/CharterText/InvitationLifetimeMinutes value.",
                "access" => "Explain your access: faction. Leaders/admins may add player.",
                "promotion" => "Inspect or configure automatic promotion: faction enabled/membershipminutes/serverminutes/item/removeitem/clearitems options.",
                "submitpromotion" => "Fulfil your promotion requirements: faction. Items are consumed only if all conditions pass and promotion completes.",
                _ => "Inspect faction administrative history: faction optional page. Server admins may use * for global history."
            };
            ICommandArgumentParser[] arguments = command switch
            {
                "setrank" => new ICommandArgumentParser[]
                {
                    new FactionQuotedArgumentParser("faction", last: false),
                    new FactionQuotedArgumentParser("player", last: false),
                    new FactionQuotedArgumentParser("rank")
                },
                "config" => new ICommandArgumentParser[]
                {
                    new FactionQuotedArgumentParser("faction", last: false),
                    new FactionQuotedArgumentParser("setting", last: false),
                    new FactionQuotedArgumentParser("value")
                },
                "access" => new ICommandArgumentParser[]
                {
                    new FactionQuotedArgumentParser("faction", last: false),
                    new FactionQuotedArgumentParser("player", mandatory: false)
                },
                "audit" => new ICommandArgumentParser[]
                {
                    new FactionQuotedArgumentParser("faction", last: false),
                    new FactionQuotedArgumentParser("page", mandatory: false)
                },
                "rank" or "promotion" or "childleader" => new ICommandArgumentParser[]
                {
                    new FactionQuotedArgumentParser("faction", last: false),
                    new FactionQuotedOptionsParser("options")
                },
                _ => new ICommandArgumentParser[]
                {
                    new FactionQuotedArgumentParser("faction")
                }
            };
            root
                .BeginSubCommand(command)
                    .WithDescription(description)
                    .WithArgs(arguments)
                    .HandleWith(factions.AuditedHandler(args => handlers.OnFactionRankCommand(args, operation), "faction " + operation))
                .EndSubCommand();
        }
    }

    private void RegisterSeparation()
    {
        var root = api.ChatCommands.Get("faction");
        root
            .BeginSubCommand("secede")
                .WithDescription("Preview unilateral secession, membership removals, Mutiny and penalties. Confirm with the displayed quote code or full token.")
                .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("quote code or token", mandatory: false))
                .HandleWith(factions.AuditedHandler(handlers.OnSecede, "faction secede"))
            .EndSubCommand();
        foreach (string operation in new[]
        {
            "approveseparation",
            "revokeseparation",
            "traitor",
            "cleartraitor"
        })
        {
            string command = operation;
            root
                .BeginSubCommand(command)
                    .WithDescription(command is "traitor" or "cleartraitor" ? "Server administrator: inspect or clear an originating traitor tag." : "Immediate parent Leader: approve or revoke friendly separation.")
                    .WithArgs(new FactionQuotedArgumentParser("faction"))
                    .HandleWith(factions.AuditedHandler(args => handlers.OnSeparationStatus(args, command), "faction " + command))
                .EndSubCommand();
        }

        root
            .BeginSubCommand("secessionpolicy")
                .WithDescription("Server administrator: inspect/reload policy or set enabled duration-hours block-admission [secession-hostility] [hosting-hostility].")
                .WithArgs(new FactionQuotedOptionsParser("options"))
                .HandleWith(factions.AuditedHandler(handlers.OnSecessionPolicy, "faction secessionpolicy"))
            .EndSubCommand();
    }

    private void RegisterFactionTypes()
    {
        CreateRoot(api, scope, "factiontype", "ftype")
            .WithDescription("Manage faction type definitions.")
            .RequiresPrivilege(Privilege.controlserver)/* /factiontype list */
        
            .BeginSubCommand("list")
                .WithDescription("List configured faction types.")
                .HandleWith(handlers.OnListTypes)
            .EndSubCommand()/* /factiontype reload */
        
            .BeginSubCommand("reload")
                .WithDescription("Reload faction types from the config file.")
                .HandleWith(handlers.OnReloadFactionTypes)
            .EndSubCommand()/* /factiontype create */
        
            .BeginSubCommand("create")
                .WithDescription("Create a faction type with default settings.")
                .WithArgs(api.ChatCommands.Parsers.Word("id"))
                .HandleWith(handlers.OnCreateFactionType)
            .EndSubCommand()/* /factiontype set */
        
            .BeginSubCommand("set")
                .WithDescription("Change a faction type property.")
                .WithArgs(api.ChatCommands.Parsers.Word("id"), api.ChatCommands.Parsers.Word("property"), api.ChatCommands.Parsers.All("value"))
                .HandleWith(handlers.OnSetFactionType)
            .EndSubCommand()/* /factiontype show */
        
            .BeginSubCommand("show")
                .WithDescription("Show all settings for a faction type.")
                .WithArgs(api.ChatCommands.Parsers.Word("id"))
                .HandleWith(handlers.OnShowType)
            .EndSubCommand()/* /factiontype requirement */
        
            .BeginSubCommand("requirement")
                .WithAlias("req")
                .WithDescription("Manage faction creation requirements.")/* /factiontype requirement set */
        
            .BeginSubCommand("set")
                .WithAlias("add", "update")
                .WithDescription("Add or update an item requirement.")
                .WithArgs(api.ChatCommands.Parsers.Word("type"), api.ChatCommands.Parsers.Word("itemcode"), api.ChatCommands.Parsers.Int("quantity"), api.ChatCommands.Parsers.WordRange("mode", "consume", "keep"))
                .HandleWith(handlers.OnSetFactionRequirement)
            .EndSubCommand()/* /factiontype requirement remove */
        
            .BeginSubCommand("remove")
                .WithAlias("delete")
                .WithDescription("Remove an item requirement.")
                .WithArgs(api.ChatCommands.Parsers.Word("type"), api.ChatCommands.Parsers.Word("itemcode"))
                .HandleWith(handlers.OnRemoveFactionRequirement)
            .EndSubCommand()/* /factiontype requirement check */
        
            .BeginSubCommand("check")
                .WithAlias("checkreqs", "checkcosts")
                .WithDescription("Check that required items exist.")
                .WithArgs(api.ChatCommands.Parsers.Word("type"))
                .HandleWith(handlers.OnCheckRequirements)
            .EndSubCommand()
            .EndSubCommand();
    }

    private void RegisterFactionTags()
    {
        CreateRoot(api, scope, "factiontag")
            .WithDescription("Manage charter replacement tags.")
            .RequiresPrivilege(Privilege.controlserver)

            .BeginSubCommand("list")
                .WithDescription("List configured charter tags.")
                .HandleWith(handlers.OnListTags)
            .EndSubCommand()

            .BeginSubCommand("set")
                .WithDescription("Add or replace a literal text tag.")
                .WithArgs(api.ChatCommands.Parsers.Word("name"), api.ChatCommands.Parsers.All("text"))
                .HandleWith(handlers.OnCreateFactionTag)
            .EndSubCommand()

            .BeginSubCommand("bind")
                .WithDescription("Bind a tag to a supported dynamic source.")
                .WithArgs(api.ChatCommands.Parsers.Word("name"), api.ChatCommands.Parsers.Word("source"))
                .HandleWith(handlers.OnSetFactionTag)
            .EndSubCommand()

            .BeginSubCommand("remove")
                .WithDescription("Remove a charter tag definition.")
                .WithArgs(api.ChatCommands.Parsers.Word("name"))
                .HandleWith(handlers.OnRemoveFactionTag)
            .EndSubCommand();
    }

#if SSFF_DEVELOPER_DIAGNOSTICS
    private void RegisterFactionDiagnostics()
    {
        CreateRoot(api, scope, "factiongroupdebug", "fgd", "fgdebug")
            .WithDescription("Inspect and test native group integration.")
            .RequiresPrivilege(Privilege.controlserver)
            .RequiresPlayer()
            .HandleWith(handlers.OnInspectGroups)

            .BeginSubCommand("testfactionaccess")
                .WithDescription("Set your native access in the disposable FFAdminRemovalTest faction.")
                .WithArgs(api.ChatCommands.Parsers.IntRange("access", -1, 3))
                .HandleWith(handlers.OnTestFactionAccess)
            .EndSubCommand()

            .BeginSubCommand("create")
                .WithDescription("Create the disposable native test group.")
                .HandleWith(handlers.OnCreateTestGroup)
            .EndSubCommand()

            .BeginSubCommand("remove")
                .WithDescription("Request removal of FFServiceTest.")
                .HandleWith(handlers.OnRequestTestGroupRemoval)
            .EndSubCommand()

            .BeginSubCommand("confirmremove")
                .WithDescription("Confirm removal of FFServiceTest.")
                .HandleWith(handlers.OnConfirmTestGroupRemoval)
            .EndSubCommand()

            .BeginSubCommand("failnextcreation")
                .WithDescription("Reject your next linked-faction addition for testing.")
                .HandleWith(handlers.OnFailNextCreation)
            .EndSubCommand()

            .BeginSubCommand("cancelfailure")
                .WithDescription("Cancel your pending faction creation failure test.")
                .HandleWith(handlers.OnCancelCreationFailure)
            .EndSubCommand()

            .BeginSubCommand("testmembership")
                .WithAlias("testmemb")
                .WithDescription("Change your membership in the disposable FFMembershipTest group.")
                .WithArgs(api.ChatCommands.Parsers.IntRange("access", -1, 3))
                .HandleWith(handlers.OnTestMembership)
            .EndSubCommand()

            .BeginSubCommand("capturemembership")
                .WithDescription("Capture your membership in FFMembershipTest.")
                .HandleWith(handlers.OnCaptureMembership)
            .EndSubCommand()

            .BeginSubCommand("restoremembership")
                .WithDescription("Restore your captured membership in FFMembershipTest.")
                .HandleWith(handlers.OnRestoreMembership)
            .EndSubCommand()

            .BeginSubCommand("failnextadminremove")
                .WithDescription("Fail your next administrator removal after membership elevation.")
                .HandleWith(handlers.OnArmAdminRemovalFailure)
            .EndSubCommand()

            .BeginSubCommand("canceladminremovefailure")
                .WithDescription("Cancel your administrator-removal failure switch.")
                .HandleWith(handlers.OnCancelAdminRemovalFailure)
            .EndSubCommand()

            .BeginSubCommand("testofflinecleanup")
                .WithDescription("Test membership cleanup using temporary in-memory data.")
                .HandleWith(handlers.OnTestOfflineCleanup)
            .EndSubCommand()

            .BeginSubCommand("failnextremovalcompletion")
                .WithDescription("Fail once before deleting the selected faction record.")
                .WithArgs(api.ChatCommands.Parsers.All("name"))
                .HandleWith(handlers.OnFailRemovalCompletion)
            .EndSubCommand()

            .BeginSubCommand("cancelremovalcompletionfailure")
                .WithDescription("Cancel the selected faction's removal-completion failure.")
                .WithArgs(api.ChatCommands.Parsers.All("name"))
                .HandleWith(handlers.OnCancelRemovalCompletionFailure)
            .EndSubCommand()

            .BeginSubCommand("recovermembership")
                .WithDescription("Retry an unresolved administrator membership restoration.")
                .WithArgs(api.ChatCommands.Parsers.IntRange("groupId", 1, int.MaxValue))
                .HandleWith(handlers.OnRecoverRemovalMembership)
            .EndSubCommand()

            .BeginSubCommand("failnextmembershiprestore")
                .WithDescription("Fail your next membership-restoration attempt once.")
                .HandleWith(handlers.OnArmMembershipRestoreFailure)
            .EndSubCommand()

            .BeginSubCommand("cancelmembershiprestorefailure")
                .WithDescription("Cancel your membership-restoration failure switch.")
                .HandleWith(handlers.OnCancelMembershipRestoreFailure)
            .EndSubCommand()

            .BeginSubCommand("testinvitejoin")
                .WithDescription("Test joining the disposable FFMembershipTest group.")
                .HandleWith(handlers.OnTestInvitationJoin)
            .EndSubCommand()

            .BeginSubCommand("testinviterollback")
                .WithDescription("Undo the membership created by testinvitejoin.")
                .HandleWith(handlers.OnTestInvitationRollback)
            .EndSubCommand()

            .BeginSubCommand("testinviterecovery")
                .WithDescription("Simulate failed acceptance rollback in FFMembershipTest.")
                .HandleWith(handlers.OnTestAcceptanceRecovery)
            .EndSubCommand()

            .BeginSubCommand("testleaverollback")
                .WithDescription("Test departure rollback in FFMembershipTest.")
                .HandleWith(handlers.OnTestDepartureRollback)
            .EndSubCommand()

            .BeginSubCommand("testleaverecovery")
                .WithDescription("Simulate failed departure restoration in FFMembershipTest.")
                .HandleWith(handlers.OnTestDepartureRecovery)
            .EndSubCommand()

            .BeginSubCommand("checkremovalrecovery")
                .WithDescription("Check whether player recovery blocks group-linked faction removal.")
                .WithArgs(api.ChatCommands.Parsers.IntRange("groupid", 1, int.MaxValue))
                .HandleWith(handlers.OnCheckRemovalRecovery)
            .EndSubCommand()

            .BeginSubCommand("checknativechange")
                .WithDescription("Check framework restrictions on direct native group changes.")
                .WithArgs(api.ChatCommands.Parsers.IntRange("groupId", 1, int.MaxValue))
                .HandleWith(handlers.OnCheckNativeGroupChange)
            .EndSubCommand();
    }

#endif

    private void RegisterCurrency()
        => RegisterCurrencyCatalogue(CurrencyRoot(api), handlers.OnCurrencyCommand);

    private static void RegisterCurrencyCatalogue(IChatCommand root, System.Func<TextCommandCallingArgs, string, TextCommandResult> handler)
    {
        Add("list", "List currencies.", false);
        Add("presets", "List loaded capture preset patterns and their required attributes.", false);
        Add("info", "Inspect a currency and denomination order.", false, "currency tag");
        Add("balance", "Count your removable carried currency.", false, "currency tag");
        RegisterWalletPayments(root, handler);
        Add("held", "Inspect held item code and available attribute names.", true);
        Add("create", "Create a disabled draft currency. Tags use 1-32 lowercase letters, digits, underscores or hyphens, starting with a letter.", true, "currency tag", "display name");
        Add("capture", "Capture the held item as a disabled draft using an optional server preset.", true, "currency tag");
        Add("name", "Set an item's display name.", true, "currency tag", "catalogue ID", "display name");
        Add("units", "Set singular and plural base-unit names.", true, "currency tag", "singular name", "plural name");
        Add("plural", "Set a denomination's plural display name.", true, "currency tag", "catalogue ID", "plural name");
        Add("amount", "Show base-unit value and equivalent denomination breakdown.", false, "currency tag", "base units");
        Add("equivalent", "Show a specified denomination plus a base-unit remainder.", false, "currency tag", "base units", "catalogue ID");
        Add("enableitem", "Enable or disable a configured denomination.", true, "currency tag", "catalogue ID", "enabled");
        Add("attributes", "Select captured matching/output keys; comma-separated or none. Disable the item first.", true, "currency tag", "catalogue ID", "identity attributes", "output attributes");
        Add("enable", "Enable or disable a currency (true/false). Enabling requires a one-unit item.", true, "currency tag", "enabled");
        Add("value", "Change denomination value. Changes purchasing power of existing coins; final argument must be confirm.", true, "currency tag", "catalogue ID", "base units", "confirm");
        Add("move", "Move an item to a one-based catalogue position; its numeric catalogue ID stays unchanged. Affects equal-value ties.", true, "currency tag", "catalogue ID", "position");
        Add("removeitem", "Remove a denomination; cannot remove the last enabled one-unit item.", true, "currency tag", "catalogue ID");
        Add("remove", "Remove an unreferenced currency.", true, "currency tag");
        Add("reload", "Validate and reload the currency catalogue.", true);
        Add("cost", "Set a faction type's additional consumed currency founding cost.", true, "faction type", "currency tag", "base units");
        Add("clearcost", "Remove a faction type's currency founding cost.", true, "faction type");
        Add("transactions", "List the latest 20 currency, founding and parcel transaction outcomes.", true);
        Add("transaction", "Inspect one transaction and its item changes by alias or full ID.", true, "transaction reference");
        void Add(string operation, string description, bool admin, params string[] names)
            => RegisterCurrencyOperation(root, operation, description, admin, handler, names);
    }

    private static IChatCommand CurrencyRoot(ICoreServerAPI api, ServerCommandScope? scope = null)
        => CreateRoot(api, scope, "currency")
            .WithDescription("Currency catalogue and payments. Quote values containing spaces.")
            .RequiresPrivilege(Privilege.chat);

    private static void RegisterCurrencyOperation(IChatCommand root, string operation, string description, bool admin,
        System.Func<TextCommandCallingArgs, string, TextCommandResult> handler, params string[] names)
    {
        var command = root.BeginSubCommand(operation).WithDescription(description);
        if (admin)
            command.RequiresPrivilege(Privilege.controlserver);
        if (names.Length > 0)
            command.WithArgs(names.Select((name, i) => (ICommandArgumentParser)new FactionQuotedArgumentParser(name, last: i == names.Length - 1)).ToArray());
        command.HandleWith(args => handler(args, operation));
        command.EndSubCommand();
    }

    private static void RegisterWalletPayments(IChatCommand root, System.Func<TextCommandCallingArgs, string, TextCommandResult> handler)
    {
        RegisterCurrencyOperation(root, "pay", "Preview a payment to an online player.", false, handler, "player", "currency tag", "base units");
        root.BeginSubCommand("confirm")
            .WithDescription("Confirm a carried payment within 60 seconds using the recipient and quote code, or the full token.")
            .WithArgs(new FactionQuotedOptionsParser("recipient and quote code / full token"))
            .HandleWith(args => handler(args, "confirm"))
            .EndSubCommand();
    }

    private void RegisterParcels()
    {
        var root = ParcelRoot(api, scope);
        Add("list", "List registered parcels and drafts.", false);
        Add("info", "Inspect a parcel by name or stable ID.", false, "parcel");
        root.BeginSubCommand("bounds")
            .WithDescription("Toggle your in-world boundary display for a registered parcel or the parcel at your feet.")
            .RequiresPlayer()
            .WithArgs(new FactionQuotedArgumentParser("parcel", mandatory: false))
            .HandleWith(args => handlers.OnParcelCommand(args, "bounds"))
            .EndSubCommand();
        Add("changes", "Inspect parcel boundary changes.", false, "parcel");
        root.BeginSubCommand("marker")
            .WithDescription("Link, lift, or replace a Parcel Marker at a registered subplot corner.")
            .RequiresPlayer()
            .WithArgs(new FactionQuotedOptionsParser("link parcel subplot start|end / lift / replace parcel subplot start|end"))
            .HandleWith(handlers.OnParcelMarker)
            .EndSubCommand();
        Add("history", "Inspect parcel registration and ownership changes.", false, "parcel");
        Add("here", "Inspect the parcel at your feet.", false);
        Add("sync", "Verify native parcel protection and migrate unlinked parcel records.", true);
        Add("repairhistory", "Inspect the latest 20 protection repair audit entries; accepts a released parcel's stable ID.", true, "parcel");
        root
            .BeginSubCommand("repair")
                .WithDescription("Preview and confirm restoring a missing native claim without replacing existing claims.")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(new FactionQuotedOptionsParser("parcel / confirm parcel or token"))
                .HandleWith(handlers.OnRepairParcel)
            .EndSubCommand();
        Add("select", "Select a parcel for adding subplots; clears your temporary subplot.", true, "parcel");
        root
            .BeginSubCommand("discard")
                .WithDescription("Preview and confirm deleting an empty unowned draft.")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(new FactionQuotedOptionsParser("draft / confirm draft or token"))
                .HandleWith(handlers.OnDiscardParcel)
            .EndSubCommand();
        root
            .BeginSubCommand("create")
                .WithDescription("Create and select an unowned parcel; omit the name to generate one.")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(new FactionQuotedArgumentParser("name", mandatory: false))
                .HandleWith(handlers.OnCreateParcel)
            .EndSubCommand();
        var add = root
            .BeginSubCommand("addsubplot")
                .WithDescription("Prepare, inspect and confirm a subplot for your selected parcel.")
                .RequiresPrivilege(Privilege.controlserver);
        foreach (var entry in new[]
        {
            ("start", "Create a temporary subplot with a start corner at your feet."),
            ("end", "Set the end corner at your feet and validate the boundary."),
            ("info", "Review temporary subplot corners, area and current validity."),
            ("confirm", "Validate again and save the temporary subplot to the parcel."),
            ("cancel", "Discard your temporary subplot without changing the parcel.")
        })
        {
            string operation = "subplot-" + entry.Item1;
            add
                .BeginSubCommand(entry.Item1)
                    .WithDescription(entry.Item2)
                    .RequiresPrivilege(Privilege.controlserver)
                    .HandleWith(args => handlers.OnParcelSubplot(args, operation))
                .EndSubCommand();
        }

        add.EndSubCommand();
        root
            .BeginSubCommand("owner")
                .WithDescription("Preview an administrator ownership assignment, then confirm it.")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(new FactionQuotedOptionsParser("parcel and destination / confirm parcel and destination or token"))
                .HandleWith(handlers.OnParcelOwner)
            .EndSubCommand();
        foreach (string operation in new[]
        {
            "policy",
            "rules"
        })
        {
            string action = operation;
            root
                .BeginSubCommand(action)
                    .WithDescription("Inspect or update parcel " + action + ".")
                    .WithArgs(new FactionQuotedArgumentParser("parcel", last: false), new FactionQuotedOptionsParser("operation"))
                    .HandleWith(args => handlers.OnParcelPolicyOrRules(args, action))
                .EndSubCommand();
        }

        root
            .BeginSubCommand("rename")
                .WithDescription("Rename a parcel with owner or delegated authority.")
                .WithArgs(new FactionQuotedArgumentParser("parcel", last: false), new FactionQuotedArgumentParser("name"))
                .HandleWith(handlers.OnRenameParcel)
            .EndSubCommand();
        void Add(string operation, string description, bool admin, params string[] names)
        {
            var command = root.BeginSubCommand(operation).WithDescription(description);
            if (admin)
                command.RequiresPrivilege(Privilege.controlserver);
            if (names.Length > 0)
                command.WithArgs(names.Select((n, i) => (ICommandArgumentParser)new FactionQuotedArgumentParser(n, last: i == names.Length - 1)).ToArray());
            command.HandleWith(args => handlers.OnParcelCommand(args, operation));
            command.EndSubCommand();
        }
    }

    private void RegisterCurrencyCredits(CurrencyLedgerService service)
        => RegisterCurrencyCredits(api.ChatCommands.Get("currency"), args => handlers.OnCurrencyLedger(args, service));

    private static void RegisterCurrencyCredits(IChatCommand root, OnCommandDelegate inspect)
    {
        root
            .BeginSubCommand("ledger")
                .WithDescription("Inspect your credits and transactions; administrators can inspect all.")
                .WithArgs(new FactionQuotedOptionsParser("optional transaction alias or ID"))
                .HandleWith(inspect)
            .EndSubCommand();
    }

    private void RegisterLedger(EconomyService service)
        => RegisterLedger(api, args => handlers.OnLedger(args, service));

    internal static void RegisterLedger(ICoreServerAPI api, OnCommandDelegate handler, ServerCommandScope? scope = null)
    {
        CreateRoot(api, scope, "ledger")
            .WithDescription("Stored currencies, payments, history and faction fund disposal. Quote values containing spaces.")
            .RequiresPrivilege(Privilege.chat)
            .WithArgs(new FactionQuotedOptionsParser("operation"))
            .HandleWith(handler);
    }

    private static IChatCommand ParcelRoot(ICoreServerAPI api, ServerCommandScope? scope)
        => CreateRoot(api, scope, "parcel").WithDescription("Parcel records, native protection and subplot creation.")
            .RequiresPrivilege(Privilege.chat);

    private static void RegisterParcelPurchase(IChatCommand root, OnCommandDelegate offer, OnCommandDelegate buy)
    {
        root.BeginSubCommand("offer")
            .WithDescription("Inspect or configure an unowned parcel acquisition offer.")
            .WithArgs(new FactionQuotedArgumentParser("parcel", last: false), new FactionQuotedOptionsParser("offer operation"))
            .HandleWith(offer).EndSubCommand();
        root.BeginSubCommand("buy")
            .WithDescription("Preview and confirm a listed parcel purchase using inventory or an authorized ledger.")
            .WithArgs(new FactionQuotedOptionsParser("parcel [faction name] [inventory / ledger source] / confirm parcel and quote code or token"))
            .HandleWith(buy).EndSubCommand();
    }

    private void RegisterCoffer(EconomyService service)
        => RegisterCoffer(api, args => handlers.OnCoffer(args, service));

    private static void RegisterCoffer(ICoreServerAPI api, OnCommandDelegate handler, ServerCommandScope? scope = null)
    {
        CreateRoot(api, scope, "coffer")
            .WithDescription("Acquire, assign, inspect and replace currency Coffers.")
            .RequiresPrivilege(Privilege.chat)
            .WithArgs(new FactionQuotedOptionsParser("operation"))
            .HandleWith(handler);
    }

    private void RegisterInfluence(InfluenceService service)
        => RegisterInfluence(api, args => ModCommandHandlers.OnInfluence(args, service));

    private static void RegisterInfluence(ICoreServerAPI api, OnCommandDelegate handler)
    {
        api.ChatCommands.Get("faction")
            .BeginSubCommand("soi")
                .WithDescription("Manage faction influence, membership capacity and upkeep.")
                .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("operation"))
                .HandleWith(handler)
            .EndSubCommand();
    }

    private void RegisterTerritory(ParcelAuthorityService service)
    {
        var parcel = api.ChatCommands.Get("parcel");
        parcel
            .BeginSubCommand("authority")
                .WithDescription("Inspect/choose governing authority without changing ownership or access.")
                .WithArgs(new FactionQuotedOptionsParser("parcel / choose / confirm"))
                .HandleWith(args => handlers.OnParcelAuthority(args, service))
            .EndSubCommand();
        api.ChatCommands.Get("faction")
            .BeginSubCommand("establishment")
                .WithDescription("Governing policy and directly issued land authorizations.")
                .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("operation"))
                .HandleWith(args => handlers.OnFactionEstablishment(args, service))
            .EndSubCommand();
    }

    private void RegisterMembershipTax(MembershipTaxCommands service)
    {
        api.ChatCommands.Get("faction")
            .BeginSubCommand("membertax")
                .WithDescription("Configure membership dues for direct full members.")
                .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("operation"))
                .HandleWith(args => handlers.OnMemberTax(args, service))
            .EndSubCommand();
    }

    private void RegisterParcelBoundaries(ParcelBoundaryService service)
        => RegisterParcelBoundaries(api.ChatCommands.Get("parcel"), service, ["expansion", "expand", "release", "releaseall", "subdivide", "assemble"]);

    private static void RegisterParcelBoundaries(IChatCommand root, ParcelBoundaryService service, string[] operations)
    {
        foreach (string command in operations)
        {
            root
                .BeginSubCommand(command)
                    .WithDescription("Parcel " + command + "; quote names containing spaces.")
                    .WithArgs(new FactionQuotedOptionsParser("operation"))
                    .HandleWith(args => ModCommandHandlers.OnParcelBoundary(args, command, service))
                .EndSubCommand();
        }
    }

    private void RegisterWilderness(ParcelWildernessService service)
        => RegisterWilderness(api.ChatCommands.Get("parcel"), service);

    private static void RegisterWilderness(IChatCommand root, ParcelWildernessService service)
    {
        foreach (string operation in new[]
        {
            "wilderness",
            "claim"
        })
        {
            string command = operation;
            root
                .BeginSubCommand(command)
                    .WithDescription(command == "claim" ? "Select and acquire wilderness." : "Inspect/configure server wilderness acquisition.")
                    .WithArgs(new FactionQuotedOptionsParser("operation"))
                    .HandleWith(args => ModCommandHandlers.OnParcelWilderness(args, command, service))
                .EndSubCommand();
        }
    }

    private void RegisterParcelDocuments(ParcelDocumentService service)
    {
        var root = api.ChatCommands.Get("parcel");
        root
            .BeginSubCommand("document")
                .WithDescription("Issue a parcel reference copy or inspect a held copy.")
                .WithArgs(new FactionQuotedOptionsParser("issue parcel / inspect"))
                .HandleWith(args => handlers.OnParcelDocument(args, service))
            .EndSubCommand();
    }

    private void RegisterParcelGifts(ParcelGiftService service)
    {
        var root = api.ChatCommands.Get("parcel");
        root
            .BeginSubCommand("gift")
                .WithDescription("Offer and accept voluntary parcel gifts; quote names containing spaces.")
                .WithArgs(new FactionQuotedOptionsParser("parcel recipient / gift operation"))
                .HandleWith(args => handlers.OnParcelGift(args, service))
            .EndSubCommand();
    }

    private void RegisterParcelSales(ParcelSaleService service)
        => RegisterParcelSales(api.ChatCommands.Get("parcel"), args => handlers.OnParcelSale(args, service));

    private static void RegisterParcelSales(IChatCommand root, OnCommandDelegate handler)
        => root
            .BeginSubCommand("sale")
                .WithDescription("List or cancel a player or faction parcel sale (owner/Leader).")
                .WithArgs(new FactionQuotedOptionsParser("sale operation"))
                .HandleWith(handler)
            .EndSubCommand();

    internal static void RegisterJournalCoffer(ICoreServerAPI api, EconomyJournal.JournalCofferCommands commands, ServerCommandScope? scope)
        => RegisterCoffer(api, args => ModCommandHandlers.OnJournalCoffer(args, commands), scope);

    internal static void RegisterJournalParcel(ICoreServerAPI api, EconomyJournal.JournalParcelCommands commands, bool structuralCommands,
        ServerCommandScope? scope)
    {
        var root = api.ChatCommands.FirstOrDefault(entry => entry.Key == "parcel").Value;
        if (root?.Subcommands.Any(c => c.Name is "offer" or "buy" or "sale" or "claim" or "wilderness" or "expand" or "expansion") == true)
            throw new System.InvalidOperationException("Journal parcel payments require unused parcel payment command names.");
        root ??= ParcelRoot(api, scope);
        RegisterParcelPurchase(root, args => ModCommandHandlers.OnJournalParcelOffer(args, commands),
            args => ModCommandHandlers.OnJournalBuyParcel(args, commands));
        RegisterParcelSales(root, args => ModCommandHandlers.OnJournalParcelSale(args, commands));
        RegisterWilderness(root, commands.Wilderness);
        RegisterParcelBoundaries(root, commands.Boundaries, structuralCommands
            ? ["expansion", "expand", "release", "releaseall", "subdivide", "assemble"] : ["expansion", "expand"]);
    }

    private void RegisterParcelTaxPolicies(ParcelTaxCommands service)
    {
        api.ChatCommands.Get("faction")
            .BeginSubCommand("tax")
                .WithDescription("Configure scheduled parcel taxes and estimate charges.")
                .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("operation"))
                .HandleWith(args => handlers.OnParcelTaxPolicy(args, service))
            .EndSubCommand();
        api.ChatCommands.Get("parcel")
            .BeginSubCommand("taxnotice")
                .WithDescription("View or set the server-wide lead time for parcel tax reminders.")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(new FactionQuotedOptionsParser("optional in-game days"))
                .HandleWith(args => handlers.OnParcelTaxNotice(args, service))
            .EndSubCommand();
        api.ChatCommands.Get("parcel")
            .BeginSubCommand("maintenance")
                .WithDescription("Configure global maintenance for parcels outside active territorial taxation.")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(new FactionQuotedOptionsParser("operation"))
                .HandleWith(args => handlers.OnParcelMaintenance(args, service))
            .EndSubCommand();
    }

    private static void RegisterTaxLog(ICoreServerAPI api, OnCommandDelegate read)
        => api.ChatCommands.Get("faction")
            .BeginSubCommand("taxlog")
                .WithDescription("Read a faction's tax receivables and incoming payments.")
                .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("scope and page"))
                .HandleWith(read)
            .EndSubCommand();

    private static void RegisterTaxForgiveness(ICoreServerAPI api, OnCommandDelegate forgive)
        => api.ChatCommands.Get("faction")
            .BeginSubCommand("taxforgive")
                .WithDescription("Preview and confirm forgiveness of an unpaid parcel or membership tax bill.")
                .WithArgs(new FactionQuotedOptionsParser("bill and reason, or confirmation"))
                .HandleWith(forgive)
            .EndSubCommand();

    private static void RegisterTaxNotebooks(ICoreServerAPI api, OnCommandDelegate issue, OnCommandDelegate read)
    {
        api.ChatCommands.Get("faction")
            .BeginSubCommand("taxnotebook")
                .WithDescription("Issue a live creditor tax notebook with a fixed scope.")
                .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("full or incoming"))
                .HandleWith(issue)
            .EndSubCommand();
        api.ChatCommands.Get("parcel")
            .BeginSubCommand("taxnotebook")
                .WithDescription("Read a page of the held tax notebook.")
                .WithArgs(new FactionQuotedOptionsParser("optional page"))
                .HandleWith(read)
            .EndSubCommand();
    }

    internal static void RegisterJournalBilling(ICoreServerAPI api, ParcelTaxPaymentCommands payments, EconomyJournal.JournalTaxCommands commands,
        ParcelTaxCreditorLog log, ParcelTaxNotebookService? notebooks, InfluenceService? influence)
    {
        var parcel = api.ChatCommands.FirstOrDefault(entry => entry.Key == "parcel").Value;
        var faction = api.ChatCommands.FirstOrDefault(entry => entry.Key == "faction").Value;
        if (parcel == null || faction == null
            || parcel.Subcommands.Any(c => c.Name is "taxbills" or "taxpay" or "taxnotebook")
            || faction.Subcommands.Any(c => c.Name is "membertaxbills" or "membertaxpay" or "soi" or "taxlog" or "taxnotebook" or "taxforgive"))
            throw new System.InvalidOperationException("Journal billing requires parcel and faction roots with unused billing command names.");
        RegisterTaxPayments(api, payments);
        RegisterInfluence(api, args => influence == null ? ModCommandHandlers.OnJournalUpkeep(args, commands) : ModCommandHandlers.OnInfluence(args, influence));
        RegisterTaxLog(api, args => ModCommandHandlers.OnTaxLog(args, log));
        RegisterTaxForgiveness(api, args => ModCommandHandlers.OnTaxForgive(args, log));
        if (notebooks != null)
            RegisterTaxNotebooks(api, args => ModCommandHandlers.OnIssueTaxNotebook(args, notebooks), args => ModCommandHandlers.OnReadTaxNotebook(args, notebooks));
    }

    internal static void RegisterJournalCurrency(ICoreServerAPI api, EconomyJournal.JournalEconomyCommands commands, EconomyJournal.JournalRuntime runtime,
        ServerCommandScope? scope)
    {
        var root = CurrencyRoot(api, scope);
        TextCommandResult Handle(TextCommandCallingArgs args, string operation)
            => ModCommandHandlers.OnJournalCurrency(args, operation, api, commands, runtime);
        if (runtime.HasCatalogueCommands) RegisterCurrencyCatalogue(root, Handle);
        else RegisterWalletPayments(root, Handle);
        RegisterCurrencyCredits(root, args => ModCommandHandlers.OnJournalCurrencyLedger(args, commands.History));
    }

    private static void RegisterTaxPayments(ICoreServerAPI api, ParcelTaxPaymentCommands service)
    {
        var root = api.ChatCommands.Get("parcel");
        root
            .BeginSubCommand("taxbills")
                .WithDescription("View a parcel's issued tax bills and their payment status.")
                .WithArgs(new FactionQuotedOptionsParser("parcel"))
                .HandleWith(args => ModCommandHandlers.OnParcelTaxBills(args, service))
            .EndSubCommand();
        root
            .BeginSubCommand("taxpay")
                .WithDescription("Preview and confirm full payment of a selected parcel tax bill.")
                .WithArgs(new FactionQuotedOptionsParser("parcel and bill, or confirmation"))
                .HandleWith(args => ModCommandHandlers.OnParcelTaxPay(args, service))
            .EndSubCommand();
        var faction = api.ChatCommands.Get("faction");
        faction
            .BeginSubCommand("membertaxbills")
                .WithDescription("View your issued membership dues.")
                .WithArgs(new FactionQuotedOptionsParser("optional faction"))
                .HandleWith(args => ModCommandHandlers.OnMemberTaxBills(args, service))
            .EndSubCommand();
        faction
            .BeginSubCommand("membertaxpay")
                .WithDescription("Preview and confirm full payment of one of your membership bills.")
                .WithArgs(new FactionQuotedOptionsParser("bill or confirmation"))
                .HandleWith(args => ModCommandHandlers.OnMemberTaxPay(args, service))
            .EndSubCommand();
    }
}
