using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ACE.Database;
using ACE.Entity.Enum;
using ACE.Server.Managers;
using ACE.Server.Managers.TieredDungeons;
using log4net;
using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Web.Controllers
{
    /// <summary>Tiered Colosseum settings page: read with page access, change with Admin (the level /modify needs).</summary>
    [ApiController]
    [Route("api/tiered-colosseum")]
    public class TieredColosseumController : BaseController
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public class ChangeRequest
        {
            /// <summary>Setting key -> new value as typed.</summary>
            public Dictionary<string, string> Changes { get; set; }
        }

        [HttpGet("settings")]
        public IActionResult GetSettings()
        {
            if (!HasPortalAccess(PortalPages.TieredColosseum))
                return Forbid();

            return Ok(Page(EditorName() != null));
        }

        [HttpPost("settings")]
        public IActionResult SaveSettings([FromBody] ChangeRequest request)
        {
            if (!HasPortalAccess(PortalPages.TieredColosseum))
                return Forbid();
            var editor = EditorName();
            if (editor == null)
                return Forbid();
            if (request?.Changes == null || request.Changes.Count == 0)
                return BadRequest(new { message = "Nothing to change." });

            // check everything first, so one bad value changes nothing
            var parsed = new List<(TieredDungeonSettings.Field field, object value)>();
            foreach (var (key, raw) in request.Changes)
            {
                var field = TieredDungeonSettings.Find(key);
                if (field == null)
                    return BadRequest(new { message = $"{key} is not a Colosseum setting." });
                if (!TieredDungeonSettings.TryParse(field, raw, out var value, out var error))
                    return BadRequest(new { message = $"{field.Label} {error}." });
                parsed.Add((field, value));
            }

            // the pay table and percents only make sense together, so judge what they would be after this save
            string After(string key, string current) => parsed.Where(p => p.field.Key == key).Select(p => (string)p.value).FirstOrDefault() ?? current;
            if (parsed.Any(p => p.field.Kind is TieredDungeonSettings.Kind.PayTable or TieredDungeonSettings.Kind.Percents)
                && !TieredDungeonSettings.PaysSomeone(After("tiered_dungeon_pay_table", ServerConfig.tiered_dungeon_pay_table.Value),
                    After("tiered_dungeon_pay_percents", ServerConfig.tiered_dungeon_pay_percents.Value)))
                return BadRequest(new { message = "With this reward table and these percents nobody would be paid: amounts round down, so raise the own tier percent or the reward counts." });

            foreach (var (field, value) in parsed)
            {
                var before = Text(Current(field.Key).value);
                var saved = value switch
                {
                    bool b => ServerConfig.SetValue(field.Key, b),
                    long l => ServerConfig.SetValue(field.Key, l),
                    double d => ServerConfig.SetValue(field.Key, d),
                    string s => ServerConfig.SetValue(field.Key, s),
                    _ => false,
                };
                if (!saved)
                {
                    log.Error($"[TIERED] portal could not set {field.Key} to \"{Text(value)}\"");
                    return StatusCode(500, new { message = $"{field.Label} could not be saved. Check the server log." });
                }
                PlayerManager.BroadcastToAuditChannel(null, $"[Portal] {editor} changed {field.Key} from \"{before}\" to \"{Text(value)}\"");
            }

            return Ok(Page(true));
        }

        /// <summary>The account name when it is Admin right now (read from the database, not the sign-in token), else null.</summary>
        private string EditorName()
        {
            var id = CurrentAccountId;
            if (id == null)
                return null;
            var account = DatabaseManager.Authentication.GetAccountById(id.Value);
            return account != null && (AccessLevel)account.AccessLevel >= AccessLevel.Admin ? account.AccountName : null;
        }

        private static object Page(bool canEdit)
        {
            var dungeon = TieredDungeonRegistry.Colosseum;
            return new
            {
                canEdit,
                firstRoom = dungeon.FirstRoom,
                lastRoom = dungeon.RoomCount,
                runMinutes = TieredDungeonRuns.RunWindowSeconds / 60,
                minTier = TieredDungeonRegistry.MinTier,
                maxTier = TieredDungeonRegistry.MaxTier,
                settings = TieredDungeonSettings.Fields.Select(Describe).ToList(),
            };
        }

        private static object Describe(TieredDungeonSettings.Field field)
        {
            var (value, defaultValue) = Current(field.Key);
            return new { key = field.Key, value = Text(value), defaultValue = Text(defaultValue) };
        }

        private static string Text(object value) => value switch
        {
            bool b => b ? "true" : "false",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
        };

        private static (object value, object defaultValue) Current(string key) => key switch
        {
            "tiered_dungeons_enabled" => Of(ServerConfig.tiered_dungeons_enabled),
            "tiered_dungeon_tiers" => Of(ServerConfig.tiered_dungeon_tiers),
            "tiered_dungeon_damage_mult" => Of(ServerConfig.tiered_dungeon_damage_mult),
            "tiered_dungeon_room_damage_ramp" => Of(ServerConfig.tiered_dungeon_room_damage_ramp),
            "tiered_dungeon_room_health_ramp" => Of(ServerConfig.tiered_dungeon_room_health_ramp),
            "tiered_dungeon_min_room_tag_share" => Of(ServerConfig.tiered_dungeon_min_room_tag_share),
            "tiered_dungeon_reward_wcid" => Of(ServerConfig.tiered_dungeon_reward_wcid),
            "tiered_dungeon_pay_table" => Of(ServerConfig.tiered_dungeon_pay_table),
            "tiered_dungeon_pay_percents" => Of(ServerConfig.tiered_dungeon_pay_percents),
            "tiered_dungeon_reward_charges" => Of(ServerConfig.tiered_dungeon_reward_charges),
            "tiered_dungeon_reward_refill_hours" => Of(ServerConfig.tiered_dungeon_reward_refill_hours),
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "not a Colosseum setting"),
        };

        private static (object, object) Of<T>(ConfigProperty<T> property) where T : notnull
            => (property.Value, property.Default);
    }
}
