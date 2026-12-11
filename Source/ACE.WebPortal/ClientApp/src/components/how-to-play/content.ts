/**
 * Everything the How to Play page says that can go out of date: the server details, and the list of clients with
 * their downloads, Discords and setup steps. To add a client, add an entry to CLIENTS; HowToPlay.tsx needs no change.
 * In any text here, **double stars** make bold and `backticks` make code.
 */
import { SERVER_LINKS } from '../beyond-retail/links'

export const SERVER = {
  name: SERVER_LINKS.serverName,
  host: 'infiniteleaftide.online',
  port: '9000',
  emulator: 'ACE',
  discordUrl: SERVER_LINKS.discordUrl,
}

const ADDRESS = `${SERVER.host}:${SERVER.port}`

const LINKS = {
  /** The ACEmulator project's guide. It keeps the client installer and End of Retail file downloads current. */
  emulatorGuide: 'https://emulator.ac/how-to-play/',
  thwargLauncher: 'https://thwargle.com/',
  /** AC:Unreal's own page. Link the page, not a file: its download addresses change with every version. */
  acUnreal: 'https://thwargle.com/unreal/',
  /** ACGodot's repository folders, not the zips inside them. */
  acGodot: 'https://github.com/m3lkor001/AC-Plugins',
  acGodotWindows: 'https://github.com/m3lkor001/AC-Plugins/tree/main/Windows',
  acGodotLinux: 'https://github.com/m3lkor001/AC-Plugins/tree/main/Linux',
  /** Rynth's download page, not the installer file. */
  rynth: 'https://rynth.aelrynth.com/download.html',
  vitaeum: 'https://crimsonmage.github.io/Vitaeum_AC/',
  /** Link the releases page, not a file: file names carry the version. */
  vitaeumReleases: 'https://github.com/CrimsonMage/Vitaeum_AC/releases',
  decalInstaller: 'https://www.decaldev.com/releases/2983/Decal.msi',
  decal: 'https://www.decaldev.com/',
  vcRuntime: 'https://aka.ms/vs/17/release/vc_redist.x86.exe',
  pluginList: 'https://www.accpp.net/latest-decal-plugins',
  /** The Leaftide build of UtilityBelt. Link the package list, not a versioned file. */
  utilityBelt: 'https://gitlab.com/Schneebly/utility-belt-leaftide/-/packages',
  magTools: 'https://github.com/Mag-nus/Mag-Plugins',
  directXFix: 'https://emulator.ac/how-do-players-fix-the-directx-error/',
}

export interface FileDownload {
  label: string
  url: string
  /** Who serves the file, and anything worth knowing before clicking. */
  host: string
}

// The two game downloads, as published on emulator.ac/how-to-play/. If one stops working, take the new link from there.
const GAME_INSTALLER: FileDownload = {
  label: 'Download the original game installer',
  url: 'https://web.archive.org/web/20201121104423if_/http://content.turbine.com/sites/clientdl/ac1/ac1install.exe',
  host: "About 600 MB, from Archive.org's saved copy of Turbine's installer. It can take a minute to start.",
}
const END_OF_RETAIL_FILES: FileDownload = {
  label: 'Download the End of Retail files',
  url: 'https://mega.nz/#!Q98n0BiR!p5IugPS8ZkQ7uX2A_LdN3Un2_wMX4gZBHowgs1Qomng',
  host: 'About 500 MB, from MEGA. Opens the MEGA page; choose Download there.',
}

// Help communities, named after the Discord server each invite opens. Both invites are permanent.
const AC_UNREAL_DISCORD = { name: 'AC Unreal and VR', url: 'https://discord.gg/Jb7r59GCjS' }
const AC_NEWSTUFF_DISCORD = { name: 'AC-NewStuff', url: 'https://discord.gg/VpnYCsGZr6' }

const UNTESTED_NOTE = "These steps come from the client's own pages. We have not walked through them on this server yet, so some labels may differ."

export interface Link {
  label: string
  url: string
}

export interface Step {
  title: string
  text: string
  /** Name and value pairs to type into the client. */
  settings?: [string, string][]
  /** Files to fetch, shown as buttons. */
  downloads?: FileDownload[]
  links?: Link[]
}

export interface Plugin {
  name: string
  what: string
  link: Link
}

export interface Problem {
  question: string
  answer: string
  link?: Link
}

/** `retail` runs the original game program with something added; `replacement` is a different program. */
export type ClientKind = 'retail' | 'replacement'

