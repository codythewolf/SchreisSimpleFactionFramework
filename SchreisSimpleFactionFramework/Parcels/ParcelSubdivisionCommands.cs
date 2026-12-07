using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed partial class ParcelBoundaryService
{
    private sealed record SubdivisionQuote(string Token, string SourceId, string Source, string CreatedId, string Name, string[] Subplots, DateTimeOffset Expires);
    private readonly PreviewStore<SubdivisionQuote> subdivisions = new(q => q.Expires, q => q.Token);
    private const string SubdivisionPreviewCommand = "/parcel subdivide <parcel> <newParcelName> <subplotAliasOrId[,subplotAliasOrId...]>";
    private void ForgetSubdivisions(string parcelId)
    {
        subdivisions.RemoveWhere(s => s.SourceId == parcelId);
    }
    public FactionOperationResult Subdivide(Caller caller, string[] p)
    {
        try
        {
            string actor = caller.Player?.PlayerUID ?? "server";
            if (p.Length is 1 or 2 && p[0] == "confirm")
            {
                if (!subdivisions.TryGetValue(actor, out var quote))
                    throw new InvalidOperationException($"Request a subdivision preview first with {SubdivisionPreviewCommand}.");
                subdivisions.Remove(actor);
                if (!PreviewConfirmation.Matches(quote.Token, p.Length == 2 ? p[1] : quote.Token, quote.Expires, now()))
                    throw new InvalidOperationException($"Subdivision preview missing or expired. Run {SubdivisionPreviewCommand} again.");
                var result = parcels.Subdivide(caller, quote.SourceId, quote.Source, quote.Name, quote.Subplots, quote.CreatedId, quote.Token);
                if (result.Succeeded) ForgetSubdivisions(quote.SourceId);
                return result;
            }
            if (p.Length != 3) throw new InvalidOperationException($"Use {SubdivisionPreviewCommand}, then /parcel subdivide confirm [token]. Quote names containing spaces.");
            string name = ParcelWorldData.ValidateName(p[1]); string[] references = p[2].Split(',', StringSplitOptions.TrimEntries);
            var partition = parcels.ValidateSubdivision(caller, p[0], name, references); var source = partition.Source;
            string token = PreviewConfirmation.NewToken(), createdId = Guid.NewGuid().ToString("N");
            subdivisions[actor] = new(token, source.Id, ParcelService.Fingerprint(source), createdId, name,
                partition.Moved.Select(plot => plot.Id).ToArray(), now().AddSeconds(60));
            return FactionOperationResult.Success($"Subdivision preview: '{source.Name}' (ID={source.Id}) | Owner: {parcels.OwnerDescription(source)} | Dimension: {source.DimensionId}\n"
                + $"Original: {source.Area} square blocks | Remaining: {partition.Remaining.Sum(s => s.Area)} square blocks, {partition.Remaining.Count} subplot(s)\n"
                + $"New parcel: '{name}' (ID={createdId}) | {partition.Moved.Sum(s => s.Area)} square blocks, {partition.Moved.Count} subplot(s)\nMoved whole subplots (coordinates relative to world spawn):\n"
                + string.Join("\n", partition.Moved.Select(s => $"{source.SubplotLabel(s)}: {Bounds(s, source.DimensionId)} - {s.Area} square blocks"))
                + "\nBoth parcels keep the same owner and independent copies of applied rules. Moved subplots retain their IDs and receive aliases in the new parcel. Existing sale offers are cleared; no fee or refund."
                + ParcelBoundarySelection.ConfirmationPrompt("subdivide", token));
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Subdivision rejected: " + ex.Message) : FactionOperationResult.Error("Subdivision rejected: " + ex.Message); }
    }
}
