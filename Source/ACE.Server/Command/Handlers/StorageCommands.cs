using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers;
using ACE.Server.Network;

namespace ACE.Server.Command.Handlers
{
    /// <summary>
    /// Account Vault, player side (owner 2026-10-28): /storage. Players call it Storage - /vault is the Vaulted Dungeons roster.
    /// Players see Strongboxes (250 items each) and Personal Strongboxes (attuned items, one character's own); in code they are
    /// pages (VaultPage). They open from the storage slot beside the inventory (VaultManager.Slot), anywhere. The
    /// plugins read "/storage wire", so all other text here is for people.
    /// </summary>
    public static class StorageCommands
    {
        private const string Usage =
            "Your storage is the last pack beside your inventory: click it to see your strongboxes, then double-click one to open it.\n"
            + "/storage - the Storage plugin's window, if you have it\n"
            + "/storage boxes - how full each strongbox is\n"
            + "/storage list <box> - every item in a strongbox (<box> = its number, p<n> for a Personal one, or its name / the start of it)\n"
            + "/storage find <text> - every stored item whose name has the text\n"
            + "/storage get <name> - take one item back (of several with that name the highest tier, then the lowest strongbox number); part of a name that fits different items lists them\n"
            + "/storage put <item id> - store one item you carry in the strongbox you have open\n"
            + "/storage rename <box> \"new name\" - rename a strongbox; /storage rename <box> clears its name\n"
            + "/storage move <box> <place> - move a strongbox in the list (1 = first); Personal ones stay among themselves\n"
            + "/storage copy look - the strongbox you double-click next takes the picture of the item you examined last; /storage copy look help has the other ways\n"
            + "/storage style [<box> <look>] - admin only: give a strongbox a look and its sort category; players pick a picture with /storage copy look\n"
            + "/storage sort - every item goes to the strongbox whose rule or look fits it (plain chests take the rest); ones you named and gave no rule stay as they are\n"
            + "/storage sort high | low | kind - the same, and from now on the highest tier first, the lowest first, or by damage type and slot\n"
            + "/storage rule <box> <what> - what the sort puts in a strongbox: /storage rule 3 t16 bows, /storage rule 4 acid bows low; /storage rule lists yours and the words\n"
            + "/storage close - close the open strongbox";

