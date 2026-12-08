using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ACE.Server.Managers.TieredDungeons
{
    /// <summary>
    /// The Tiered Colosseum settings the web portal can change, with the checks a typed value must pass. The values
    /// themselves stay ordinary ServerConfig properties, so /modify commands and the portal always agree.
    /// </summary>
    public static class TieredDungeonSettings
    {
        public enum Kind { Bool, Long, Double, Tiers, PayTable, Percents }

        public sealed record Field(string Key, string Label, Kind Kind, double Min = 0, double Max = 0);

        /// <summary>Rooms in a Colosseum run, for checking the pay table.</summary>
        private const int MaxRoom = 18;

        public static readonly IReadOnlyList<Field> Fields = new List<Field>
        {
            new("tiered_dungeons_enabled", "Colosseum open", Kind.Bool),
            new("tiered_dungeon_tiers", "Open tiers", Kind.Tiers),
            new("tiered_dungeon_damage_mult", "Monster damage multiplier", Kind.Double, 0.1, 10),
            new("tiered_dungeon_room_damage_ramp", "Damage ramp to the last room", Kind.Double, 0.1, 10),
            new("tiered_dungeon_room_health_ramp", "Health ramp to the last room", Kind.Double, 0.1, 10),
            new("tiered_dungeon_min_room_tag_share", "Share of kills needed for room credit", Kind.Double, 0, 1),
            new("tiered_dungeon_reward_wcid", "Reward item (wcid, 0 = Prestige Coins)", Kind.Long, 0, uint.MaxValue),
            new("tiered_dungeon_pay_table", "Reward count by furthest room", Kind.PayTable),
            new("tiered_dungeon_pay_percents", "Percent paid by tiers above the copy", Kind.Percents),
            new("tiered_dungeon_reward_charges", "Reward charges per account", Kind.Long, 1, 20),
            new("tiered_dungeon_reward_refill_hours", "Hours to regain a charge", Kind.Double, 0.1, 720),
        };

        public static Field Find(string key) => Fields.FirstOrDefault(f => f.Key == key);

        /// <summary>
        /// Reads what an admin typed. On success <paramref name="value"/> is a bool, long, double or string to store;
        /// on failure <paramref name="error"/> says what is wrong. Stricter than the readers, which skip bad entries.
        /// </summary>
        public static bool TryParse(Field field, string raw, out object value, out string error)
        {
            value = null;
            error = null;
            var text = (raw ?? "").Trim();

            switch (field.Kind)
            {
                case Kind.Bool:
                    if (bool.TryParse(text, out var flag))
                        value = flag;
                    else
                        error = "must be true or false";
                    break;

                case Kind.Long:
                    if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) && whole >= field.Min && whole <= field.Max)
                        value = whole;
                    else
                        error = $"must be a whole number from {Num(field.Min)} to {Num(field.Max)}";
                    break;

                case Kind.Double:
                    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) && number >= field.Min && number <= field.Max)
                        value = number;
                    else
                        error = $"must be a number from {Num(field.Min)} to {Num(field.Max)}";
                    break;

                case Kind.Tiers:
                    if (text.Length == 0 || (Tokens(text).Length > 0 && Tokens(text).All(IsTierToken)))
                        value = text;
                    else
                        error = $"must be tiers {TieredDungeonRegistry.MinTier}-{TieredDungeonRegistry.MaxTier}, like 13 or 11,12 or 11-15 (empty = none)";
                    break;

                case Kind.PayTable:
                    var pairs = Tokens(text).Select(t => t.Split(':', StringSplitOptions.TrimEntries)).ToList();
                    if (pairs.Count > 0
                        && pairs.All(p => p.Length == 2 && InRange(p[0], 1, MaxRoom) && InRange(p[1], 0, 1000))
                        && pairs.Select(p => int.Parse(p[0], CultureInfo.InvariantCulture)).Distinct().Count() == pairs.Count
                        && pairs.Any(p => int.Parse(p[0], CultureInfo.InvariantCulture) >= TieredDungeonRegistry.Colosseum.FirstRoom
                            && int.Parse(p[1], CultureInfo.InvariantCulture) > 0))
                        value = text;
                    else
                        error = $"must be room:count pairs like 9:1,10:1 (rooms 1-{MaxRoom} once each, counts 0-1000, at least one above 0 from room {TieredDungeonRegistry.Colosseum.FirstRoom} up)";
                    break;

                case Kind.Percents:
                    // keep empty entries: the reader drops them, which would shift every later percent down a place
                    var parts = text.Split(',', StringSplitOptions.TrimEntries);
                    if (parts.Length <= TieredDungeonRegistry.MaxTier - TieredDungeonRegistry.MinTier + 1 && parts.All(p => InRange(p, 0, 100))
                        && !InRange(parts[0], 0, 0))
                        value = text;
                    else
                        error = "must be percents 0-100 separated by commas, like 100,0,0, with own tier above 0";
                    break;
            }

            return error == null;
        }

        /// <summary>
        /// Whether a player of the arena's own tier would get anything for at least one room. Each value can pass on its
        /// own while the two together pay nobody: 1 percent of a reward of 1 rounds down to nothing.
        /// </summary>
        public static bool PaysSomeone(string payTable, string percents)
        {
            var tier = TieredDungeonRegistry.MinTier;
            var percent = TieredDungeonRegistry.PayPercent(percents, tier, tier, tier);
            var dungeon = TieredDungeonRegistry.Colosseum;
            return Enumerable.Range(dungeon.FirstRoom, dungeon.RoomCount - dungeon.FirstRoom + 1)
                .Any(room => TieredDungeonRegistry.ScaleCoins(TieredDungeonRegistry.CoinsForRoom(payTable, room), percent) > 0);
        }

        private static string Num(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);

        private static string[] Tokens(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        private static bool InRange(string text, int min, int max)
            => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max;

        private static bool IsTierToken(string token)
        {
            var ends = token.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || !ends.All(e => InRange(e, TieredDungeonRegistry.MinTier, TieredDungeonRegistry.MaxTier)))
                return false;
            return ends.Length == 1 || int.Parse(ends[0], CultureInfo.InvariantCulture) <= int.Parse(ends[1], CultureInfo.InvariantCulture);
        }
    }
}
