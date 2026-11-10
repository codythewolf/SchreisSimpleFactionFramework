using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed partial class ParcelBoundaryService
{
    private sealed record SubdivisionQuote(string Token, string SourceId, string Source, string CreatedId, string Name, string[] Subplots, DateTimeOffset Expires);
    private readonly Dictionary<string, SubdivisionQuote> subdivisions = new();
    private void ForgetSubdivisions(string parcelId)
    {
        foreach (var key in subdivisions.Where(s => s.Value.SourceId == parcelId).Select(s => s.Key).ToArray()) subdivisions.Remove(key);
    }
    public FactionOperationResult Subdivide(Caller caller, string[] p)
    {
        try
        {
            string actor = caller.Player?.PlayerUID ?? "server";
            if (p.Length == 2 && p[0] == "confirm")
            {
                if (!subdivisions.TryGetValue(actor, out var quote)) throw new InvalidOperationException("Request a subdivision preview first.");
                subdivisions.Remove(actor);
                if (quote.Token != p[1] || quote.Expires <= now()) throw new InvalidOperationException("Subdivision preview missing or expired.");
                var result = parcels.Subdivide(caller, quote.SourceId, quote.Source, quote.Name, quote.Subplots, quote.CreatedId, quote.Token);
                if (result.Succeeded) ForgetSubdivisions(quote.SourceId);
                return result;
            }
            if (p.Length != 3) throw new InvalidOperationException("Use /parcel subdivide <parcel> <newParcelName> <subplotId[,subplotId...]>, then /parcel subdivide confirm <token>. Quote names containing spaces.");
            string name = ParcelWorldData.ValidateName(p[1]); string[] ids = p[2].Split(',', StringSplitOptions.TrimEntries);
            var partition = parcels.ValidateSubdivision(caller, p[0], name, ids); var source = partition.Source;
            string token = Guid.NewGuid().ToString("N"), createdId = Guid.NewGuid().ToString("N");
            subdivisions[actor] = new(token, source.Id, ParcelService.Fingerprint(source), createdId, name, ids, now().AddSeconds(60));
            return FactionOperationResult.Success($"Subdivision preview: '{source.Name}' (ID={source.Id}) | Owner: {parcels.OwnerDescription(source)} | Dimension: {source.DimensionId}\n"
                + $"Original: {source.Area} square blocks | Remaining: {partition.Remaining.Sum(s => s.Area)} square blocks, {partition.Remaining.Count} subplot(s)\n"
                + $"New parcel: '{name}' (ID={createdId}) | {partition.Moved.Sum(s => s.Area)} square blocks, {partition.Moved.Count} subplot(s)\nMoved whole subplots (coordinates relative to world spawn):\n"
                + string.Join("\n", partition.Moved.Select(s => $"{s.Id}: {Bounds(s, source.DimensionId)} - {s.Area} square blocks"))
                + "\nBoth parcels keep the same owner and independent copies of applied rules. Subplot IDs are retained. Existing sale offers are cleared; no fee or refund."
                + "\nConfirm within 60 seconds:\n/parcel subdivide confirm " + token);
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Subdivision rejected: " + ex.Message) : FactionOperationResult.Error("Subdivision rejected: " + ex.Message); }
    }
}
