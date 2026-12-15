/** The game's own art for each imbue - the underlay a tinker puts under an imbued item (server: RecipeManager.IconUnderlay,
 *  ZoneLootMutator.NetherRendUnderlay) - by its ImbuedEffectType bit. Shown small beside an item's name on the Storage page. */
const IMBUE_ART: [bit: number, icon: number, name: string][] = [
  [0x0004, 0x06003356, 'Armor Rend'],
  [0x0008, 0x0600335c, 'Slash Rend'],
  [0x0010, 0x0600335b, 'Pierce Rend'],
  [0x0020, 0x0600335a, 'Bludgeon Rend'],
  [0x0040, 0x06003355, 'Acid Rend'],
  [0x0080, 0x06003353, 'Cold Rend'],
  [0x0100, 0x06003354, 'Lightning Rend'],
  [0x0200, 0x06003359, 'Fire Rend'],
  [0x4000, 0x060067a1, 'Nether Rend'],
  [0x0001, 0x06003358, 'Crit Strike'],
  [0x0002, 0x06003357, 'Crippling Blow'],
]

/** The imbues an item has that have art, in the order above. */
export function imbueMarks(imbues: number | undefined): { icon: number; name: string }[] {
  if (!imbues) return []
  return IMBUE_ART.filter(([bit]) => (imbues & bit) !== 0).map(([, icon, name]) => ({ icon, name }))
}

/** The item as the game draws a rended one: its first rend's art is the tile behind the icon (over any other one - a rare's, a tier's). */
export function withRendLook<T extends { imbues?: number; iconUnderlayId?: number }>(item: T): T {
  const first = imbueMarks(item.imbues)[0]
  return first ? { ...item, iconUnderlayId: first.icon } : item
}
