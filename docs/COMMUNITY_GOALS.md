# Community Goals

The whole server works toward one total. When it is reached, server settings switch to bonus values for a while (for example double Prestige Coins per kill for a day), and every account that helped gets a reward once.

Two kinds of goal:

- **item**: players hand items to the goal's NPC. Every item of a stack counts (not one per hand-in).
- **quest**: completions of one quest flag. Only stamps an NPC emote gives (`StampQuest`, `IncrementQuest`) count. Admin stamps, random stamps, jail/UCM/system stamps, kill-task kills and fellowship stamps never count.

Code: `Source/ACE.Server/Managers/CommunityGoals/`, commands in `Command/Handlers/CommunityGoalCommands.cs`.

## Rules (owner, 2026-11-29)

- Quest goals count **each account once per round** by default (`@goal peraccount <id> 1`). Set `0` for every completion, or `N` for up to N per account.
- The bonus is **all-or-nothing**: settings switch only when the target is reached.
- **Contributor reward: once per account**, paid to the account's last contributing character. Characters offline at the time get it when they are next online. A locked bank keeps it waiting until unlocked.
- After the bonus: an optional **cooldown**, then a **new round** from 0.
- No dungeon-only settings: a goal switches existing server settings (any number or true/false setting).

## Safety

- The value a setting had before the bonus is stored. When the bonus ends it is put back **only if the setting still holds the goal's value**. If an admin changed it by hand during the bonus, it is left alone (logged).
- Two goals never hold the same setting at once: the second one waits (players are told), and its bonus starts when the first ends.
- After a crash or restart, a bonus that was still on is put back where the database lost it. One that expired while the server was down ends at the first tick.
- Progress is saved every 30 s (a crash can lose up to 30 s of counting). Bonus on/off is saved at once.
- `/modifybool community_goals_enabled false` stops all counting and hand-ins. Bonuses already on still end on time.

## Admin commands

```
@goal create <id> item <wcid[,wcid...]> <target>
@goal create <id> quest <questFlag> <target>      (per account defaults to 1)
@goal name <id> <text>                             (plain ASCII, shown to players)
@goal target <id> <n>
@goal peraccount <id> <n>                          (0 = no limit)
@goal timing <id> <bonusHours> <cooldownHours> [timeLimitHours]
@goal setting <id> <serverSetting> <value>         (repeat for several settings)
@goal unset <id> <serverSetting>
@goal reward <id> <currency> <amount> | @goal reward <id> none
      currencies: prestige-coins, enlightened-coins, weakly-enlightened-coins, luminance, enlightenment-tokens
@goal start <id>        a fresh round
@goal stop <id>         ends the bonus now (settings back) and stops counting
@goal end <id>          ends the bonus now, then cooldown / next round as normal
@goal progress <id> <n> set the count (testing / corrections); reaching the target activates
@goal list | show <id> | delete <id> | reload
```

A time limit (`timeLimitHours`) makes a round that hasn't reached its target in time fail and start again from 0.

Players: `/goals` shows every running goal and their own account's part. Using a goal NPC shows the same line, then runs its normal Use emotes.

## The NPC

Any NPC with `PropertyString 59400` (`CommunityGoalId`) set to the goal id. Items handed to it go to the goal instead of its Give emotes. Quest goals need no NPC, but one is a good place for players to check progress.

```sql
INSERT INTO `weenie_properties_string` (`object_Id`, `type`, `value`) VALUES (<npc wcid>, 59400, 'gauntlet-50');
```

## Examples

50 different people win the Gauntlet -> double coins for a day:

```
@goal create gauntlet-50 quest GauntletWinsCounter 50
@goal name gauntlet-50 Gauntlet Champions
@goal timing gauntlet-50 24 48
@goal start gauntlet-50
```

Then, on the portal's Bonuses page (Goals tab), give the goal a bonus: Prestige Coins x2. Reward multipliers are goal
bonuses, never `@goal setting` (multiplier settings such as `zc_pcoin_*` and `luminance_modifier` are refused there,
so the bonus is capped together with every other bonus).

500 Deewain completions (any account, any number) -> 5 Prestige Coins to everyone who helped:

```
@goal create deewain-500 quest DeewainCompleted0211 500
@goal peraccount deewain-500 0
@goal timing deewain-500 0 168
@goal reward deewain-500 prestige-coins 5
@goal start deewain-500
```

## Before a goal goes live, check

1. **The flag.** Pick the flag stamped at the reward, not a step or "started" flag (5,663 flags are stamped by emotes; 2,777 have no quest row and 1,271 are also erased by some emote). `X@win` and `X@loss` are the same flag `X`.
2. **Its gate.** A stamp does not check its own timer; only the NPC's emote does. With per-account 1 that doesn't matter. With per-account 0, an ungated stamp can be repeated and every repeat counts, so confirm the emote checks a timer (Deewain: Fayza is gated by the chamber flag + trophy, not by `DeewainCompleted0211` itself).
3. **The setting.** `coin_reward_mult` mostly doubles two monsters' death drops (Drudge Overlord, Winning Idol), and the Crest Mistake Fixer refund loop becomes profitable at x2. `coin_clap_mult` cashes out stockpiled aetheria. These multiplier settings are refused by `@goal setting`; use a goal bonus (portal Goals tab) instead.
4. **The reward.** Rewards are paid per account, but a large goal still pays every helper. 5 Prestige Coins x 300 accounts = 1,500 coins.
