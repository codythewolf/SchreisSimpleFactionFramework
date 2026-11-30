using System.Text.Json;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal static class JournalRequests
{
    // Only stable business input belongs here. Event timestamps/sequences and generated
    // coin selection or adapter outcomes are deliberately not part of retry identity.
    internal static string Fingerprint(JournalRequest request)
    {
        Require(request != null, "Missing request."); Id(request.Id); Id(request.TransactionId); Text(request.Actor); Text(request.Action); Text(request.PayloadJson);
        using var body = JsonDocument.Parse(request.PayloadJson);
        return JournalPersistence.Hash(new { request.TransactionId, request.Actor, request.Action, Body = body.RootElement });
    }

    internal static RequestReceipt Match(JournalRequest request, RequestReceipt receipt)
    {
        Require(receipt != null && request != null, "Missing request/receipt.");
        Require(request.Id == receipt.Id && request.TransactionId == receipt.TransactionId && request.Actor == receipt.Actor
            && Fingerprint(request) == receipt.Fingerprint, "Request ID already belongs to different business input.");
        return receipt;
    }
}
