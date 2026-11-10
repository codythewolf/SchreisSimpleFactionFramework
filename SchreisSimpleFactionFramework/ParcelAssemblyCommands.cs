using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed partial class ParcelBoundaryService
{
    private sealed record AssemblyQuote(string Token, string[] ParcelIds, string[] Snapshots, DateTimeOffset Expires);
    private readonly Dictionary<string, AssemblyQuote> assemblies = new();
    private void ForgetBoundarySelections(string parcelId)
    {
        ForgetSubdivisions(parcelId);
        foreach (var key in assemblies.Where(s => s.Value.ParcelIds.Contains(parcelId)).Select(s => s.Key).ToArray()) assemblies.Remove(key);
        foreach (var key in selections.Where(s => s.Value.ParcelId == parcelId).Select(s => s.Key).ToArray()) selections.Remove(key);
        foreach (var key in releases.Where(s => s.Value.ParcelId == parcelId).Select(s => s.Key).ToArray()) releases.Remove(key);
        foreach (var key in wholeReleases.Where(s => s.Value.ParcelId == parcelId).Select(s => s.Key).ToArray()) wholeReleases.Remove(key);
    }
    public FactionOperationResult Assemble(Caller caller, string[] p)
    {
        try
        {
            string actor = caller.Player?.PlayerUID ?? "server";
            if (p.Length == 2 && p[0] == "confirm")
            {
                if (!assemblies.TryGetValue(actor, out var quote)) throw new InvalidOperationException("Request an assembly preview first.");
                assemblies.Remove(actor);
                if (quote.Token != p[1] || quote.Expires <= now()) throw new InvalidOperationException("Assembly preview missing or expired.");
                var result = parcels.Assemble(caller, quote.ParcelIds[0], quote.ParcelIds.Skip(1).ToArray(), quote.Snapshots, quote.Token);
                if (result.Succeeded) foreach (var id in quote.ParcelIds) ForgetBoundarySelections(id);
                return result;
            }
            if (p.Length < 2) throw new InvalidOperationException("Use /parcel assemble <survivor> <absorbedParcel> [additionalParcels...], then /parcel assemble confirm <token>. Quote names containing spaces.");
            var records = parcels.ValidateAssembly(caller, p[0], p.Skip(1).ToArray()); var survivor = records[0];
            string token = Guid.NewGuid().ToString("N");
            assemblies[actor] = new(token, records.Select(r => r.Id).ToArray(), records.Select(ParcelService.Fingerprint).ToArray(), now().AddSeconds(60));
            string Describe(ParcelRecord record) => $"'{record.Name}' (ID={record.Id}) | {record.Area} square blocks | {record.Subplots.Count} subplot(s)\n"
                + string.Join("\n", record.Subplots.Select(s => $"{s.Id}: {Bounds(s, record.DimensionId)} - {s.Area} square blocks"));
            return FactionOperationResult.Success($"Assembly preview | Owner: {parcels.OwnerDescription(survivor)} | Dimension: {survivor.DimensionId}\nSurviving parcel: {Describe(survivor)}\n"
                + "Rules retained across ALL assembled land:\n" + ParcelPolicies.Describe(survivor.PrivilegeRules)
                + $"\nRetained last-applied policy ID: {survivor.LastAppliedPolicyId ?? "none"}\n"
                + string.Join("\n", records.Skip(1).Select(r => "Absorbed parcel: " + Describe(r) + "\nRules being REPLACED by the survivor's rules:\n" + ParcelPolicies.Describe(r.PrivilegeRules)))
                + $"\nResult: {records.Sum(r => r.Area)} square blocks | {records.Sum(r => r.Subplots.Count)} subplots. Coordinates relative to world spawn."
                + "\nAbsorbed records are deleted. This becomes ONE parcel, with the survivor's identity and rights; no parcel hierarchy remains. Sale offers are cleared. Payment evidence is retained. No fee or refund."
                + "\nConfirm within 60 seconds:\n/parcel assemble confirm " + token);
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Assembly rejected: " + ex.Message) : FactionOperationResult.Error("Assembly rejected: " + ex.Message); }
    }
}
