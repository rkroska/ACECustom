/** Player Reports: the daily action items Claude ranks from what players wrote on Discord (PlayerReportsController). */

export type PlayerReportSeverity = 'critical' | 'high' | 'medium' | 'low'

export interface PlayerReportEvidence {
  ref: number
  author: string
  /** "#general", or "#feedback > thread name". */
  place: string
  timeUtc: string
  text: string
  url: string
  inGame: boolean
  staff: boolean
  hasAttachment: boolean
}

export interface PlayerReportItem {
  rank: number
  severity: PlayerReportSeverity
  category: string
  title: string
  summary: string
  action: string
  staffAware: boolean
  /** Different people (not staff) who reported it. */
  reporters: number
  /** Messages that report or confirm it. */
  mentions: number
  evidence: PlayerReportEvidence[]
}

export interface PlayerReportChannel {
  id: string
  name: string
  threads: number
  messagesRead: number
  messagesSent: number
}

export interface PlayerReport {
  id: number
  createdUtc: string
  windowStartUtc: string
  windowEndUtc: string
  trigger: 'daily' | 'manual'
  requestedBy: string | null
  model: string
  overview: string | null
  channels: PlayerReportChannel[]
  messagesRead: number
  messagesSent: number
  messagesLeftOut: number
  inputTokens: number
  outputTokens: number
  seconds: number
  items: PlayerReportItem[]
  notes: string[]
}

export interface PlayerReportListItem {
  id: number
  createdUtc: string
  windowStartUtc: string
  windowEndUtc: string
  trigger: 'daily' | 'manual'
  requestedBy: string | null
  itemCount: number
  criticalCount: number
  highCount: number
}

export interface PlayerReportSettings {
  enabled: boolean
  /** Channel ids (or names), in order. */
  channels: string[]
  hourUtc: number
  windowHours: number
  model: string
  maxChars: number
}

export interface PlayerReportChannelOption {
  id: string
  name: string
  category: string | null
  forum: boolean
  canRead: boolean
  selected: boolean
}

/** How one report that ended went, by its number. */
export interface PlayerReportRun {
  run: number
  ok: boolean
  /** The report it saved (null when it failed). */
  reportId: number | null
  /** Why it failed (null when it worked). */
  error: string | null
  finishedUtc: string
}

export interface PlayerReportsStatus {
  settings: PlayerReportSettings
  apiKeySet: boolean
  apiKeySource: string | null
  connected: boolean
  guildName: string | null
  channels: PlayerReportChannelOption[]
  missingChannels: string[]
  running: boolean
  runningStep: string | null
  runningSinceUtc: string | null
  runningFor: string | null
  /** Changes each time the server starts; report numbers start again at 1 then, so a number means a report only with this. */
  serverInstance: string
  /** Reports started since the server started; each one's number is the count when it started. */
  runsStarted: number
  /** The number of the last report that ended (made or failed). */
  runsFinished: number
  /** Run now's answer only: the number of the report it started. */
  startedRun?: number | null
  /** How the last few reports that ended went, oldest first. */
  recentRuns: PlayerReportRun[]
  /** When the daily report can next run, by the scheduler's rules. In the past = due now. */
  nextRunUtc: string | null
  lastDailyUtc: string | null
  /** Tries at today's daily report so far (three at most). */
  dailyTriesToday: number
  lastError: string | null
  lastErrorUtc: string | null
  /** Save settings' answer only: in use, but the database write isn't confirmed yet. */
  settingsSavePending?: boolean
  problems: string[]
  suggestedModels: string[]
  keepDays: number
  minChars: number
  maxChars: number
  maxWindowHours: number
}
