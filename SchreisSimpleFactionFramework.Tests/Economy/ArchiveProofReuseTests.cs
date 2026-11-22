using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ArchiveProofReuseTests
{
    internal static object? Witness(EconomyArchiveReceipt receipt) => typeof(EconomyArchiveReceipt).GetField("verifiedProof", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(receipt);
    private static EconomyArchiveReceipt Payload()
    {
        var receipt = EconomyDeepCopyTests.Populated().ArchivedTransactions[0];
        receipt.ProofHash = receipt.Checksum(); return receipt;
    }
    private static EconomyArchiveReceipt Copy(EconomyArchiveReceipt receipt) => new EconomyWorldData { ArchivedTransactions = [receipt] }.Copy().ArchivedTransactions[0];
    private static EconomyWorldData Valid()
    {
        string ledger = Guid.NewGuid().ToString("N");
        var source = new EconomyTransaction { Actor = "server", Operation = "test", FinalizedUtc = DateTimeOffset.UtcNow.ToString("O"), LedgerIds = [ledger] };
        var batch = new EconomyArchiveBatch { Id = Guid.NewGuid().ToString("N"), WorldId = "world", CreatedUtc = source.Utc,
            CutoffUtc = source.Utc, Checksum = new string('A', 64), HoldingsHash = new string('B', 64), Count = 1, Bytes = 100 };
        return new() { Ledgers = [new() { Id = ledger, OwnerKind = "player", OwnerId = "alice" }], ArchiveBatches = [batch], ArchivedTransactions = [EconomyArchiveReceipt.Create(batch.Id, source)] };
    }

    [Fact]
    public void VerifiedWitnessIsReusedAcrossDetachedCopiesButNeverSerialized()
    {
        var receipt = Payload(); Assert.Null(Witness(receipt));
        Assert.True(receipt.VerifyProof()); var witness = Witness(receipt); Assert.NotNull(witness);
        Assert.True(receipt.VerifyProof()); Assert.Same(witness, Witness(receipt));
        var copy = Copy(receipt); Assert.Same(witness, Witness(copy)); Assert.NotSame(receipt.Summary, copy.Summary);
        Assert.True(copy.VerifyProof()); Assert.Same(witness, Witness(copy));
        string serialized = JsonSerializer.Serialize(copy); Assert.DoesNotContain("verifiedProof", serialized);
        var loaded = JsonSerializer.Deserialize<EconomyArchiveReceipt>(serialized)!;
        Assert.Null(Witness(loaded)); Assert.True(loaded.VerifyProof()); Assert.NotSame(witness, Witness(loaded));
    }

    [Fact]
    public void EveryPersistedPayloadMutationRejectsStaleProofEvenAfterWitnessTransfer()
    {
        var source = Payload(); Assert.True(source.VerifyProof()); var originalWitness = Witness(source);
        var changes = Mutations(source, r => r, null, "receipt").ToArray();
        Assert.True(changes.Length > 100, "The full nested payload must be exercised.");
        foreach (var change in changes)
        {
            var copy = Copy(source); Assert.Same(originalWitness, Witness(copy));
            change.Apply(copy);
            Assert.False(copy.VerifyProof(), "Stale proof accepted after mutation: " + change.Name);
            Assert.Null(Witness(copy));
            Assert.True(source.VerifyProof()); Assert.Same(originalWitness, Witness(source));
        }
    }

    private sealed record Mutation(string Name, Action<EconomyArchiveReceipt> Apply);
    private static IEnumerable<Mutation> Mutations(object value, Func<EconomyArchiveReceipt, object?> get,
        Action<EconomyArchiveReceipt, object?>? set, string path)
    {
        Type type = value.GetType();
        if (set != null)
        {
            if (!type.IsValueType) yield return new(path + "=null", r => set(r, null));
            object? different = value switch
            {
                string text => text + "!", bool flag => !flag, int number => number + 1, long number => number + 1,
                double number => number + 1, _ when type.IsEnum => Enum.GetValues(type).Cast<object>().First(v => !v.Equals(value)), _ => null
            };
            if (different != null) yield return new(path + "=changed", r => set(r, different));
        }
        if (value is string || type.IsValueType) yield break;
        if (value is IList list)
        {
            if (!list.IsFixedSize) yield return new(path + ".clear", r => ((IList)get(r)!).Clear());
            if (list.Count > 1) yield return new(path + ".reverse", r => { var target = (IList)get(r)!; (target[0], target[1]) = (target[1], target[0]); });
            for (int i = 0; i < list.Count; i++)
            {
                int index = i; if (list[i] == null) continue;
                foreach (var mutation in Mutations(list[i]!, r => ((IList)get(r)!)[index], (r, v) => ((IList)get(r)!)[index] = v, path + "[" + index + "]")) yield return mutation;
            }
            yield break;
        }
        foreach (var property in type.GetProperties().Where(p => p.SetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0
            && p.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.Always))
        {
            object? child = property.GetValue(value); if (child == null) continue;
            foreach (var mutation in Mutations(child, r => property.GetValue(get(r)), (r, v) => property.SetValue(get(r), v), path + "." + property.Name)) yield return mutation;
        }
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public).Where(f => !f.IsInitOnly
            && f.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.Always))
        {
            object? child = field.GetValue(value); if (child == null) continue;
            foreach (var mutation in Mutations(child, r => field.GetValue(get(r)), (r, v) => field.SetValue(get(r), v), path + "." + field.Name)) yield return mutation;
        }
    }

    [Fact]
    public void ChangedValidPayloadGetsNewWitnessWithoutChangingItsPeers()
    {
        var source = Payload(); Assert.True(source.VerifyProof()); var peer = Copy(source); var original = Witness(source);
        peer.Summary.Request = "authorized replacement"; peer.ProofHash = peer.Checksum();
        Assert.True(peer.VerifyProof()); Assert.NotSame(original, Witness(peer));
        Assert.True(source.VerifyProof()); Assert.Same(original, Witness(source));
        peer.Summary.ArchivedDeltas = [new("transient", "coins", 7)]; var accepted = Witness(peer);
        Assert.True(peer.VerifyProof()); Assert.Same(accepted, Witness(peer));
    }

    [Fact]
    public void UnchangedProofDoesNotBypassContextOrStructuralValidation()
    {
        var data = Valid(); data.Validate(); var witness = Witness(data.ArchivedTransactions[0]); Assert.NotNull(witness);
        foreach (Action<EconomyWorldData> change in new Action<EconomyWorldData>[] {
            d => d.Ledgers.Clear(), d => d.Transactions.Add(EconomyService.Copy(d.ArchivedTransactions[0].Summary)),
            d => d.ArchiveBatches.Clear(), d => d.ArchiveBatches[0].Count = 0 })
        {
            var copy = data.Copy(); Assert.Same(witness, Witness(copy.ArchivedTransactions[0])); change(copy);
            Assert.Throws<InvalidOperationException>(copy.Validate);
        }
        var malformed = data.Copy(); var receipt = malformed.ArchivedTransactions[0];
        receipt.Summary.Reason = "not an allowed compact summary"; receipt.ProofHash = receipt.Checksum();
        Assert.True(receipt.VerifyProof()); Assert.Throws<InvalidOperationException>(malformed.Validate);
    }

    [Fact]
    public void CorruptDeserializedPayloadCannotCarryATrustedWitness()
    {
        var receipt = Payload(); Assert.True(receipt.VerifyProof());
        var cold = JsonSerializer.Deserialize<EconomyArchiveReceipt>(JsonSerializer.Serialize(receipt))!;
        cold.Summary.Actor = "corrupt cold payload";
        Assert.Null(Witness(cold)); Assert.False(cold.VerifyProof()); Assert.Null(Witness(cold));
    }
}