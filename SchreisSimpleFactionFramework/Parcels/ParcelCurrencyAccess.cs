using System;

namespace FactionFramework;

// Currency reads shared by parcel configuration and command previews.
internal sealed record ParcelCurrencyAccess(Action RequireAvailable, Action<string> RequireEnabled,
    Func<string, long, string> FormatAmount, Func<string, long, string> FormatEquivalent)
{
    internal static ParcelCurrencyAccess From(CurrencyService currency) => new(
        () => { if (!currency.IsLoaded) throw new InvalidOperationException("Currency catalogue unavailable."); },
        tag => _ = currency.Resolve(tag), currency.FormatAmount, (tag, value) => currency.FormatEquivalent(tag, value));
}
