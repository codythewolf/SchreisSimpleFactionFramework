using System.Collections;
using System.Reflection;
using System.Text.Json;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class EconomyDeepCopyTests
{
    private static EconomyWorldData Legacy(EconomyWorldData value) => JsonSerializer.Deserialize<EconomyWorldData>(JsonSerializer.Serialize(value))!;
    internal static EconomyWorldData Populated()
    {
        int sequence = 0;
        return (EconomyWorldData)Build(typeof(EconomyWorldData), "economy", ref sequence);
    }
    private static object Build(Type type, string path, ref int sequence)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        int number = ++sequence;
        if (type == typeof(string)) return path + "-" + number;
        if (type == typeof(bool)) return true;
        if (type == typeof(int)) return number;
        if (type == typeof(long)) return (long)number;
        if (type == typeof(double)) return number + 0.25;
        if (type.IsEnum) return Enum.GetValues(type).GetValue(Enum.GetValues(type).Length - 1)!;
        if (type.IsArray)
        {
            var array = Array.CreateInstance(type.GetElementType()!, 2);
            for (int i = 0; i < 2; i++) array.SetValue(Build(type.GetElementType()!, path + "[" + i + "]", ref sequence), i);
            return array;
        }
        if (typeof(IDictionary).IsAssignableFrom(type))
        {
            var map = (IDictionary)Activator.CreateInstance(type)!; var args = type.GetGenericArguments();
            for (int i = 0; i < 2; i++) map.Add(Build(args[0], path + ".key" + i, ref sequence), Build(args[1], path + ".value" + i, ref sequence));
            return map;
        }
        if (typeof(IList).IsAssignableFrom(type))
        {
            var list = (IList)Activator.CreateInstance(type)!;
            for (int i = 0; i < 2; i++) list.Add(Build(type.GetGenericArguments()[0], path + "[" + i + "]", ref sequence));
            return list;
        }
        Assert.Equal(typeof(EconomyWorldData).Assembly, type.Assembly);
        var ctor = type.GetConstructor(Type.EmptyTypes) ?? type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var parameters = new List<object>();
        foreach (var parameter in ctor.GetParameters()) parameters.Add(Build(parameter.ParameterType, path + "." + parameter.Name, ref sequence));
        var value = ctor.Invoke(parameters.ToArray());
        foreach (var property in type.GetProperties().Where(p => p.SetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0))
            property.SetValue(value, Build(property.PropertyType, path + "." + property.Name, ref sequence));
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => !f.IsInitOnly))
            field.SetValue(value, Build(field.FieldType, path + "." + field.Name, ref sequence));
        return value;
    }
    private static void Detached(object? source, object? copy)
    {
        if (source == null) { Assert.Null(copy); return; }
        Assert.NotNull(copy); Assert.Equal(source.GetType(), copy!.GetType());
        if (source is string || source.GetType().IsValueType) { Assert.Equal(source, copy); return; }
        Assert.NotSame(source, copy);
        if (source is IDictionary map)
        {
            var result = (IDictionary)copy; Assert.Equal(map.Count, result.Count);
            foreach (var key in map.Keys) Detached(map[key], result[key]);
            return;
        }
        if (source is IEnumerable sequence)
        {
            var left = sequence.Cast<object?>().ToArray(); var right = ((IEnumerable)copy).Cast<object?>().ToArray();
            Assert.Equal(left.Length, right.Length);
            for (int i = 0; i < left.Length; i++) Detached(left[i], right[i]);
            return;
        }
        foreach (var property in source.GetType().GetProperties().Where(p => p.SetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0))
            Detached(property.GetValue(source), property.GetValue(copy));
        foreach (var field in source.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => !f.IsInitOnly))
            Detached(field.GetValue(source), field.GetValue(copy));
    }

    [Fact]
    public void EveryPersistedFieldMatchesLegacySerializationAndEveryObjectIsDetached()
    {
        var source = Populated(); string before = JsonSerializer.Serialize(source);
        var copy = source.Copy();
        Assert.Equal(JsonSerializer.Serialize(Legacy(source)), JsonSerializer.Serialize(copy));
        Detached(source, copy);
        copy.TaxReceivableResolutions.First().Value.Bills[0] = copy.TaxReceivableResolutions.First().Value.Bills[1];
        copy.Transactions[0].Fee!.Costs[0].BaseUnits++;
        copy.Transactions[0].ParcelSale!.LastMessage = "changed";
        copy.Ledgers[0].Dissolution!.Allocations.Clear();
        copy.ArchivedTransactions[0].Summary.Changes.Clear();
        Assert.Equal(before, JsonSerializer.Serialize(source));
    }

    [Fact]
    public void NullCollectionsElementsAndOptionalPayloadsKeepLegacyShape()
    {
        var source = new EconomyWorldData { Catalogue = null!, Ledgers = null!, Coffers = [null!], ArchiveBatches = [null!],
            Transactions = [new() { Actor = null!, LedgerIds = null!, Changes = [null!], Legs = null!, ChargeHistory = [null!] }],
            ArchivedTransactions = [null!, new() { Summary = null!, LedgerDeltas = null! }], TaxPayments = [null!], TaxRetries = [null!],
            ParcelPayments = [null!, new() { Cost = null!, Before = [] }], TaxReceivableResolutions = new() { ["missing"] = null! } };
        Assert.Equal(JsonSerializer.Serialize(Legacy(source)), JsonSerializer.Serialize(source.Copy()));
    }

    [Fact]
    public void TransientArchiveDeltasResetWithoutChangingTheSourceOrPreservingAliases()
    {
        var transaction = new EconomyTransaction { ArchivedDeltas = [new("ledger", "coins", 3)] };
        var source = new EconomyWorldData { Transactions = [transaction, transaction], ArchivedTransactions = [new() { Summary = transaction }] };
        var copy = source.Copy();
        Assert.NotSame(copy.Transactions[0], copy.Transactions[1]);
        Assert.NotSame(copy.Transactions[0], copy.ArchivedTransactions[0].Summary);
        Assert.All(copy.Transactions, t => Assert.Null(t.ArchivedDeltas));
        Assert.Null(copy.ArchivedTransactions[0].Summary.ArchivedDeltas);
        Assert.Single(transaction.ArchivedDeltas!);
        Assert.Equal(JsonSerializer.Serialize(Legacy(source)), JsonSerializer.Serialize(copy));
    }

    [Fact]
    public void TextAndDictionaryNormalizationMatchesJsonIncludingMalformedUtf16()
    {
        foreach (string text in new[] { "plain", "£ 雪 🪙", "bad\uD800", "\uDC00x\uD800\uD800\uDC00", "quote \" newline\n" })
        {
            var source = Populated(); source.Catalogue = text; source.Transactions[0].Request = text;
            source.Ledgers[0].Currencies[0].Coins[0].Template = text;
            source.TaxReceivableResolutions = new(StringComparer.OrdinalIgnoreCase) { ["first"] = new("creditor", text, TaxReceivableDisposition.Forgive, [], 1),
                ["\uD800"] = new("older", text, TaxReceivableDisposition.Forgive, [], 2), ["\uD801"] = new("newer", text, TaxReceivableDisposition.Forgive, [], 3) };
            var copy = source.Copy();
            Assert.Equal(JsonSerializer.Serialize(Legacy(source)), JsonSerializer.Serialize(copy));
            Assert.False(copy.TaxReceivableResolutions.ContainsKey("FIRST"));
        }
    }

    [Fact]
    public void CheckedCurrencyValuesRetainLegacyOverflowFailure()
    {
        var source = new EconomyWorldData { Ledgers = [new() { Currencies = [new() { Coins = [new() { Quantity = long.MaxValue, UnitValue = 2 }] }] }] };
        Assert.Throws<OverflowException>(() => Legacy(source));
        Assert.Throws<OverflowException>(() => source.Copy());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteDatesAndCutoffsRetainLegacyRejection(double value)
    {
        var source = new EconomyWorldData { TaxCutoff = new(1, value) };
        Assert.Throws<ArgumentException>(() => Legacy(source)); Assert.Throws<ArgumentException>(() => source.Copy());
        source.TaxCutoff = null; source.TaxReceivableResolutions["creditor"] = new("creditor", "actor", TaxReceivableDisposition.Forgive, [], value);
        Assert.Throws<ArgumentException>(() => Legacy(source)); Assert.Throws<ArgumentException>(() => source.Copy());
    }
}