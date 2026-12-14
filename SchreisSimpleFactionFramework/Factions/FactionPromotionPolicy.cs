using System;
using System.Collections.Generic;
using System.Globalization;

namespace FactionFramework
{
    public sealed class FactionPromotionPolicy
    {
        public bool Enabled { get; set; }
        public int MembershipMinutes { get; set; }
        public int ServerMinutes { get; set; }
        public List<FactionItemRequirement> Items { get; set; } = new();
        public FactionPromotionPolicy Copy() => new() { Enabled = Enabled, MembershipMinutes = MembershipMinutes,
            ServerMinutes = ServerMinutes, Items = Items.ConvertAll(i => new FactionItemRequirement
                { ItemCode = i.ItemCode, Quantity = i.Quantity, Consume = i.Consume }) };
    }

    public static class FactionPromotionRules
    {
        private static readonly string[] FirstJoinFormats = ["d.M.yyyy H:mm:ss", "dd.MM.yyyy HH:mm:ss"];
        public const int MaximumMinutes = 5256000; // Ten years; elapsed UTC time, not play time.
        public static bool TryFirstJoin(string? value, out long seconds)
        {
            seconds = 0;
            var style = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
            if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, style, out var parsed)
                && !DateTimeOffset.TryParseExact(value, FirstJoinFormats,
                    CultureInfo.InvariantCulture, style, out parsed)) return false;
            seconds = parsed.ToUnixTimeSeconds();
            // The engine's UTC first-join string stores only minutes. Use the end
            // of that minute so a new player never qualifies up to 59 seconds early.
            if (DateTimeOffset.TryParseExact(value, "yyyy-MM-dd h:mm tt", CultureInfo.InvariantCulture, style, out var minute))
            {
                if (minute > DateTimeOffset.MaxValue.AddMinutes(-1)) return false;
                seconds = minute.AddMinutes(1).ToUnixTimeSeconds();
            }
            return seconds > 0;
        }
        public static bool HasElapsed(long since, int minutes, long now) => since > 0 && since <= now && now - since >= minutes * 60L;
    }
}
