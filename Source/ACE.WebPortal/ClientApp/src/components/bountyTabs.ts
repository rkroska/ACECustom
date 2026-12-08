
/** The Bounties page's tabs, in order; the key is the URL's last part (#/bounties/<key>). */
export const BOUNTY_TABS = [
  { key: 'overview', label: 'Overview' },
  { key: 'kill', label: 'Kill rewards' },
  { key: 'items', label: 'Bounty items' },
  { key: 'chance', label: 'Drop chances' },
  { key: 'mix', label: 'Drop mix' },
  { key: 'mystery', label: 'Mystery rewards' },
  { key: 'history', label: 'History' },
] as const
export type BountyTab = (typeof BOUNTY_TABS)[number]['key']
export const isBountyTab = (s: string | undefined): s is BountyTab => BOUNTY_TABS.some(t => t.key === s)
