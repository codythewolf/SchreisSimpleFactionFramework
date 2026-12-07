using System;
using System.Collections.Generic;

namespace FactionFramework;

internal static class RecordAlias
{
    private const int PrefixLength = 12;
    internal const string Bill = "b-";
    internal const string CoinGroup = "g-";
    internal const string Gift = "gift-";
    internal const string DiplomaticProposal = "p-";
    internal const string TemporarySubplot = "t-";
    internal const string LandSelection = "sel-";
    internal const string EstablishmentGrant = "eg-";
    internal const string SoIGrant = "sg-";
    internal const string ParcelBuy = "buy-";
    internal const string TaxPay = "pay-";
    internal const string Confirmation = "q-";
    internal const string HostingApproval = "host-";
    internal const string Application = "app-";
    internal const string Transaction = "tx-";

    internal static string Format(string kind, string id) => kind + id[..PrefixLength].ToLowerInvariant();

    internal static bool IsAlias(string kind, string reference)
        => reference.Length == kind.Length + PrefixLength && reference.StartsWith(kind, StringComparison.OrdinalIgnoreCase);

    internal static string TransactionHint(string id)
        => id.Length >= PrefixLength ? $" | Alias: {Format(Transaction, id)}" : "";

    internal static string Resolve(string kind, string reference, IEnumerable<string> ids)
    {
        if (!IsAlias(kind, reference))
            return reference;

        var prefix = reference.AsSpan(kind.Length);
        string? match = null;
        foreach (string id in ids)
        {
            if (!id.AsSpan().StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || id == match) continue;
            if (match != null) throw new InvalidOperationException("This alias is ambiguous. Use the full ID.");
            match = id;
        }

        return match ?? reference;
    }
}
