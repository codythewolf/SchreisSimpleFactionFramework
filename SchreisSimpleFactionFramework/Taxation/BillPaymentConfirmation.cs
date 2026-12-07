using System;

namespace FactionFramework;

internal sealed class BillPaymentConfirmation(ParcelService parcels, string billId, string token)
{
    private readonly string alias = BillReference.Alias(billId);
    private readonly string code = RecordAlias.Format(RecordAlias.TaxPay, parcels.NewAliasedId(RecordAlias.TaxPay));
    internal string Token { get; } = token;

    internal bool Matches(string[] args) => args switch
    {
        ["confirm", var full] => full == Token,
        ["confirm", var bill, var suppliedCode] => string.Equals(suppliedCode, code, StringComparison.OrdinalIgnoreCase)
            && (bill == billId || string.Equals(bill, alias, StringComparison.OrdinalIgnoreCase)),
        _ => false
    };

    internal string Prompt(string command) => $"\nConfirm within 60 seconds by typing: {command} confirm {alias} {code}"
        + $"\nFull-token confirmation:\n{command} confirm {Token}";
}