export const CLIENT_KINDS: { kind: ClientKind; title: string; text: string }[] = [
  { kind: 'retail', title: 'The original game, with add-ons', text: 'You play in the original game program. These start it and add to it.' },
  { kind: 'replacement', title: 'Full replacement clients', text: 'A different program plays the game. These are newer and still in development.' },
]

export interface GameClient {
  /** Used in the address: #/how-to-play?client=<id> */
  id: string
  name: string
  kind: ClientKind
  /** The one line on the picker: what it replaces and what you still need. */
  summary: string
  about: string
  /** A caution shown above the steps, for example when we have not tried them ourselves. */
  note?: string
  download: Link
  /** One extra place to get help with this client, besides our own Discord. Leave out to point people at ours. */
  discord?: { name: string; url: string }
  needs: string[]
  steps: Step[]
  plugins?: Plugin[]
  /** Shown before the common problems. */
  problems?: Problem[]
}

// The classic client and AC:Unreal both start from an installed game with the End of Retail files.
const GAME_FILE_STEPS: Step[] = [
  {
    title: "Install the original Asheron's Call game",
    text: 'Download the installer, run it and keep the default install folder.',
    downloads: [GAME_INSTALLER],
    links: [{ label: 'Step-by-step guide (emulator.ac)', url: LINKS.emulatorGuide }],
  },
  {
    title: 'Add the End of Retail files',
    text: "The installer's files are out of date. These replace them. Copy all four files in the zip (`acclient.exe`, `client_portal.dat`, `client_cell_1.dat` and `client_local_English.dat`) into your Asheron's Call folder (usually `C:\\Turbine\\Asheron's Call`), replacing the old ones.",
    downloads: [END_OF_RETAIL_FILES],
    links: [{ label: 'Step-by-step guide (emulator.ac)', url: LINKS.emulatorGuide }],
  },
]

const ACCOUNT_TEXT = 'The account is made the first time you log in. Use a password you do not use anywhere else. The same login signs you in to this website.'

