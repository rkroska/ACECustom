using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

using ACE.Common;
using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Any picture on a strongbox, free, for every player (owner 12-12: "Would prefer any image they want, for free"): /storage copy look.
    /// The easy way needs no names or numbers: examine an item, /storage copy look, double-click the strongbox. It is only the picture - what /storage sort puts in
    /// the strongbox still comes from the Storage Pack it was bought with (VaultPageStyle). Kept on the strongbox as
    /// PropertyDataId.VisualOverrideIcon, IconOverlay and IconUnderlay.
    /// </summary>
    public static partial class VaultManager
    {
        /// <summary>What the client draws for a strongbox: underlay, icon, overlay (0 = none).</summary>
        public readonly record struct BoxLook(uint Icon, uint Overlay = 0, uint Underlay = 0)
        {
            public void PutOn(WorldObject wo)
            {
                wo.IconId = Icon;
                wo.IconOverlayId = Overlay != 0 ? Overlay : null;
                wo.IconUnderlayId = Underlay != 0 ? Underlay : null;
            }

            public bool IsOn(WorldObject wo) => wo.IconId == Icon && (wo.IconOverlayId ?? 0) == Overlay && (wo.IconUnderlayId ?? 0) == Underlay;
        }

        /// <summary>The picture a strongbox wears: the one its player picked, else its Storage Pack's.</summary>
        public static BoxLook LookOf(VaultPage page) => LookOf(page.GetProperty(PropertyDataId.VisualOverrideIcon),
            page.GetProperty(PropertyDataId.IconOverlay), page.GetProperty(PropertyDataId.IconUnderlay), page.GetProperty(PropertyInt.VaultPageStyle));

        public static BoxLook LookOf(PageRow p) => LookOf(p.Icon, p.Overlay, p.Underlay, p.Style);

        private static BoxLook LookOf(uint? icon, uint? overlay, uint? underlay, int? style) =>
            icon is uint own && own != 0 ? new BoxLook(own, overlay ?? 0, underlay ?? 0) : new BoxLook(StyleOf(style).Icon);

        private static void SetLook(VaultPage page, BoxLook? look)
        {
            SetOrRemove(PropertyDataId.VisualOverrideIcon, look?.Icon ?? 0);
            SetOrRemove(PropertyDataId.IconOverlay, look?.Overlay ?? 0);
            SetOrRemove(PropertyDataId.IconUnderlay, look?.Underlay ?? 0);
            page.IconId = LookOf(page).Icon;

            void SetOrRemove(PropertyDataId property, uint value)
            {
                if (value != 0)
                    page.SetProperty(property, value);
                else
                    page.RemoveProperty(property);
            }
        }

        // ---- icon numbers -----------------------------------------------------------------------------------------------------

        /// <summary>The lowest icon number in the client's files (0x06000F5A): a smaller number is never meant as an icon.</summary>
        private const uint FirstIcon = 0xF5A;

        /// <summary>An icon number as a player may have it: 0x0600218D, 0600218D, 0x218D, or 8589 (what /ub propertydump prints).
        /// Only how it is written - IsIcon says whether there is such a picture.</summary>
        private static bool TryIconNumber(string text, out uint icon)
        {
            icon = 0;
            var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text.Substring(2)
                : text.Length == 8 && text.StartsWith("06") ? text
                : text.Length >= 4 && text.Any(char.IsDigit) && text.Any(char.IsLetter) ? text : null;
            if (!(hex != null ? uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out icon)
                : uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out icon)) || icon < FirstIcon)
                return false;
            if (icon <= 0xFFFFFF)
                icon |= 0x06000000;
            return true;
        }

        private const int IconBytes = 32 * 32 * 4 + 64;

        /// <summary>A picture of icon size that the client has: one it does not have, or a wall texture, never reaches a client.</summary>
        private static bool IsIcon(uint id)
        {
            // by its size first: a texture once read stays in memory, and all of them are 600 MB (review 12-13)
            if (id >> 24 != 0x06 || !DatManager.PortalDat.AllFiles.TryGetValue(id, out var file) || file.FileSize > IconBytes)
                return false;
            var image = DatManager.PortalDat.ReadFromDat<Texture>(id);
            return image.Width is >= 24 and <= 32 && image.Height is >= 24 and <= 32;
        }

        /// <summary>The item the player examined last, found where examining finds it (packs, worn, the storage slot, open strongbox or chest, ground, shop).</summary>
        public static WorldObject LastExamined(Player player) =>
            player.LastExaminedItem is uint guid
                ? SlotObject(player, guid) ?? player.FindObject(guid, Player.SearchLocations.Everywhere, out _, out _, out _)
                : null;

        // ---- the double-click that picks the strongbox ------------------------------------------------------------------------

        /// <summary>A picture waiting for its strongbox (StorageSlot.Look).</summary>
        internal sealed record PendingLook(BoxLook Look, string What, double Until);

        private const int LookWaitSeconds = 60;

        /// <summary>The next strongbox the player double-clicks gets the picture instead of opening (owner 12-12: picking it by name was
        /// hard to understand). An open one closes first: its window's close button sends the same Use as a double-click on it.</summary>
        private static void WaitForBox(Player player, BoxLook look, string what)
        {
            var slot = player.StorageSlot;
            if (slot == null)   // no list of strongboxes to double-click
            {
                Say(player, "Name the strongbox too: /storage copy look <box> item  (box = its number, p<n> for a Personal one, or its name)");
                return;
            }
            Volatile.Write(ref slot.Look, new PendingLook(look, what, Time.GetUnixTime() + LookWaitSeconds));
            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
            {
                if (!Gone(player) && player.OpenStrongbox is VaultPage open)
                    ClosePage(open, player);
            }));
            Say(player, $"Now click Storage beside your inventory and double-click the strongbox that gets {what} (within a minute).");
        }

        /// <summary>The waiting picture, once; null when there is none or it waited too long.</summary>
        private static PendingLook TakeLook(Player player) =>
            player.StorageSlot is StorageSlot slot && Interlocked.Exchange(ref slot.Look, null) is PendingLook look && Time.GetUnixTime() <= look.Until ? look : null;

        /// <summary>The picture of the item the player examined last, or null - the player was told why.</summary>
        private static BoxLook? ExaminedLook(Player player, out string what)
        {
            what = null;
            var item = LastExamined(player);
            if (item == null)
            {
                Say(player, "Examine the item whose picture you want first (right-click it), then type /storage copy look. /storage copy look help has the other ways.");
                return null;
            }
            if (!IsIcon(item.IconId))
            {
                Say(player, $"{item.Name} has no picture a strongbox can wear.");
                return null;
            }
            what = $"the picture of {item.Name}";
            return new BoxLook(item.IconId, Layer(item.IconOverlayId), Layer(item.IconUnderlayId));

            static uint Layer(uint? id) => id is uint i && IsIcon(i) ? i : 0;
        }

        // ---- /storage copy look ----------------------------------------------------------------------------------------------------

        /// <summary>/storage copy look: the picture of the item examined last, for the strongbox double-clicked next. /storage copy look [box] [item |
        /// icon [overlay] [underlay] | pack look | reset]: the box is a number, b[n], or its name - in quotes, or everything before the look.</summary>
        public static void Look(Player player, string arg)
        {
            arg = (arg ?? "").Trim();
            if (arg.Equals("packs", StringComparison.OrdinalIgnoreCase))
            {
                ListLooks(player);
                return;
            }
            if (arg.Length == 0 || arg.Equals("item", StringComparison.OrdinalIgnoreCase))
            {
                if (ExaminedLook(player, out var picture) is BoxLook examined)
                    WaitForBox(player, examined, picture);
                return;
            }
            List<string> words;
            var quoted = arg.StartsWith("\"") && arg.IndexOf('"', 1) > 0;
            if (quoted)
            {
                var (name, after) = SplitBoxArg(arg);
                words = after.Split(' ', StringSplitOptions.RemoveEmptyEntries).Prepend(name).ToList();
            }
            else
                words = arg.Replace("\"", "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (words.Count < 2)
            {
                Say(player, "Any picture for a strongbox, free: examine an item, type /storage copy look, then double-click the strongbox that gets it.");
                Say(player, "/storage copy look <box> item does it without the double-click (box = its number, p<n> for a Personal one, or its name).");
                Say(player, "/storage copy look <box> <icon> [overlay] [underlay] takes icon numbers; /iteminfo shows those of the item you examined last.");
                Say(player, "/storage copy look <box> <pack> takes a Storage Pack's picture by name (/storage copy look packs lists them); /storage copy look <box> reset brings its own back.");
                return;
            }

            var last = words[^1].ToLowerInvariant();
            if (last == "item")
            {
                if (ExaminedLook(player, out var picture) is BoxLook examined)
                    Apply(1, examined, picture);
                return;
            }
            if (last == "reset")
            {
                Apply(1, null, "its own picture again");
                return;
            }

            // icon numbers: up to three at the end - icon, overlay, underlay ("none" leaves one out)
            var numbers = new List<uint>();
            for (var i = words.Count - 1; i >= 1 && numbers.Count < 3; i--)
            {
                if (TryIconNumber(words[i], out var id))
                    numbers.Insert(0, id);
                else if (words[i].Equals("none", StringComparison.OrdinalIgnoreCase))
                    numbers.Insert(0, 0);
                else
                    break;
            }
            if (numbers.Count > 0)
            {
                if (numbers[0] == 0)
                {
                    Say(player, "The first number is the icon itself - only the overlay and the underlay can be none.");
                    return;
                }
                foreach (var id in numbers.Where(n => n != 0))
                    if (!IsIcon(id))
                    {
                        Say(player, $"0x{id:X8} is not an icon. /iteminfo shows the numbers of the item you examined last.");
                        return;
                    }
                Apply(numbers.Count, new BoxLook(numbers[0], numbers.Count > 1 ? numbers[1] : 0, numbers.Count > 2 ? numbers[2] : 0), $"icon 0x{numbers[0]:X8}");
                return;
            }

            // a Storage Pack's picture: redpack, or Red Pack
            for (var n = Math.Min(6, words.Count - 1); n >= 1; n--)
            {
                var style = FindStyle(string.Join(" ", words.TakeLast(n))) ?? FindStyle(string.Concat(words.TakeLast(n)));
                if (style == null)
                    continue;
                Apply(n, new BoxLook(style.Icon), $"the {style.Name} picture");
                return;
            }
            Say(player, $"There is no picture called '{words[^1]}'. Examine an item and type /storage copy look, or see /storage copy look help.");

            void Apply(int lookWords, BoxLook? look, string what)
            {
                if (quoted && words.Count != lookWords + 1)
                {
                    Say(player, "Usage: /storage copy look <box> item  (or an icon number, a pack's name, or reset)");
                    return;
                }
                WithBox(player, string.Join(" ", words.SkipLast(lookWords)), (kind, number) => ChangeLook(player, kind, number,
                    page => SetLook(page, look),
                    page => $"{PageName(page)} now has {what}."));
            }
        }

        /// <summary>The names of the Storage Packs' pictures, a line per group - one line of all of them is too long for chat.</summary>
        private static void ListLooks(Player player)
        {
            foreach (var group in Styles.GroupBy(s => s.Group))
                Say(player, $"{group.Key}: " + string.Join(", ", group.Select(s => s.Key)) + ".");
        }
    }
}
