using System.Text.Json;
using System.Text.Json.Nodes;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class EconomyStartupSelectionTests
{
    [Fact]
    public void DevelopmentJournalWithTheSameSchemaNumberIsRejectedEvenWithAValidHash()
    {
        const string world = "release-schema-test";
        var manifest = new JournalManifest(JournalPersistence.Schema, world, 0, 0,
            JournalPersistence.CatalogueHash("{}"), [], [], null);
        byte[] release = JournalPersistence.EncodeManifest(manifest);
        Assert.Equal("ssff-release", JournalPersistence.DecodeManifest(world, release).Format);
        Assert.Equal(1, manifest.Schema);

        var envelope = JsonNode.Parse(release)!.AsObject();
        var payload = envelope["Payload"]!.AsObject();
        payload.Remove("Format");
        envelope["Hash"] = JournalPersistence.Hash(new
        {
            Schema = 1,
            WorldId = world,
            Kind = JournalBlockKind.Manifest,
            FirstSequence = 0L,
            LastSequence = 0L,
            Payload = JsonSerializer.SerializeToElement(payload)
        });
        var error = Assert.Throws<InvalidDataException>(() =>
            JournalPersistence.DecodeManifest(world, JsonSerializer.SerializeToUtf8Bytes(envelope)));
        Assert.Contains("Closed-development saves are not supported", error.Message);
    }

    [Theory]
    [InlineData(null, false, false, false, true)]
    [InlineData("legacy", false, false, false, false)]
    [InlineData("journal", false, false, false, true)]
    [InlineData(null, false, false, true, false)]
    [InlineData("legacy", false, false, true, false)]
    [InlineData(null, true, true, true, true)]
    [InlineData("journal", true, true, true, true)]
    public void StartupKeepsTheSavedBackendAndSupportsFreshWorldOverrides(string? setting,
        bool root, bool journalEvidence, bool legacyEvidence, bool journal)
    {
        var expected = journal ? EconomyBackend.Journal : EconomyBackend.Legacy;
        Assert.Equal(expected, EconomyStartupSelection.Select(setting, root, journalEvidence, legacyEvidence));
    }

    [Theory]
    [InlineData("legacy", true, true, true, "uses the economy journal")]
    [InlineData("journal", false, false, true, "prior legacy data")]
    [InlineData(null, false, true, true, "saved root is missing")]
    [InlineData("legacy", false, true, true, "saved root is missing")]
    [InlineData("journal", false, true, false, "saved root is missing")]
    public void StartupRefusesConflictingOverridesAndMissingRoots(string? setting,
        bool root, bool journalEvidence, bool legacyEvidence, string message)
    {
        var error = Assert.Throws<RecoveryRequiredException>(() => EconomyStartupSelection.Select(setting, root, journalEvidence, legacyEvidence));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void StartupRefusesAnUnknownOverride()
        => Assert.Contains("Unknown economy backend", Assert.Throws<InvalidOperationException>(
            () => EconomyStartupSelection.Select("unknown", false, false, false)).Message);
}