export const CLIENTS: GameClient[] = [
  {
    id: 'classic',
    name: 'ThwargLauncher + Decal',
    kind: 'retail',
    summary: 'Adds a launcher, and plugins if you install Decal. You still need the original game and its End of Retail files.',
    about: "The original Asheron's Call client. ThwargLauncher starts it and points it at this server, and Decal adds plugins if you want them.",
    download: { label: 'Get ThwargLauncher', url: LINKS.thwargLauncher },
    needs: [
      'A Windows PC with a few GB of free disk space.',
      "The Asheron's Call client with the End of Retail files.",
      'ThwargLauncher. Decal and plugins are optional.',
    ],
    steps: [
      ...GAME_FILE_STEPS,
      {
        title: 'Install ThwargLauncher',
        text: 'Keep the default folder.',
        links: [{ label: 'Download ThwargLauncher (thwargle.com)', url: LINKS.thwargLauncher }],
      },
      {
        title: 'Pick the server, log in and launch',
        text: `Click **Browse Servers** and select **InfiniteLeaftide**. Enter an account name and password, press **Launch**, then create a character. ${ACCOUNT_TEXT}`,
      },
      {
        title: 'Optional: Decal, for plugins and advanced mode',
        text: "Skip this if you do not want plugins. Install the Visual C++ runtime first, then Decal, both to their default folders. Open Decal and let it update, then choose **Add**, **Browse** and pick `ThwargFilter.dll` from your ThwargLauncher folder. In ThwargLauncher's advanced mode you can also add the server by hand:",
        settings: [
          ['Name', SERVER.name],
          ['Address', ADDRESS],
          ['Server type', SERVER.emulator],
          ['Read-only DATs', 'Off'],
          ['Secure logon', 'Off'],
        ],
        links: [
          { label: 'Visual C++ runtime, x86 (Microsoft)', url: LINKS.vcRuntime },
          { label: 'Decal 2.9.8.3 installer (decaldev.com)', url: LINKS.decalInstaller },
        ],
      },
    ],
    plugins: [
      { name: 'Decal', what: 'The framework every other plugin loads through. Install it first.', link: { label: 'decaldev.com', url: LINKS.decal } },
      { name: 'Virindi bundle', what: 'Virindi Tank (combat and navigation), Virindi Views (plugin windows) and friends. virindi.net is no longer active, so the official Virindi installer cannot download the plugins. Ask in our Discord for help.', link: { label: 'Plugin archive (accpp.net)', url: LINKS.pluginList } },
      { name: 'UtilityBelt (Leaftide build)', what: 'Inventory, vendor, salvage and navigation helpers. Use this build, not the standard one: open the newest package and run its installer (.exe).', link: { label: 'Download page (GitLab)', url: LINKS.utilityBelt } },
      { name: 'Mag-Tools', what: 'Item information, trade and combat statistics.', link: { label: 'GitHub', url: LINKS.magTools } },
    ],
    problems: [
      {
        question: 'The game shows a DirectX error when entering the world',
        answer: "At character select press `Alt+Enter` to switch to a window, or set `FullScreen=False` under `[Display]` in `Documents\\Asheron's Call\\UserPreferences.ini`.",
        link: { label: 'More about this error (emulator.ac)', url: LINKS.directXFix },
      },
      {
        question: 'A plugin does not show up',
        answer: 'Open Decal before launching and check the plugin is listed and ticked. Windows often blocks downloaded files: right-click the DLL, choose Properties and tick **Unblock**.',
      },
    ],
  },
  {
    id: 'rynth',
    name: 'Rynth',
    kind: 'retail',
    summary: 'Replaces Decal, VTank and UBService, with its own launcher. You still need the original game and its End of Retail files.',
    about: 'RynthCore runs inside the original game and has its own launcher. Its plugins include RynthAi, which can fight, buff, loot and follow routes for you. Ask in our Discord what is allowed before you automate anything.',
    note: UNTESTED_NOTE,
    download: { label: 'Get Rynth', url: LINKS.rynth },
    discord: AC_NEWSTUFF_DISCORD,
    needs: [
      'A Windows 10 or 11 PC.',
      "The Asheron's Call client with the End of Retail files.",
    ],
    steps: [
      ...GAME_FILE_STEPS,
      {
        title: 'Install RynthCore',
        text: 'Download `RynthCore-Setup.exe` from the Rynth download page and run it. Then check **Runtime > Paths > AC Client Path** points at your game. Plugins are optional and are added on the **Plugins** tab.',
        links: [{ label: 'Rynth download page', url: LINKS.rynth }],
      },
      {
        title: 'Add the server and your account',
        text: `On the **Launcher** tab choose **Add Server** and enter these details, then **Add Account**. ${ACCOUNT_TEXT}`,
        settings: [
          ['Name', SERVER.name],
          ['Address', ADDRESS],
          ['Server type', SERVER.emulator],
        ],
      },
      {
        title: 'Launch',
        text: 'Tick your account under **Launch Targets**, pick its character and press **LAUNCH**.',
      },
    ],
    problems: [
      {
        question: 'Rynth plugins do not load',
        answer: 'Close the game, use **Check for updates**, and check the plugin is ticked on the **Plugins** tab.',
      },
    ],
  },
  {
    id: 'unreal',
    name: 'AC:Unreal',
    kind: 'replacement',
    summary: 'Replaces the game program, ThwargLauncher and Decal. You still need the End of Retail data files.',
    about: 'A new community client built in Unreal Engine. It is a preview that is still being developed, so expect bugs. It does not need ThwargLauncher, Decal or Unreal Engine.',
    download: { label: 'Get AC:Unreal', url: LINKS.acUnreal },
    discord: AC_UNREAL_DISCORD,
    note: UNTESTED_NOTE,
    needs: [
      '64-bit Windows 10 or 11 with DirectX 11.',
      "The Asheron's Call client with the End of Retail files.",
    ],
    steps: [
      ...GAME_FILE_STEPS,
      {
        title: 'Install AC:Unreal',
        text: 'Download **Windows setup** and run it, accepting the Microsoft components it offers. The installer is not signed, so Windows may warn you; the download page publishes checksums to compare.',
        links: [{ label: 'Download AC:Unreal (thwargle.com)', url: LINKS.acUnreal }],
      },
      {
        title: 'Point it at your files and add the server',
        text: 'On the login screen set the DAT folder, then add this server as a custom ACE server (or pick it under **Browse servers**).',
        settings: [
          ['DAT folder', "C:\\Turbine\\Asheron's Call"],
          ['Address', ADDRESS],
          ['Server type', SERVER.emulator],
        ],
      },
      {
        title: 'Add your account and launch',
        text: `${ACCOUNT_TEXT} Press **Launch**, then create a character. Later versions install from **Updates** on the same screen.`,
      },
    ],
  },
  {
    id: 'vitaeum',
    name: 'Vitaeum',
    kind: 'replacement',
    summary: 'Replaces the game program and Decal, on Windows, Linux or macOS. You still need the End of Retail data files.',
    about: "A new client, written from scratch in Rust, for Windows, Linux and macOS. It is still in development, so expect bugs. It uses the game's data files but does not need the original client or Decal.",
    note: UNTESTED_NOTE,
    download: { label: 'Get Vitaeum', url: LINKS.vitaeumReleases },
    discord: AC_NEWSTUFF_DISCORD,
    needs: [
      '64-bit Windows, 64-bit Linux, or macOS.',
      'Graphics from about Intel HD 4000 or GeForce 400-series upwards.',
      'The End of Retail data files.',
    ],
    steps: [
      {
        title: 'Get the End of Retail data files',
        text: 'Download the zip and put its three `.dat` files in a folder of your choice. You can leave out the `acclient.exe` that comes with them. You will point Vitaeum at that folder.',
        downloads: [END_OF_RETAIL_FILES],
        links: [
          { label: 'Step-by-step guide (emulator.ac)', url: LINKS.emulatorGuide },
          { label: "Vitaeum's own site", url: LINKS.vitaeum },
        ],
      },
      {
        title: 'Install the Vitaeum Launcher',
        text: 'Take the file for your system from the releases page: the `.exe` on Windows, the `.AppImage` or `.tar.gz` on Linux, the `.dmg` on macOS. It installs and updates the client. The Windows build is not signed, so Windows may warn about an unknown publisher. On macOS, try to open it once, then use **System Settings > Privacy & Security > Open Anyway**.',
        links: [{ label: 'Vitaeum releases (GitHub)', url: LINKS.vitaeumReleases }],
      },
      {
        title: 'Add the server',
        text: 'On the **Servers** page choose **Add custom server** and enter these details. You can also look for us in its server list.',
        settings: [
          ['Name', SERVER.name],
          ['Address', SERVER.host],
          ['Port', SERVER.port],
          ['Server type', SERVER.emulator],
        ],
      },
      {
        title: 'Add your account and play',
        text: `${ACCOUNT_TEXT} Press **Play**, then create a character.`,
      },
    ],
    problems: [
      {
        question: 'My antivirus blocks Vitaeum (Windows error 225)',
        answer: 'The launcher explains how to allow it. If you are unsure whether to, ask in the Discord first.',
      },
    ],
  },
  {
    id: 'acgodot',
    name: 'ACGodot',
    kind: 'replacement',
    summary: 'A player-written client that replaces the game program, with its own versions of the MelkTank and MelksQB plugins. Expect to need the game data files.',
    about: "A player-written client built on the Godot engine, for Windows and Linux. MelkTank (a Virindi Tank replacement) and MelksQB (quest tracking and travel routes) are made for it. Ask in our Discord what is allowed before you automate anything.",
    note: "ACGodot's public page says little about game files or server setup, and we have not tried it on this server. Follow the README inside the download.",
    download: { label: 'Get ACGodot', url: LINKS.acGodot },
    discord: AC_NEWSTUFF_DISCORD,
    needs: [
      'Windows or Linux.',
      'On Linux: Godot 4.7.2 (.NET version) and the .NET 10 runtime.',
      "The game's data files are very likely needed; the download page does not say.",
    ],
    steps: [
      {
        title: 'Get the End of Retail data files',
        text: "ACGodot's page does not say, but you will very likely need the three `.dat` files in this zip. Its README should say where they go.",
        downloads: [END_OF_RETAIL_FILES],
        links: [{ label: 'Step-by-step guide (emulator.ac)', url: LINKS.emulatorGuide }],
      },
      {
        title: 'Download the client for your system',
        text: 'Take the client zip from the Windows or Linux folder, and read the README inside it. It holds the install steps.',
        links: [
          { label: 'Windows folder (GitHub)', url: LINKS.acGodotWindows },
          { label: 'Linux folder (GitHub)', url: LINKS.acGodotLinux },
        ],
      },
      {
        title: 'Start it',
        text: 'On Windows run `Start ACGodot.bat`, which downloads Godot the first time. On Linux follow the README in the zip.',
      },
      {
        title: 'Add the server and your account',
        text: `Use these server details. ${ACCOUNT_TEXT}`,
        settings: [
          ['Name', SERVER.name],
          ['Address', SERVER.host],
          ['Port', SERVER.port],
          ['Server type', SERVER.emulator],
        ],
      },
    ],
  },
]

/** Problems that happen with any client. */
export const COMMON_PROBLEMS: Problem[] = [
  {
    question: 'It will not connect',
    answer: `Check the address is exactly \`${ADDRESS}\`. Allow the game through your firewall: it uses UDP ports 9000 and 9001. A VPN or strict router can also block it.`,
  },
  {
    question: 'I keep getting disconnected',
    answer: 'Sign in here and open Connection History (if it is in your menu) to see why each session ended, then ask in the Discord.',
  },
]
