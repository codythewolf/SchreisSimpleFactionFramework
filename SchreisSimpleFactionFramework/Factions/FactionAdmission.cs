using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<FactionAdmissionMode>))]
[Newtonsoft.Json.JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
public enum FactionAdmissionMode { InvitationOnly, Open, Application }

public sealed class FactionAdmissionPolicy
{
    public FactionAdmissionMode Mode { get; set; } = FactionAdmissionMode.InvitationOnly;
    public int ApplicationLifetimeMinutes { get; set; } = 7 * 24 * 60;
    public int KickBlockMinutes { get; set; } = 24 * 60;
    public FactionAdmissionPolicy Copy() => (FactionAdmissionPolicy)MemberwiseClone();
    public void Validate()
    {
        if (!Enum.IsDefined(Mode) || ApplicationLifetimeMinutes is < 1 or > 5256000 || KickBlockMinutes is < 0 or > 5256000)
            throw new InvalidOperationException("Admission lifetime must be 1–5256000 minutes; kick restriction 0–5256000 minutes.");
    }
}

public sealed class FactionApplication
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string PlayerUid { get; set; } = "";
    public long SubmittedAtUnixSeconds { get; set; }
    public long ExpiresAtUnixSeconds { get; set; }
    public string State { get; set; } = "pending";
    public long? ResolvedAtUnixSeconds { get; set; }
    public string? ResolvedByUid { get; set; }
    public string? Reason { get; set; }
    public bool Pending(long now) => State == "pending" && ExpiresAtUnixSeconds > now;
    public string Status(long now) => State == "pending" && ExpiresAtUnixSeconds <= now ? "expired" : State;
    public FactionApplication Copy() => (FactionApplication)MemberwiseClone();
    internal void Resolve(string state, string actor, string reason, long now)
    { State = state; ResolvedAtUnixSeconds = now; ResolvedByUid = actor; Reason = reason; }
}

public sealed class FactionAdmissionBlock
{
    public string PlayerUid { get; set; } = "";
    public string Kind { get; set; } = "manual";
    public long CreatedAtUnixSeconds { get; set; }
    public long? ExpiresAtUnixSeconds { get; set; }
    public string ActorUid { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool Active(long now) => ExpiresAtUnixSeconds == null || ExpiresAtUnixSeconds > now;
    public FactionAdmissionBlock Copy() => (FactionAdmissionBlock)MemberwiseClone();
}

public sealed record FactionMutinyAdmission(string PlayerUid, string SeparatingFactionId, long GrantedAtUnixSeconds, string Reason);

internal static class FactionAdmissions
{
    internal static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    internal static bool Blocked(FactionRecord faction, string uid, long now)
        => faction.AdmissionBlocks.Any(b => b.PlayerUid == uid && b.Active(now));
    internal static void RequireAllowed(FactionRecord faction, string uid)
    {
        if (Blocked(faction, uid, Now)) throw new InvalidOperationException($"Admission to '{faction.Name}' is blocked for this player. Clear the restriction or wait for its expiry.");
    }
    internal static void AddKickBlock(FactionRecord faction, string uid, string actor, long now)
    {
        if (faction.Admission.KickBlockMinutes == 0) return;
        long expiry = checked(now + faction.Admission.KickBlockMinutes * 60L);
        var existing = faction.AdmissionBlocks.SingleOrDefault(b => b.PlayerUid == uid && b.Kind == "kick");
        if (existing != null) expiry = Math.Max(expiry, existing.ExpiresAtUnixSeconds!.Value);
        faction.AdmissionBlocks.RemoveAll(b => b.PlayerUid == uid && b.Kind == "kick");
        faction.AdmissionBlocks.Add(new() { PlayerUid = uid, Kind = "kick", ActorUid = actor,
            CreatedAtUnixSeconds = now, ExpiresAtUnixSeconds = expiry, Reason = "Removed by kick" });
    }
    internal static void CompleteApplication(FactionRecord faction, string uid, string actor, long now)
    {
        foreach (var request in faction.Applications.Where(a => a.PlayerUid == uid && a.Pending(now)))
            request.Resolve("accepted", actor, "Direct membership granted", now);
    }
    internal static void Validate(FactionRecord faction)
    {
        if (faction.Admission == null) throw new InvalidOperationException("Missing faction admission policy.");
        faction.Admission.Validate();
        if (faction.Applications == null || faction.AdmissionBlocks == null || faction.MutinyAdmissions == null)
            throw new InvalidOperationException("Missing faction admission records.");
        var players = new HashSet<string>(); var ids = new HashSet<string>();
        foreach (var a in faction.Applications)
        {
            if (a == null || !Guid.TryParseExact(a.Id, "N", out _) || !ids.Add(a.Id) || !Text(a.PlayerUid) || !players.Add(a.PlayerUid)
                || !Time(a.SubmittedAtUnixSeconds) || !Time(a.ExpiresAtUnixSeconds) || a.ExpiresAtUnixSeconds <= a.SubmittedAtUnixSeconds
                || a.State is not ("pending" or "accepted" or "rejected" or "withdrawn" or "cancelled")
                || a.State == "pending" && (a.ResolvedAtUnixSeconds != null || a.ResolvedByUid != null || a.Reason != null)
                || a.State != "pending" && (a.ResolvedAtUnixSeconds is not long resolved || !Time(resolved)
                    || resolved < a.SubmittedAtUnixSeconds || !Text(a.ResolvedByUid) || !Text(a.Reason)))
                throw new InvalidOperationException("Invalid membership application.");
        }
        var blocks = new HashSet<(string, string)>();
        foreach (var b in faction.AdmissionBlocks)
            if (b == null || !Text(b.PlayerUid) || !Text(b.ActorUid) || !Text(b.Reason) || !Time(b.CreatedAtUnixSeconds)
                || b.Kind is not ("manual" or "kick") || !blocks.Add((b.PlayerUid, b.Kind))
                || b.Kind == "manual" && b.ExpiresAtUnixSeconds != null
                || b.Kind == "kick" && (b.ExpiresAtUnixSeconds is not long expiry || !Time(expiry) || expiry <= b.CreatedAtUnixSeconds))
                throw new InvalidOperationException("Invalid admission block.");
        players.Clear();
        foreach (var grant in faction.MutinyAdmissions)
            if (grant == null || !Text(grant.PlayerUid) || !players.Add(grant.PlayerUid) || !Guid.TryParseExact(grant.SeparatingFactionId, "N", out _)
                || !Time(grant.GrantedAtUnixSeconds) || !Text(grant.Reason))
                throw new InvalidOperationException("Invalid Mutiny admission evidence.");
    }
    private static bool Text(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 2000 && !value.Any(char.IsControl);
    private static bool Time(long value) => value > 0 && value <= DateTimeOffset.MaxValue.ToUnixTimeSeconds();
}
