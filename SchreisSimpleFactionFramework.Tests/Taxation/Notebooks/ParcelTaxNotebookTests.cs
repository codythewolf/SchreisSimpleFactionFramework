using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxNotebookUsesIssuedScopeAndReadsLiveAfterTransferAndReload()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("NotebookGov");
        var payer = await Ordinary("NotebookPayer");
        await Found(governor, "town", "Notebook Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Notebook Town", Preview(governor, "Notebook Town", "found"));
        LandFees();
        Currencies();
        string parcelId = ClaimSelection(payer, "Notebook Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        var log = new ParcelTaxCreditorLog(World.Api, parcels, Mod.Factions!, Mod.Currencies!);
        var books = new ParcelTaxNotebookService(World.Api, parcels, Mod.Factions!, log, Mod.Currencies!.Journal);
        string faction = Find("Notebook Town")!.Id;
        var snapshot = parcels.Snapshot();
        long today = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var cycle = snapshot.Taxes.StartCycle(parcels.Find(parcelId), faction, new("coins", 3, 0), today - 2, today - 1);
        snapshot.Taxes.Issue(cycle.Id, today);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();

        Assert.False(books.Issue(As(payer), faction, ["full"]).Succeeded);
        Assert.False(log.Handle(As(payer), faction, ["incoming"]).Succeeded);
        Assert.Throws<InvalidOperationException>(() => books.Read(payer.Player, 1));
        await governor.Say("/faction taxnotebook \"Notebook Town\" incoming");
        Good(books.Issue(As(governor), faction, ["full"]));
        var issued = parcels.Snapshot().Taxes.Notebooks.Values.ToDictionary(book => book.Scope);
        Assert.Equal(2, issued.Count);
        var governorSlots = new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName }
            .SelectMany(name => governor.Player.InventoryManager.GetOwnInventory(name)).ToArray();
        ItemStack Transfer(ParcelTaxNotebookScope scope)
        {
            string id = issued[scope].Id;
            var slot = governorSlots.Single(s => s.Itemstack?.Attributes.GetString(ParcelTaxNotebookService.IdAttribute) == id);
            var stack = slot.Itemstack!;
            slot.Itemstack = null;
            slot.MarkDirty();
            return stack;
        }
        var incoming = Transfer(ParcelTaxNotebookScope.Incoming);
        var full = Transfer(ParcelTaxNotebookScope.Full);
        var notebookItem = Assert.IsType<ItemTaxNotebook>(incoming.Item);
        Assert.Contains("(incoming)", notebookItem.GetHeldItemName(incoming));
        Assert.Contains("(full)", notebookItem.GetHeldItemName(full));
        Assert.False(incoming.Attributes.HasAttribute("text"));
        void Select(ItemStack stack)
        {
            var slot = payer.Player.InventoryManager.ActiveHotbarSlot;
            slot.Itemstack = stack;
            slot.MarkDirty();
        }

        var forged = incoming.Clone();
        forged.Attributes.SetString("scope", "full");
        Select(forged);
        string before = books.Read(payer.Player, 1).Text;
        Assert.Contains("Incoming payments", before);
        Assert.Contains("No entries.", before);
        Assert.DoesNotContain("Bill issued", before);
        forged.Attributes.SetString(ParcelTaxNotebookService.IdAttribute, Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(() => books.Read(payer.Player, 1));
        Select(full);
        Assert.Contains("Bill issued", books.Read(payer.Player, 1).Text);

        var manual = new ParcelTaxPaymentCommands(World.Api, parcels, Mod.Factions!, Mod.Economy!, Mod.Currencies!);
        Hold(payer, "game:gear-rusty", 3);
        string payment = Confirmation(manual.Pay(As(payer), [parcelId, cycle.Id]), "/parcel taxpay confirm ");
        Good(manual.Pay(As(payer), ["confirm", payment]));
        Mod.Factions!.Load();
        parcels.Load();

        Select(incoming);
        Assert.Equal(issued[ParcelTaxNotebookScope.Incoming].Id, books.Read(payer.Player, 1).NotebookId);
        string after = books.Read(payer.Player, 1).Text;
        Assert.Contains("Payment received", after);
        Assert.DoesNotContain("Bill issued", after);
        int chatStart = payer.Client.ChatLines().Count();
        await payer.Say("/parcel taxnotebook");
        Assert.Contains(payer.Client.ChatLines().Skip(chatStart), line => line.Contains("Payment received"));
        Assert.False(log.Handle(As(payer), faction, ["incoming"]).Succeeded);

        var moreBills = parcels.Snapshot();
        var newCycles = Enumerable.Range(0, 8).Select(index =>
        {
            long start = today - 11 + index;
            var extra = moreBills.Taxes.StartCycle(parcels.Find(parcelId), faction, new("coins", 3, 0), start, start + 1);
            moreBills.Taxes.Issue(extra.Id, today);
            return extra.Id;
        }).ToArray();
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(moreBills));
        parcels.Load();

        Hold(payer, "game:gear-rusty", 24);
        Good(Mod.Economy!.Deposit(As(payer), "me", "coins"));
        foreach (string bill in newCycles)
        {
            string token = Confirmation(manual.Pay(As(payer), [parcelId, bill, "ledger", "me"]), "/parcel taxpay confirm ");
            Good(manual.Pay(As(payer), ["confirm", token]));
        }

        Mod.Factions.Load();
        parcels.Load();
        Select(incoming);
        string firstPage = books.Read(payer.Player, 1).Text;
        Assert.Contains("Page 1/2", firstPage);
        Assert.Equal(newCycles.Reverse().ToArray(), DeliveredBillIds(firstPage));

        int pageStart = payer.Client.ChatLines().Count();
        await payer.Say("/parcel taxnotebook 2");
        string secondPage = string.Join("\n", payer.Client.ChatLines().Skip(pageStart));
        Assert.Contains("Page 2/2", secondPage);
        Assert.Equal(new[] { cycle.Id }, DeliveredBillIds(secondPage));

        Assert.Throws<InvalidOperationException>(() => books.Read(payer.Player, 3));
        Assert.DoesNotContain("Bill issued", firstPage);
        Assert.DoesNotContain("Bill issued", secondPage);

        static string[] DeliveredBillIds(string page) => page.Split('\n')
            .Where(line => line.Contains("Payment received", StringComparison.Ordinal))
            .Select(line => line.Split("Bill ID=", StringSplitOptions.None)[1].Trim()).ToArray();

        NoEngineErrors();
    }
}
