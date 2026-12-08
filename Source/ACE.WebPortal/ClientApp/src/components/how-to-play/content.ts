/**
 * Everything the How to Play page says that can go out of date: the server address, links and plugin list.
 * Change it here, not in HowToPlay.tsx.
 */
import { SERVER_LINKS } from '../beyond-retail/links'

export const SERVER = {
  name: SERVER_LINKS.serverName,
  host: 'infiniteleaftide.online',
  port: '9000',
  emulator: 'ACE',
  discordUrl: SERVER_LINKS.discordUrl,
}

export const LINKS = {
  /** The ACEmulator project's guide. It keeps the client installer and End of Retail file downloads current. */
  emulatorGuide: 'https://emulator.ac/how-to-play/',
  thwargLauncher: 'https://thwargle.com/',
  /** AC:Unreal's own page. Link the page, not a file: its download addresses change with every version. */
  acUnreal: 'https://thwargle.com/unreal/',
  decal: 'https://www.decaldev.com/',
  decalInstaller: 'https://www.decaldev.com/releases/2983/Decal.msi',
  vcRuntime: 'https://aka.ms/vs/17/release/vc_redist.x86.exe',
  pluginList: 'https://www.accpp.net/latest-decal-plugins',
  utilityBelt: 'https://utilitybelt.gitlab.io/',
  magTools: 'https://github.com/Mag-nus/Mag-Plugins',
  directXFix: 'https://emulator.ac/how-do-players-fix-the-directx-error/',
}

export interface Plugin {
  name: string
  what: string
  url: string
  linkLabel: string
}

export const PLUGINS: Plugin[] = [
  { name: 'Decal', what: 'The framework every other plugin loads through. Install it first.', url: LINKS.decal, linkLabel: 'decaldev.com' },
  { name: 'Virindi bundle', what: 'Virindi Tank (combat and navigation), Virindi Views (plugin windows) and friends.', url: LINKS.pluginList, linkLabel: 'Plugin archive (accpp.net)' },
  { name: 'UtilityBelt', what: 'Inventory, vendor, salvage and navigation helpers.', url: LINKS.utilityBelt, linkLabel: 'utilitybelt.gitlab.io' },
  { name: 'Mag-Tools', what: 'Item information, trade and combat statistics.', url: LINKS.magTools, linkLabel: 'GitHub' },
]
