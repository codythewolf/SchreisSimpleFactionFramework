using System;

namespace FactionFramework;

internal static class ParcelBuyConfirmation
{
    private const string Command = "/parcel buy confirm ";

    internal static string Code(string token) => RecordAlias.Format(RecordAlias.ParcelBuy, token);

    internal static string Prompt(string name, string token)
        => $"\nConfirm within 60 seconds by typing: {Command}{FactionCommandArguments.Quote(name)} {Code(token)}"
            + "\nFull-token confirmation:\n" + Command + token;

    internal static string Match(string name, string code, string? expectedName, string? token)
    {
        if (token == null)
            throw new InvalidOperationException("Purchase preview missing or expired. Request a new preview.");
        if (!string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(code, Code(token), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Parcel name and quote code must match your current purchase preview.");
        return token;
    }

    internal static void RequireSameTender(CurrencySelection? shown, CurrencySelection? current)
    {
        if (shown?.Paid != current?.Paid || shown?.Change != current?.Change)
            throw new InvalidOperationException("Inventory deduction or change differs from the preview. Request a new purchase preview.");
    }
}

internal sealed record LegacyParcelPurchaseQuote(string Id, string Buyer, bool ListedSale, string Parcel, string Name,
    string Snapshot, string Kind, string OwnerId, string Access, string Policy, string Catalogue, string TaxStamp,
    DateTimeOffset Expires, string? Source, CurrencySelection? Tender);
