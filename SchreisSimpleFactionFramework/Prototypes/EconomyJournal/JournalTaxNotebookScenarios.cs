using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class JournalTaxNotebookSeed
{
    internal string World = "", Creditor = "", Reader = "", Notebook = "", Oldest = "", Latest = "";
    internal Dictionary<string, byte[]> PlayerData = new();
}

[AtlasWorld(Mods = new[] { "Fixtures/TaxNotebookAssets" })]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalTaxNotebookScenarios(JournalTaxNotebookSeed seed) : AtlasScenarioBase, IClassFixture<JournalTaxNotebookSeed>
{
    private const string FactionName = "Notebook settlement";
    private const string ReaderName = "JTaxBookReader";

    private (FactionService Factions, ParcelService Parcels, JournalRuntime Host, ParcelAuthorityService Authority) Open(bool fresh)
    {
        var fixture = JournalBillingCalendarScenarios.Open(World.Api, fresh, true, 1);
        World.Api.ChatCommands.Create("parcel").RequiresPrivilege(Privilege.chat);
        World.Api.ChatCommands.Create("faction").RequiresPrivilege(Privilege.chat);
        fixture.Journal.RegisterBillingCommands();
        return fixture;
    }

    private async Task<ITestPlayer> Ordinary(string name)
    {
        var player = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(player.Player, "suplayer");
        World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.False(player.Player.HasPrivilege(Privilege.controlserver));
        InventoryPaymentFixture.Hold(World.Api, player.Player, 0);
        return player;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_NotebooksKeepTheirScopeAsHeldPaymentsPostAndPaginate()
    {
        var (factions, parcels, runtime, authority) = Open(fresh: true);
        using var host = runtime;
        using var territorial = authority;
        var governor = await Ordinary("JTaxBookIssuer");
        var reader = await Ordinary(ReaderName);
        seed.Reader = reader.Player.PlayerUID;
        seed.World = host.Read().WorldId;
        seed.Creditor = RuntimeFixture.Id();
        string leader = governor.Player.PlayerUID;
        Good(factions.AddFaction(new() { Id = seed.Creditor, Name = FactionName, TypeId = "settlement", LeaderUid = leader, MemberUids = [leader] }));
        string parcel = RuntimeFixture.Id();
        Good(parcels.RegisterWilderness(parcel, "Notebook field", 0, [ParcelSubplot.Between(150, 150, 151, 151)],
            "player", seed.Reader, seed.Reader, "server", RuntimeFixture.Id()));
        var world = parcels.Snapshot();
        long today = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var bills = new List<string>();
        for (int i = 0; i < 9; i++)
        {
            long start = today - 10 + i;
            var cycle = world.Taxes.StartCycle(parcels.Find(parcel), seed.Creditor, new("coins", 3, 0), start, start + 1);
            world.Taxes.Issue(cycle.Id, today);
            bills.Add(cycle.Id);
        }
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(world));
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        seed.Oldest = bills[0];
        seed.Latest = bills[^1];
        string credit = RuntimeFixture.Register(host, new(PartyKind.Faction, seed.Creditor));
        string debit = RuntimeFixture.Register(host, new(PartyKind.Player, seed.Reader));
        RuntimeFixture.Issue(host, debit, "3", 1);
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), credit, true, "Hold test receipts", ContractFixture.Now);

        await Say(reader, $"/faction taxlog \"{FactionName}\" both incoming", "direct faction rank");
        await Say(reader, $"/faction taxnotebook \"{FactionName}\" both full", "does not permit");
        await Say(governor, $"/faction taxnotebook \"{FactionName}\" both full", "Issued a both full tax notebook");
        await Say(governor, $"/faction taxnotebook \"{FactionName}\" both incoming", "Issued a both incoming tax notebook");
        var references = parcels.Snapshot().Taxes.Notebooks.Values.ToDictionary(book => book.Scope);
        Assert.All(references.Values, book => Assert.Equal(TaxLogScope.Both, book.TaxScope));
        var full = Take(governor, references[ParcelTaxNotebookScope.Full].Id);
        var incoming = Take(governor, references[ParcelTaxNotebookScope.Incoming].Id);
        seed.Notebook = incoming.Attributes.GetString(ParcelTaxNotebookService.IdAttribute);
        Assert.False(incoming.Attributes.HasAttribute("text"));
        incoming.Attributes.SetString("scope", "full");

        var billing = host.Billing!;
        Assert.Equal(3, billing.Collect(seed.Latest, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].AvailableHeld);
        Assert.Equal(0, billing.Deliver(seed.Latest, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].Delivered);
        Select(reader, full);
        string held = await Say(reader, "/parcel taxnotebook", "Funds held for delivery");
        Assert.Contains("Delivery deferred", held);
        Assert.DoesNotContain("Payment received", held);
        Select(reader, incoming);
        string empty = await Say(reader, "/parcel taxnotebook", "No entries.");
        Assert.DoesNotContain("Funds held for delivery", empty);
        Assert.DoesNotContain("Bill issued", empty);

        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), credit, false, "Release test receipts", ContractFixture.Now);
        for (int i = 0; i < bills.Count; i++)
        {
            var date = ContractFixture.Now.AddMinutes(i + 1);
            if (bills[i] != seed.Latest) billing.Collect(bills[i], RuntimeFixture.Id(), date);
            Assert.Equal(3, billing.Deliver(bills[i], RuntimeFixture.Id(), date).Currencies["coins"].Delivered);
        }
        Assert.Equal(27, host.Read().Balance(credit, "coins"));
        Assert.Empty(factions.TaxPaymentsSnapshot());
        string page = await Say(reader, "/parcel taxnotebook", "Page 1/2");
        Assert.Contains(seed.Latest, page);
        Assert.DoesNotContain(seed.Oldest, page);
        Assert.DoesNotContain("Funds held for delivery", page);
        string second = await Say(reader, "/parcel taxnotebook 2", "Page 2/2");
        Assert.Contains(seed.Oldest, second);
        await Say(governor, $"/faction taxlog \"{FactionName}\" both incoming 2", seed.Oldest);
        await Say(governor, $"/faction taxlog \"{FactionName}\" membership incoming", "No entries.");

        governor.Player.Disconnect();
        reader.Player.Disconnect();
        await World.Until(() => !governor.IsConnected && !reader.IsConnected);
        await World.Ticks(3);
        await World.SaveNow();
        var server = (ServerMain)World.Api.World;
        await World.Until(() => !server.PlayerDataManager.playerDataDirty && !server.PlayerDataManager.playerGroupsDirty, timeoutTicks: 3000);
        string path = World.Api.GetOrCreateDataPath("Playerdata");
        seed.PlayerData = Directory.EnumerateFiles(path, "*.json", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(path, file), File.ReadAllBytes);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_AHandedOverNotebookKeepsItsReferenceAndJournalHistoryAfterRestart()
    {
        string path = World.Api.GetOrCreateDataPath("Playerdata");
        foreach (var (relative, data) in seed.PlayerData)
        {
            string target = Path.Combine(path, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, data);
        }
        var (_, parcels, runtime, authority) = Open(fresh: false);
        using var host = runtime;
        using var territorial = authority;
        Assert.Equal(seed.World, host.Read().WorldId);
        var reader = await World.JoinPlayer(ReaderName);
        Assert.Equal(seed.Reader, reader.Player.PlayerUID);
        Select(reader, Take(reader, seed.Notebook));
        Assert.Equal(ParcelTaxNotebookScope.Incoming, parcels.FindTaxNotebook(seed.Notebook).Scope);
        string page = await Say(reader, "/parcel taxnotebook 2", "Payment received");
        Assert.Contains(seed.Oldest, page);
        Assert.Contains("Page 2/2", page);
        Assert.DoesNotContain("Bill issued", page);
        Assert.Equal(27, host.Read().Balance(host.Read().Ledger(new Party(PartyKind.Faction, seed.Creditor))!.Id, "coins"));
    }

    private static ItemStack Take(ITestPlayer player, string id)
    {
        var slot = Assert.Single(InventoryPaymentFixture.Slots(player.Player), s => s.Itemstack?.Attributes.GetString(ParcelTaxNotebookService.IdAttribute) == id);
        var stack = slot.Itemstack!;
        slot.Itemstack = null;
        slot.MarkDirty();
        return stack;
    }

    private static void Select(ITestPlayer player, ItemStack stack)
    {
        var slot = player.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = stack;
        slot.MarkDirty();
    }

    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);
}
