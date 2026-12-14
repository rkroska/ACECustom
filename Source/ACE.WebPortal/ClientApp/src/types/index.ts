// --- Common Entity Types ---

export interface WorldLocation {
  landblock: number;
  variation: number | null;
  coordinates: string;
  isDungeon: boolean;
  name: string;
  categoryName: string;
  categoryOrdinal: number;
}

export interface Character {
  guid: number;
  name: string;
  wcid: number;
  isOnline: boolean;
  isAdmin?: boolean;
  location?: WorldLocation | null;
}

// --- Stats & Progression ---

export interface StatDetail {
  innate: number;
  ranks: number;
  total: number;
}

export interface StatsData {
  attributes: {
    strength: StatDetail;
    endurance: StatDetail;
    quickness: StatDetail;
    coordination: StatDetail;
    focus: StatDetail;
    self: StatDetail;
  };
  vitals: {
    health: StatDetail;
    stamina: StatDetail;
    mana: StatDetail;
  };
  ratings: {
    emd: number | null;
    dr: number | null;
    cdr: number | null;
    damage: number | null;
    critDamage: number | null;
  };
  augmentations: Record<string, number>;
  bank: Record<string, number>;
  level: number;
  enlightenment: number;
}

// --- Inventory & Items ---

export interface InventoryItem {
  guid: number;
  containerGuid: number;
  weenieType: number;
  requiresBackpackSlot: boolean;
  isContainer: boolean;
  name: string;
  wcid: number;
  stackSize: number;
  isEquipped: boolean;
  iconId?: number;
  iconUnderlayId?: number;
  iconOverlayId?: number;
  iconOverlaySecondaryId?: number;
  itemType?: number;
  uiEffects?: number;
  kind?: string;
  attuned?: boolean;
}

export interface AccountItemMatch {
  characterGuid: number;
  characterName: string;
  characterOnline: boolean;
  location: string;
  item: InventoryItem;
}

export interface AccountItemSearchResult {
  matches: AccountItemMatch[];
  totalMatches: number;
  charactersSearched: number;
  truncated: boolean;
  /** Matches in the strongboxes. Null = there was no storage to search, or it could not be read (storedFailed). */
  stored?: { items: StorageItem[]; total: number; boxes: StorageBox[] } | null;
  storedFailed?: boolean;
}

// --- Storage (Account Vault) ---

export interface StorageBox {
  /** 0 = the free first strongbox, nothing was put in it yet. */
  id: number;
  bound: boolean;
  number: number;
  name: string;
  ownerGuid: number;
  ownerName?: string | null;
  count: number;
  maxItems: number;
  rule?: string | null;
  iconId: number;
  iconOverlayId: number;
  iconUnderlayId: number;
}

export interface StorageItem {
  guid: number;
  boxId: number;
  name: string;
  wcid: number;
  stackSize: number;
  kind: string;
  attuned: boolean;
  itemType: number;
  uiEffects: number;
  iconId: number;
  iconOverlayId: number;
  iconUnderlayId: number;
  iconOverlaySecondaryId: number;
}

export interface StorageOverview {
  enabled: boolean;
  boxes: StorageBox[];
  characters: { guid: number; name: string; isOnline: boolean }[];
}

export interface ItemDetailsRow {
  label: string;
  value: string;
}

/** An item as the game's examine window shows it (ItemDetails on the server). */
export interface ItemDetails {
  name: string;
  rows: ItemDetailsRow[];
  protections: ItemDetailsRow[];
  spells: { name: string; text?: string | null }[];
  text?: string | null;
  use?: string | null;
  inscription?: string | null;
  /** The character some of the lines are about. Null = nobody is in the game, and those lines are left out. */
  seenBy?: string | null;
}

// --- Property & Server Management ---

export interface PropertyMetadata {
  id: number;
  name: string;
  type: string;
  linkedEnum?: string | null;
}

export interface ServerParamMetadata {
  name: string;
  type: string;
  description: string;
  defaultValue: string;
  currentValue: string;
  isSet: boolean;
}

export interface ItemSearchResult {
  wcid: number;
  name: string;
  className: string;
  weenieType: string;
}

export interface ItemReferenceResult extends ItemSearchResult {
  worldReferences?: WorldItemReferences;
  shard?: ShardItemReferences;
}

export interface WorldItemReferences {
  createListCount: number;
  generatorCount: number;
  landblockInstanceCount: number;
  createList: WorldCreateListRef[];
  generators: WorldGeneratorRef[];
  landblockInstances: WorldLandblockRef[];
}

export interface WorldCreateListRef {
  parentWcid: number;
  parentClassName: string;
  parentName: string;
  destinationType: string;
  stackSize: number;
}

export interface WorldGeneratorRef {
  parentWcid: number;
  parentClassName: string;
  parentName: string;
  probability: number;
  maxCreate: number;
  stackSize?: number | null;
}

export interface WorldLandblockRef {
  guid: number;
  landblock?: number | null;
  landblockHex?: string | null;
  objCellId: string;
}

export interface ShardItemReferences {
  totalCount: number;
  limit: number;
  offset: number;
  instances: ShardItemInstance[];
}

export interface StampLookupResult {
  stampName: string;
  serverTotalCompletions: number;
  accountHolderCount: number;
  characterHolderCount: number;
  limit: number;
  offset: number;
  accountHolders: AccountStampHolder[];
  characterHolders: CharacterStampHolder[];
}

export interface AccountStampHolder {
  accountId: number;
  accountName: string;
  numTimesCompleted: number;
}

export interface CharacterStampHolder {
  characterId: number;
  characterName: string;
  accountId: number;
  numTimesCompleted: number;
  lastTimeCompletedUnix: number;
  lastTimeCompletedUtc?: string | null;
}

export interface ShardItemInstance {
  biotaId: number;
  biotaHex: string;
  weenieType: string;
  stackSize: number;
  itemName?: string | null;
  containerId?: number | null;
  containerHex?: string | null;
  locationKind: string;
  ownerName?: string | null;
  ownerGuid?: number | null;
  locationDetail: string;
  characterLinkGuid?: number | null;
}

export interface ServerEventMetadata {
  name: string;
  state: string;
  isActive: boolean;
  canStart: boolean;
  canStop: boolean;
  isDisabled: boolean;
  isScheduled: boolean;
  startTime: number;
  endTime: number;
  startCommand: string;
  stopCommand: string;
  statusCommand: string;
  isVirtual: boolean;
}

export interface SkillData {
  name: string;
  sac: string;
  base: number;
  total: number | null;
  isUsable: boolean;
}

// --- Auth & API ---

export interface AuthUser {
  username: string;
  token: string;
  accessLevel: number;
  lastLogin: string;
}

export interface ApiError {
  message: string;
  code?: string;
  details?: any;
}

// --- Lookup Tables & Enum Metadata ---

export interface EnumListItem {
  name: string
  isLinked: boolean
}

export interface EnumValueMetadata {
  id: number | string
  name: string
  hexValue?: string | null
}

export interface EnumDetail {
  isFlags: boolean
  underlyingType: string
  values: EnumValueMetadata[]
  primaryProperty?: string | null
}
