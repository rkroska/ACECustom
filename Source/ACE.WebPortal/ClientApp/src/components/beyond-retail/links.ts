import type { BeyondRetailData } from './beyondRetailApi'

/**
 * Calls to action on the Beyond Retail page. FILL THESE IN before the page goes public:
 * a button whose link is empty is shown greyed out as "coming soon".
 */
export const SERVER_LINKS = {
  /** Display name used in the page heading. */
  serverName: 'Infinite Leaftide',
  /** Discord invite, e.g. https://discord.gg/xxxx */
  discordUrl: 'https://discord.gg/hXqeXuX472',
  /** A page that explains how to install the client and connect (ThwargLauncher, server address...). */
  howToConnectUrl: '#/how-to-play',
  /** Highest enlightenment players can reach today. Raise it here when a release lifts the cap. */
  enlightenmentCap: 325,
}

/**
 * Optional screenshots, in ClientApp/public/beyond-retail/ (served at /beyond-retail/<file>). A missing file is simply
 * not shown, so drop images in as they are captured: hero.jpg for the top of the page, <system id>.jpg for a system
 * (e.g. pets.jpg, enlightenment.jpg). Keep them free of player names and chat.
 */
export const SCREENSHOT_DIR = '/beyond-retail'

/**
 * Hand-picked highlights for the "Things to do" strip. Keep them spoiler free (no walkthroughs, no exact
 * rewards) and list only content that is live on the production server.
 */
export const FEATURED: { title: string; tag: string; text: string; icon: number; feature?: keyof BeyondRetailData['features'] }[] = [
  {
    tag: 'Pets',
    title: 'The Seedy Motel',
    icon: 100667460,
    feature: 'breeding',
    text: 'Bring two well-bonded pets to the motel off Lin and see what the next generation looks like. Some babies come out a colour nobody has seen before.',
  },
  {
    tag: 'Endgame',
    title: 'The Bounty Ledger',
    icon: 100668117,
    text: 'Pick up a bounty, hunt down its target in the right tier, and come back for the reward. You can run several at once.',
  },
  {
    tag: 'Events',
    title: 'Live events',
    icon: 100671217,
    text: 'Staff-run games, races and hunts come around regularly, open to every level, with prizes for taking part. Watch the Discord for the next one.',
  },
  {
    tag: 'Collection',
    title: 'Hunt for shinies',
    icon: 100671751,
    feature: 'pets',
    text: 'Every species has rare shiny colours. Catch them for your log and climb the shiny leaderboard.',
  },
]
