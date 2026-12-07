using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed partial class ParcelBoundaryService
{
    private sealed record AssemblyQuote(string Token, string[] ParcelIds, string[] Snapshots, DateTimeOffset Expires);
    private readonly PreviewStore<AssemblyQuote> assemblies = new(q => q.Expires, q => q.Token);
    private const string AssemblyPreviewCommand = "/parcel assemble <survivor> <absorbedParcel> [additionalParcels...]";
    private void ForgetBoundarySelections(string parcelId)
    {
        ForgetSubdivisions(parcelId);
        assemblies.RemoveWhere(s => s.ParcelIds.Contains(parcelId));
        foreach (var key in selections.Where(s => s.Value.ParcelId == parcelId).Select(s => s.Key).ToArray()) selections.Remove(key);
        releases.RemoveWhere(s => s.ParcelId == parcelId);
        wholeReleases.RemoveWhere(s => s.ParcelId == parcelId);
    }
    public FactionOperationResult Assemble(Caller caller, string[] p)
    {
        try
        {
            string actor = caller.Player?.PlayerUID ?? "server";
            if (p.Length is 1 or 2 && p[0] == "confirm")
            {
                if (!assemblies.TryGetValue(actor, out var quote))
                    throw new InvalidOperationException($"Request an assembly preview first with {AssemblyPreviewCommand}.");
                assemblies.Remove(actor);
                if (!PreviewConfirmation.Matches(quote.Token, p.Length == 2 ? p[1] : quote.Token, quote.Expires, now()))
                    throw new InvalidOperationException($"Assembly preview missing or expired. Run {AssemblyPreviewCommand} again.");
                var result = parcels.Assemble(caller, quote.ParcelIds[0], quote.ParcelIds.Skip(1).ToArray(), quote.Snapshots, quote.Token);
                if (result.Succeeded) foreach (var id in quote.ParcelIds) ForgetBoundarySelections(id);
                return result;
            }
            if (p.Length < 2) throw new InvalidOperationException($"Use {AssemblyPreviewCommand}, then /parcel assemble confirm [token]. Quote names containing spaces.");
            var records = parcels.ValidateAssembly(caller, p[0], p.Skip(1).ToArray()); var survivor = records[0];
            string token = PreviewConfirmation.NewToken();
            assemblies[actor] = new(token, records.Select(r => r.Id).ToArray(), records.Select(ParcelService.Fingerprint).ToArray(), now().AddSeconds(60));
            string Describe(ParcelRecord record) => $"'{record.Name}' (ID={record.Id}) | {record.Area} square blocks | {record.Subplots.Count} subplot(s)\n"
                + string.Join("\n", record.Subplots.Select(s => $"{record.SubplotLabel(s)}: {Bounds(s, record.DimensionId)} - {s.Area} square blocks"));
            return FactionOperationResult.Success($"Assembly preview | Owner: {parcels.OwnerDescription(survivor)} | Dimension: {survivor.DimensionId}\nSurviving parcel: {Describe(survivor)}\n"
                + "Rules retained across ALL assembled land:\n" + ParcelPolicies.Describe(survivor.PrivilegeRules, api)
                + $"\nRetained last-applied policy ID: {survivor.LastAppliedPolicyId ?? "none"}\n"
                + string.Join("\n", records.Skip(1).Select(r => "Absorbed parcel: " + Describe(r) + "\nRules being REPLACED by the survivor's rules:\n" + ParcelPolicies.Describe(r.PrivilegeRules, api)))
                + $"\nResult: {records.Sum(r => r.Area)} square blocks | {records.Sum(r => r.Subplots.Count)} subplots. Coordinates relative to world spawn."
                + "\nAbsorbed records are deleted. This becomes ONE parcel, with the survivor's identity and rights. Incoming subplots receive new aliases in the survivor. Sale offers are cleared. Payment evidence is retained. No fee or refund."
                + ParcelBoundarySelection.ConfirmationPrompt("assemble", token));
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Assembly rejected: " + ex.Message) : FactionOperationResult.Error("Assembly rejected: " + ex.Message); }
    }
}