        [CommandHandler("storage", AccessLevel.Player, CommandHandlerFlag.RequiresWorld,
            "Your account storage: strongboxes of 250 items, shared by every character on the account (attuned items in a Personal Strongbox of their own).",
            Usage)]
        public static void HandleStorage(Session session, params string[] parameters)
        {
            var player = session?.Player;
            if (player == null)
                return;

            var verb = parameters.Length > 0 ? parameters[0].ToLowerInvariant() : "";
            var arg = parameters.Length > 1 ? string.Join(" ", parameters.Skip(1)) : "";
            // the command parser takes the quotes off "bow stash" (one parameter then): back on where they tell the strongbox from the rest
            string Quoted(int skip = 1) => string.Join(" ", parameters.Skip(skip).Select(p => p.Contains(' ') || p.Contains(',') ? $"\"{p}\"" : p));

            switch (verb)
            {
                case "sort":
                {
                    VaultManager.TierOrder? order = arg.Trim().ToLowerInvariant() switch
                    {
                        "high" => VaultManager.TierOrder.HighFirst,
                        "low" => VaultManager.TierOrder.LowFirst,
                        "kind" => VaultManager.TierOrder.ByKind,
                        _ => null
                    };
                    if (order == null && arg.Trim().Length > 0)
                    {
                        VaultManager.Say(player, "Usage: /storage sort, or /storage sort high | low | kind (highest tier first, lowest first, or by damage type and slot). What goes in which strongbox: /storage rule");
                        return;
                    }
                    VaultManager.Sort(player, order);
                    return;
                }

                case "rule":   // owner 12-13: "a way to put all T16 bows in a certain box"
                case "rules":
                {
                    if (arg.Trim().Length == 0)
                    {
                        VaultManager.ListRules(player);
                        return;
                    }
                    var (box, what) = VaultManager.SplitBoxArg(Quoted());
                    if (what.Length == 0)
                    {
                        VaultManager.Say(player, "Usage: /storage rule <box> <what>, like /storage rule 3 t16 bows  (/storage rule 3 clear takes it away; /storage rule shows yours and the words)");
                        return;
                    }
                    VaultManager.WithBox(player, box, (kind, boxNo) => VaultManager.SetRule(player, kind, boxNo, what));
                    return;
                }

                case "wire":   // the storage plugin's machine channel (11-15, VaultManager.Wire) - not in the usage text
                    VaultManager.Wire(player, arg.StartsWith("sort", StringComparison.OrdinalIgnoreCase) ? Quoted() : arg);
                    return;

                case "copy":   // any picture, free (owner 12-12); "copy look" is clearer than "look" (owner 12-13)
                    if (parameters.Length > 1 && parameters[1].Equals("look", StringComparison.OrdinalIgnoreCase))
                        VaultManager.Look(player, Quoted(2));
                    else
                        VaultManager.Say(player, "Examine an item, type /storage copy look, then double-click the strongbox that gets its picture.");
                    return;

                case "style":
                {
                    // owner 11-14: "What they buy is what they get" - a look comes with the Storage Pack; changing it is a GM tool
                    if (session.AccessLevel < AccessLevel.Admin)
                    {
                        VaultManager.Say(player, "What /storage sort puts in a strongbox comes from its Storage Pack. Its picture is yours to pick: /storage copy look");
                        return;
                    }
                    // owner 11-14: players pick how each strongbox looks, so they can tell which holds what. The look is the LAST word,
                    // the strongbox everything before it (a number, p<n>, or its name: /storage style bow stash quiver)
                    var text = arg.Trim();
                    var cut = text.LastIndexOf(' ');
                    if (cut < 0)
                    {
                        VaultManager.ListStyles(player);
                        return;
                    }
                    var look = text.Substring(cut + 1);
                    VaultManager.WithBox(player, text.Substring(0, cut), (kind, boxNo) => VaultManager.StylePage(player, kind, boxNo, look));
                    return;
                }

                case "":
                    VaultManager.OpenStorage(player);   // the Storage plugin's window, else where to click
                    return;

                case "rename":   // owner 12-13
                case "name":     // the storage plugins send this one
                    if (parameters.Length < 2)
                    {
                        VaultManager.Say(player, "Usage: /storage rename <box> \"new name\"  (box = its name, its number, or p<n> for a Personal one; no new name clears it)");
                        return;
                    }
                    VaultManager.Rename(player, parameters.Skip(1).ToList());
                    return;

                case "move":
                {
                    // the place is the LAST word, the strongbox everything before it
                    var text = arg.Trim();
                    var cut = text.LastIndexOf(' ');
                    if (cut < 0 || !int.TryParse(text.Substring(cut + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var place) || place < 1)
                    {
                        VaultManager.Say(player, "Usage: /storage move <box> <place>  (box = its number, p<n> for a Personal one, or its name; place 1 = first)");
                        return;
                    }
                    VaultManager.WithBox(player, text.Substring(0, cut), (kind, boxNo) => VaultManager.MoveBox(player, kind, boxNo, place));
                    return;
                }

                case "close":
                    VaultManager.CloseFor(player);
                    return;

                case "boxes":
                    VaultManager.Query(player, (pages, items) =>
                    {
                        if (pages.Count == 0)
                        {
                            player.SendMessage("[Storage] You have no strongboxes yet - your first one is in the storage pack beside your inventory.");
                            return;
                        }
                        var inBox = items.GroupBy(i => i.Page.Id).ToDictionary(g => g.Key, g => g.Count());
                        foreach (var p in pages)
                            player.SendMessage($"[Storage] {(p.Attuned ? "Personal Strongbox" : "Strongbox")} {p.Number}: {inBox.GetValueOrDefault(p.Id)} of {ACE.Server.WorldObjects.VaultPage.PageItems}{(string.IsNullOrEmpty(p.Label) ? "" : " - " + p.Label)}{(string.IsNullOrEmpty(p.Rule) ? "" : $" (takes: {p.Rule})")}");
                        player.SendMessage($"[Storage] {items.Count(i => !i.Page.Attuned)} items in {pages.Count(p => !p.Attuned)} strongbox(es), "
                            + $"{items.Count(i => i.Page.Attuned)} in Personal Strongbox(es). Allowed: {VaultManager.MaxPages} strongboxes in all, Personal ones counted.");
                    });
                    return;

                case "list":
                {
                    if (arg.Trim().Length == 0)
                    {
                        VaultManager.Say(player, "Usage: /storage list <box>  (its number - Personal: p<n> - or its name)");
                        return;
                    }
                    VaultManager.WithBox(player, arg, (kind, page) =>
                    {
                        var attuned = kind == VaultManager.PageKind.Attuned;
                        VaultManager.Query(player, (pages, items) =>
                        {
                            if (!pages.Any(p => p.Number == page && p.Attuned == attuned))
                            {
                                VaultManager.Say(player, $"You have no {(attuned ? "Personal Strongbox" : "Strongbox")} {page}. /storage boxes lists yours.");
                                return;
                            }
                            var rows = items.Where(i => i.Page.Number == page && i.Page.Attuned == attuned).OrderBy(i => i.Name).ToList();
                            foreach (var line in VaultManager.Lines(rows, withBox: false))
                                player.SendMessage(line);
                            VaultManager.Say(player, $"{(attuned ? "Personal Strongbox" : "Strongbox")} {page} has {rows.Count} item{(rows.Count == 1 ? "" : "s")}.");
                        });
                    });
                    return;
                }

                case "find":
                    if (arg.Trim().Length < 2)
                    {
                        VaultManager.Say(player, "Usage: /storage find <at least 2 letters of the name>");
                        return;
                    }
                    VaultManager.Query(player, (pages, items) =>
                    {
                        var rows = items.Where(i => i.Name.Contains(arg.Trim(), StringComparison.OrdinalIgnoreCase))
                            .OrderBy(i => i.Page.Attuned).ThenBy(i => i.Page.Number).ThenBy(i => i.Name).ToList();
                        var lines = VaultManager.Lines(rows).Take(201).ToList();
                        foreach (var line in lines.Take(200))
                            player.SendMessage(line);
                        VaultManager.Say(player, rows.Count == 0 ? $"Nothing in your storage has '{arg.Trim()}' in its name."
                            : $"{rows.Count} item{(rows.Count == 1 ? " has" : "s have")} '{arg.Trim()}' in the name.{(lines.Count > 200 ? " Only the first 200 lines are shown." : "")}");
                    });
                    return;

                case "put":
                {
                    var text = arg.Trim();
                    if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        text = text.Substring(2);
                    if (!uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var guid))
                    {
                        VaultManager.Say(player, "Usage: /storage put <item id>  (into the strongbox you have open)");
                        return;
                    }
                    VaultManager.PutItem(player, guid);
                    return;
                }

                case "get":
                {
                    var text = arg.Trim();
                    if (text.Length == 0)
                    {
                        VaultManager.Say(player, "Usage: /storage get <name>");
                        return;
                    }
                    // an id (from a plugin) is 0x... or exactly 8 hex digits; anything else is (part of) a name
                    var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text.Substring(2) : text;
                    var isId = (hex.Length == 8 || text.Length != hex.Length) && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);
                    var guid = isId ? uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : 0u;
                    VaultManager.Query(player, (pages, items) =>
                    {
                        VaultManager.ItemRow row;
                        if (isId)
                            row = items.FirstOrDefault(i => i.Guid == guid);
                        else
                        {
                            // a whole-name match wins over a part-name match
                            var exact = items.Where(i => i.Name.Equals(text, StringComparison.OrdinalIgnoreCase)).ToList();
                            var part = exact.Count > 0 ? exact : items.Where(i => i.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
                            var names = part.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                            if (names > 1)
                            {
                                var lines = VaultManager.Lines(part.OrderBy(i => i.Page.Attuned).ThenBy(i => i.Page.Number).ThenBy(i => i.Name)).Take(16).ToList();
                                foreach (var line in lines.Take(15))
                                    player.SendMessage(line);
                                VaultManager.Say(player, $"{names} different items fit '{text}'{(lines.Count > 15 ? " (only the first 15 lines are shown)" : "")} - type more of the name.");
                                return;
                            }
                            row = part.OrderByDescending(i => i.Tier).ThenBy(i => i.Page.Attuned).ThenBy(i => i.Page.Number).FirstOrDefault();
                        }
                        if (row == null)
                        {
                            VaultManager.Say(player, isId ? "That item is not in your storage." : $"Nothing in your storage is called '{text}'.");
                            return;
                        }
                        VaultManager.GetItem(player, row);
                    });
                    return;
                }

                default:
                    CommandHandlerHelper.WriteOutputInfo(session, Usage, ChatMessageType.Broadcast);
                    return;
            }
        }
    }
}
