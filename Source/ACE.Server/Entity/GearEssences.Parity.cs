using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Factories;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Network.Structure;
using ACE.Server.WorldObjects;

namespace ACE.Server.Entity
{
    /// <summary>
    /// Admin-only parity check (@bagparity): for every tier x item kind x bag, the real in-game path (Verify with a player,
    /// BuildPlan, ConfirmText, then the real Apply on an item in a pack) against the portal sandbox's path (SandboxCheck /
    /// SandboxUse on a clone of the same item), and the item's real identify panel (AppraiseInfo) against the sandbox's
    /// property list. Writes one table to a file and returns its path. Nothing here ships to players: the command is Developer only.
    /// </summary>
    public static partial class GearEssences
    {
        private sealed class ParityCell
        {
            public int Tier;
            public string Kind;
            public uint Bag;
            public string BagName;
            public string RefusalParity = "ok";   // real and sandbox gave the same refusal (or both none)
            public string PromptParity = "ok";
            public string Outcome = "ok";          // real used-vs-refused matches the sandbox; the real change shape is among the sandbox's
            public string RangeCheck = "ok";
            public string IdPanel = "ok";
            public string Detail = "";
            public bool RealUsed;
            public int SandboxUsed;
            public int SandboxRefused;
        }

        private static string ParitySig(WorldObject before, WorldObject after)
        {
            var b = SandboxProperties(before).Where(x => x.Key.HasValue).GroupBy(x => x.Key.Value).ToDictionary(g => g.Key, g => g.First());
            var a = SandboxProperties(after).Where(x => x.Key.HasValue).GroupBy(x => x.Key.Value).ToDictionary(g => g.Key, g => g.First());
            var added = a.Keys.Count(k => !b.ContainsKey(k));
            var removed = b.Keys.Count(k => !a.ContainsKey(k));
            var regraded = a.Keys.Count(k => b.TryGetValue(k, out var old) && old.Grade != a[k].Grade);
            var lockChanged = LockedKey(before) != LockedKey(after);
            var fb = SandboxFacts(before);
            var fa = SandboxFacts(after);
            // Weapon Grade as a direction (-1 down, 0 same, 1 up), so a real rise and a sandbox drop do not look alike
            static int GradeRank(string g) => string.IsNullOrEmpty(g) ? 0 : ('F' - char.ToUpperInvariant(g[0])) * 3 + (g.EndsWith("-") ? 0 : g.EndsWith("+") ? 2 : 1);
            var wg = Math.Sign(GradeRank(fa.WeaponGrade) - GradeRank(fb.WeaponGrade));
            return $"+{added} -{removed} ~{(regraded > 0 ? "some" : "0")} lock:{(lockChanged ? 1 : 0)} dmg:{(fb.DamageType != fa.DamageType ? 1 : 0)} slayer:{(fb.Slayer != fa.Slayer ? 1 : 0)}"
                + $" taint:{(fb.Tainted != fa.Tainted ? 1 : 0)} wgrade:{wg}";
        }

        /// <summary>The identify panel's text for <paramref name="wo"/> as a player reads it: every string the appraisal sends.</summary>
        private static string ParityPanelText(WorldObject wo, Player examiner)
        {
            var info = new AppraiseInfo(wo, examiner);
            var sb = new StringBuilder();
            foreach (var kv in info.PropertiesString)
                sb.Append(kv.Value).Append('\n');
            return sb.ToString().Replace("\r\n", "\n");
        }

        /// <summary>Each page line (sans the trailing band) must be on the panel, and in the same order. Returns a mismatch note or null.</summary>
        private static string ParityPanelCheck(WorldObject wo, Player examiner)
        {
            var panel = ParityPanelText(wo, examiner);
            var props = SandboxProperties(wo);
            var last = -1;
            foreach (var p in props)
            {
                if (string.IsNullOrEmpty(p.Text) || p.Role == "fixed" && p.Key == null)
                    continue;
                var at = panel.IndexOf(p.Text, StringComparison.Ordinal);
                if (at < 0)
                    return $"page line not on panel: \"{p.Text}\" || PANEL: {PanelExcerpt(panel)}";
                if (p.Role != "built-in" && p.Role != "fixed" && at < last)
                    return $"order differs at \"{p.Text}\"";
                if (p.Role != "built-in" && p.Role != "fixed")
                    last = at;
            }
            var line = PropertiesAppraisalLine(wo);
            var f = SandboxFacts(wo);
            if (line != null && f.Cap.HasValue && !System.Text.RegularExpressions.Regex.IsMatch(line, $@"\b{f.Count} of\b"))
                return $"Properties line \"{line}\" vs page count {f.Count}";
            return null;
        }

        private static string PanelExcerpt(string panel)
        {
            var one = panel.Replace("\n", " / ");
            return one.Length > 1400 ? one.Substring(0, 1400) : one;
        }

        /// <summary>Remove a test item from the pack and destroy it; falls back to the plain remove when the consume path refuses.</summary>
        private static bool ParityRemove(Player player, WorldObject wo)
        {
            if (wo == null || wo.IsDestroyed)
                return true;
            if (player.TryConsumeFromInventoryWithNetworking(wo, int.MaxValue))
                return true;
            if (player.TryRemoveFromInventoryWithNetworking(wo.Guid.Full, out var removed, Player.RemoveFromInventoryAction.ConsumeItem))
            {
                removed?.Destroy();
                return true;
            }
            return false;
        }

        private static string ParityFile()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Logs");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, $"bagparity-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        }

        /// <summary>Run the parity check for <paramref name="tiers"/> on <paramref name="player"/>'s pack. Returns the report path.</summary>
        public static string RunParity(Player player, IReadOnlyList<int> tiers, int repeats, IReadOnlyList<string> kindFilter)
        {
            if (player.IsBusy || player.IsTrading)
                return null;   // Apply would refuse mid-run and every cell would read as a difference
            ZoneControlManager.EnsureLoaded();
            var cells = new List<ParityCell>();
            var kinds = SandboxKinds.Select(k => k.Kind).Where(k => kindFilter == null || kindFilter.Count == 0 || kindFilter.Contains(k)).ToList();
            var species = CreatureType.Olthoi;

            foreach (var tier in tiers)
            foreach (var kind in kinds)
            foreach (var bagWcid in ACE.Server.Controllers.TierGuideController.SandboxBagsAtForParity(tier))
            {
                var cell = new ParityCell { Tier = tier, Kind = kind, Bag = bagWcid, BagName = ACE.Server.Managers.RoomAssignManager.ItemName(bagWcid) };
                cells.Add(cell);
                WorldObject item = null, bag = null;
                try
                {
                    item = SandboxDrop(kind, tier);
                    if (item == null) { cell.Outcome = "NO ITEM"; continue; }
                    if (!player.TryCreateInInventoryWithNetworking(item)) { cell.Outcome = "PACK FULL"; item.Destroy(); item = null; continue; }
                    bag = WorldObjectFactory.CreateNewWorldObject(bagWcid);
                    if (bag != null && KindOf(bagWcid) == EssenceKind.Hunt)
                        bag.SetProperty(PropertyInt.GearEssenceHuntCreatureType, (int)species);
                    if (bag == null || !player.TryCreateInInventoryWithNetworking(bag)) { cell.Outcome = "NO BAG"; if (bag != null) bag.Destroy(); bag = null; continue; }

                    var beforeBiota = item.Biota.Clone(item.BiotaDatabaseLock);
                    // detached copies share the pack item's id: never Destroy them (that would queue a database removal of the live item)
                    Func<WorldObject> clone = () => WorldObjectFactory.CreateWorldObject(beforeBiota.Clone());

                    // 0. the identify panel before the bag
                    var idBefore = ParityPanelCheck(item, player);

                    // 1. refusals and the popup, real path vs sandbox path
                    var realRefusal = Verify(player, bag, item);
                    if (realRefusal == null)
                        BuildPlan(bag, item, out realRefusal);
                    var sbx = clone();
                    var (sbxRefusal, sbxPrompt) = SandboxCheck(bag, sbx);
                    if (realRefusal != sbxRefusal)
                        cell.RefusalParity = $"DIFF real=\"{realRefusal}\" sandbox=\"{sbxRefusal}\"";
                    if (realRefusal == null && sbxRefusal == null && ConfirmText(bag, item) != sbxPrompt)
                        cell.PromptParity = "DIFF";

                    // 2. the sandbox's possible outcomes, repeats times on fresh clones of the same item
                    var sigs = new HashSet<string>();
                    var rangeBad = false;
                    for (var i = 0; i < repeats; i++)
                    {
                        var c = clone();
                        var (r, res) = SandboxUse(bag, c);
                        if (r != null) cell.SandboxRefused++;
                        else
                        {
                            cell.SandboxUsed++;
                            var was = clone();
                            sigs.Add(ParitySig(was, c));
                            if (SandboxProperties(c).Any(p => p.Grade.HasValue && (p.Grade < 0 || p.Grade > ZoneStatResolver.GradeOverMaxCeiling)))
                                rangeBad = true;
                            if (res != null && (res.Any(ch => ch > 127) || res.Contains('\r')))
                                cell.Detail += " result text not plain ASCII;";
                        }
                    }
                    if (rangeBad) cell.RangeCheck = "GRADE OUT OF RANGE";

                    // 3. the real use: the game's own Apply on the pack item (consumes the bag, saves, messages the player)
                    var bagGuid = bag.Guid.Full;
                    Apply(player, bag.Guid.Full, item.Guid.Full, null);
                    cell.RealUsed = player.FindObject(bagGuid, Player.SearchLocations.MyInventory) == null;
                    if (cell.RealUsed)
                        bag = null;   // consumed
                    if (cell.RealUsed != (realRefusal == null))
                        cell.Outcome = $"DIFF real used={cell.RealUsed} but its checks said {(realRefusal ?? "ok")}";
                    else if (cell.RealUsed)
                    {
                        var was = clone();
                        var realSig = ParitySig(was, item);
                        // a value bag can leave every value as it was ("rolled no better"): ~0 and ~some are the same shape here
                        string Norm(string x) => x.Replace(" ~some ", " ~0 ");
                        if (!sigs.Select(Norm).Contains(Norm(realSig)))
                            cell.Outcome = $"real change \"{realSig}\" not among sandbox's [{string.Join(" | ", sigs)}] in {repeats}";
                        if (SandboxProperties(item).Any(p => p.Grade.HasValue && (p.Grade < 0 || p.Grade > ZoneStatResolver.GradeOverMaxCeiling)))
                            cell.RangeCheck = "REAL GRADE OUT OF RANGE";
                    }
                    else if (cell.SandboxUsed > 0 && realRefusal != null)
                        cell.Outcome = "DIFF sandbox used it but the real checks refused";

                    // 4. the identify panel after the real bag
                    var idAfter = ParityPanelCheck(item, player);
                    cell.IdPanel = idBefore ?? idAfter ?? "ok";
                    if (idBefore != null) cell.IdPanel = "before: " + idBefore;
                    else if (idAfter != null) cell.IdPanel = "after: " + idAfter;
                }
                catch (Exception ex)
                {
                    cell.Outcome = "EXCEPTION " + ex.GetType().Name + ": " + ex.Message;
                }
                finally
                {
                    if (!ParityRemove(player, bag)) cell.Detail += " bag cleanup failed;";
                    if (!ParityRemove(player, item)) cell.Detail += " item cleanup failed;";
                }
            }

            var sb = new StringBuilder();
            sb.Append("BAG PARITY ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append("  repeats=").Append(repeats).Append('\n');
            sb.Append("tier | bag | cells | refusal | prompt | outcome | range | idpanel   (counts of cells that differ)\n");
            foreach (var g in cells.GroupBy(c => (c.Tier, c.BagName)).OrderBy(g => g.Key.Tier).ThenBy(g => g.Key.BagName))
            {
                int Bad(Func<ParityCell, string> f) => g.Count(c => f(c) != "ok");
                sb.Append($"T{g.Key.Tier} | {g.Key.BagName} | {g.Count()} | {Bad(c => c.RefusalParity)} | {Bad(c => c.PromptParity)} | {Bad(c => c.Outcome)} | {Bad(c => c.RangeCheck)} | {Bad(c => c.IdPanel)}\n");
            }
            sb.Append("\nDETAILS (only cells with a difference)\n");
            foreach (var c in cells.Where(c => c.RefusalParity != "ok" || c.PromptParity != "ok" || c.Outcome != "ok" || c.RangeCheck != "ok" || c.IdPanel != "ok" || c.Detail.Length > 0))
                sb.Append($"T{c.Tier} {c.Kind} {c.BagName}: refusal={c.RefusalParity}; prompt={c.PromptParity}; outcome={c.Outcome}; range={c.RangeCheck}; idpanel={c.IdPanel};{c.Detail}\n");
            sb.Append($"\nTOTAL cells {cells.Count}; real used {cells.Count(c => c.RealUsed)}; real refused {cells.Count(c => !c.RealUsed && c.Outcome != "NO ITEM")}\n");

            var path = ParityFile();
            File.WriteAllText(path, sb.ToString());
            return path;
        }
    }
}
