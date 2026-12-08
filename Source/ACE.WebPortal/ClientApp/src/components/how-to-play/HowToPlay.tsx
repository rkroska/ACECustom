import { ReactNode, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { Check, Copy, ExternalLink, MessageCircle, Rocket } from 'lucide-react'
import { copyToClipboard } from '../../utils/clipboard'
import { LINKS, PLUGINS, SERVER } from './content'

/**
 * Public "How to Play" page (#/how-to-play): what a new player needs, in order, from an empty PC to standing in
 * Dereth. Written for phones first, since people often read it there before they get to their PC.
 */
const SECTIONS = [
  { id: 'need', label: 'What you need' },
  { id: 'install', label: 'Install' },
  { id: 'connect', label: 'Connect' },
  { id: 'unreal', label: 'AC:Unreal' },
  { id: 'plugins', label: 'Plugins' },
  { id: 'first', label: 'First steps' },
  { id: 'fix', label: 'Problems' },
  { id: 'links', label: 'Links' },
]

export default function HowToPlay() {
  const scroller = useRef<HTMLDivElement>(null)

  // The portal uses HashRouter, so plain "#id" anchors would be read as routes.
  const jump = (id: string) => scroller.current?.querySelector(`#htp-${id}`)?.scrollIntoView({ behavior: 'smooth', block: 'start' })

  return (
    <div ref={scroller} className="absolute inset-0 bg-neutral-950 text-neutral-200 overflow-y-auto overflow-x-hidden">
      <div className="max-w-3xl mx-auto px-4 md:px-8 py-6 md:py-10 space-y-8">
        <header className="space-y-4">
          <div className="flex items-center gap-3">
            <div className="w-11 h-11 shrink-0 rounded-xl bg-gradient-to-tr from-violet-600 to-rose-500 flex items-center justify-center">
              <Rocket className="w-5 h-5 text-white" />
            </div>
            <div className="min-w-0">
              <h1 className="text-2xl md:text-3xl font-extrabold tracking-tight text-white">How to Play</h1>
              <p className="text-sm text-neutral-400">From a fresh PC to your first character on {SERVER.name}</p>
            </div>
          </div>

          <div className="grid gap-3 sm:grid-cols-[1fr_auto]">
            <div className="bg-neutral-900 border border-neutral-800 rounded-2xl p-4 space-y-2">
              <CopyRow label="Server address" value={SERVER.host} />
              <CopyRow label="Port" value={SERVER.port} />
              <CopyRow label="Launcher format" value={`${SERVER.host}:${SERVER.port}`} />
            </div>
            <ExternalButton href={SERVER.discordUrl} className="bg-violet-600 hover:bg-violet-500 text-white sm:flex-col sm:px-8">
              <MessageCircle className="w-5 h-5" /> Join the Discord
            </ExternalButton>
          </div>
        </header>

        <nav aria-label="On this page" className="sticky top-0 z-10 -mx-4 md:-mx-8 px-4 md:px-8 py-2 bg-neutral-950/95 backdrop-blur border-b border-neutral-800">
          <div className="flex gap-1.5 overflow-x-auto">
            {SECTIONS.map(s => (
              <button key={s.id} onClick={() => jump(s.id)} className="shrink-0 px-3 py-2 rounded-lg text-xs font-bold bg-neutral-900 text-neutral-300 hover:bg-neutral-800 hover:text-white cursor-pointer">
                {s.label}
              </button>
            ))}
          </div>
        </nav>

        <Section id="need" title="What you need">
          <ul className="list-disc pl-5 space-y-1.5">
            <li>A Windows PC for the classic client described here. There is also a newer client, <b>AC:Unreal</b> (see below).</li>
            <li>A few GB of free disk space for the downloads, the game and its data files.</li>
            <li>The Asheron's Call client, updated with the <b>End of Retail</b> data (DAT) files.</li>
            <li><b>ThwargLauncher</b>, which starts the game and points it at this server.</li>
            <li>Optional: <b>Decal</b> and plugins.</li>
          </ul>
        </Section>

        <Section id="install" title="Install, in this order">
          <ol className="space-y-3">
            <Step n={1} title="Install the Asheron's Call client">
              <p>Download the installer from the ACEmulator guide and keep the default install folder. Use its <b>Archive.org</b> link; the other installer links there did not work when we last checked.</p>
              <OutLink href={LINKS.emulatorGuide}>Client download and guide (emulator.ac)</OutLink>
            </Step>
            <Step n={2} title="Add the End of Retail data files">
              <p>
                From the same guide, download the End of Retail files and copy all of them into your Asheron's Call folder
                (usually <Code>C:\Turbine\Asheron's Call</Code>), replacing the old ones. They are named like
                {' '}<Code>client_portal.dat</Code> and <Code>client_cell_1.dat</Code>.
              </p>
              <OutLink href={LINKS.emulatorGuide}>End of Retail files (emulator.ac)</OutLink>
            </Step>
            <Step n={3} title="Install ThwargLauncher">
              <p>Keep the default folder.</p>
              <OutLink href={LINKS.thwargLauncher}>Download ThwargLauncher (thwargle.com)</OutLink>
            </Step>
            <Step n={4} title="Optional: install Decal">
              <p>
                Only needed for plugins. Install the Visual C++ runtime first, then Decal, both to their default folders.
                Open Decal and let it update, then choose <b>Add</b>, <b>Browse</b> and pick <Code>ThwargFilter.dll</Code> from
                your ThwargLauncher folder.
              </p>
              <OutLink href={LINKS.vcRuntime}>Visual C++ runtime, x86 (Microsoft)</OutLink>
              <OutLink href={LINKS.decalInstaller}>Decal 2.9.8.3 installer (decaldev.com)</OutLink>
            </Step>
          </ol>
        </Section>

        <Section id="connect" title="Connect to the server">
          <ol className="space-y-3">
            <Step n={1} title="Add the server in ThwargLauncher">
              <p>Add a new server with these settings:</p>
              <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 bg-neutral-950 border border-neutral-800 rounded-xl p-3">
                <dt className="text-neutral-500">Name</dt><dd className="font-mono break-all">{SERVER.name}</dd>
                <dt className="text-neutral-500">Address</dt><dd className="font-mono break-all">{SERVER.host}:{SERVER.port}</dd>
                <dt className="text-neutral-500">Server type</dt><dd className="font-mono">{SERVER.emulator}</dd>
                <dt className="text-neutral-500">Read-only DATs</dt><dd className="font-mono">Off</dd>
                <dt className="text-neutral-500">Secure logon</dt><dd className="font-mono">Off</dd>
              </dl>
            </Step>
            <Step n={2} title="Pick an account name and password">
              <p>
                Add an account in the launcher with a name and a password you do not use anywhere else. The account is made the
                first time you log in. The same login signs you in to this website.
              </p>
            </Step>
            <Step n={3} title="Launch">
              <p>Tick your account and the server, then press <b>Launch</b>. Create a character and enter the world.</p>
            </Step>
          </ol>
        </Section>

        <Section id="unreal" title="Or: play with AC:Unreal">
          <p>
            AC:Unreal is a new community client built in Unreal Engine. It is a preview that is still being developed, so
            expect bugs. It does not need ThwargLauncher, Decal or Unreal Engine.
          </p>
          <ol className="space-y-3">
            <Step n={1} title="Get the game data files">
              <p>Do steps 1 and 2 of Install above. AC:Unreal reads the same End of Retail files.</p>
            </Step>
            <Step n={2} title="Install AC:Unreal">
              <p>
                Download <b>Windows setup</b> and run it, accepting the Microsoft components it offers. The installer is
                not signed, so Windows may warn you; the download page publishes checksums to compare.
              </p>
              <OutLink href={LINKS.acUnreal}>Download AC:Unreal (thwargle.com)</OutLink>
            </Step>
            <Step n={3} title="Point it at your files and connect">
              <p>
                On the login screen set the DAT folder (usually <Code>C:\Turbine\Asheron's Call</Code>). Add this server as a
                custom ACE server at <Code>{SERVER.host}:{SERVER.port}</Code> or pick it under <b>Browse servers</b>, add your
                account, then press <b>Launch</b>. Later versions install from <b>Updates</b> on the same screen.
              </p>
            </Step>
          </ol>
        </Section>

        <Section id="plugins" title="Plugins">
          <p>These are for the classic client, and none are required. Ask in the Discord what is allowed before you automate anything.</p>
          <ul className="space-y-2">
            {PLUGINS.map(p => (
              <li key={p.name} className="bg-neutral-950 border border-neutral-800 rounded-xl p-3">
                <div className="font-bold text-white">{p.name}</div>
                <div className="text-neutral-400">{p.what}</div>
                <OutLink href={p.url}>{p.linkLabel}</OutLink>
              </li>
            ))}
          </ul>
          <p>
            Windows often blocks downloaded plugin files. If a plugin will not load, right-click the DLL, choose
            Properties and tick <b>Unblock</b>.
          </p>
        </Section>

        <Section id="first" title="Your first steps">
          <ul className="list-disc pl-5 space-y-1.5">
            <li>In the training area, talk to the Society Greeter: walk up with <Code>W</Code> and double-click.</li>
            <li>Sign in here with your game account to see your characters and the leaderboards.</li>
            <li>Read <PortalLink to="/beyond-retail">what is different from retail</PortalLink> and the <PortalLink to="/patch-notes">latest patch notes</PortalLink>.</li>
            <li>When you are ready for more: <PortalLink to="/pets">Pet Guide</PortalLink>, <PortalLink to="/recipes">Recipes</PortalLink>, <PortalLink to="/dressing-room">Dressing Room</PortalLink> and the <PortalLink to="/t11">T11+ Guide</PortalLink>.</li>
          </ul>
        </Section>

        <Section id="fix" title="If something goes wrong">
          <Faq q="The game shows a DirectX error when entering the world">
            At character select press <Code>Alt+Enter</Code> to switch to a window, or set <Code>FullScreen=False</Code> under
            {' '}<Code>[Display]</Code> in <Code>Documents\Asheron's Call\UserPreferences.ini</Code>.
            <OutLink href={LINKS.directXFix}>More about this error (emulator.ac)</OutLink>
          </Faq>
          <Faq q="It will not connect">
            Check the address is exactly <Code>{SERVER.host}:{SERVER.port}</Code>. Allow the game through your firewall: it
            uses UDP ports 9000 and 9001. A VPN or strict router can also block it.
          </Faq>
          <Faq q="I keep getting disconnected">
            Sign in here and open Connection History (if it is in your menu) to see why each session ended, then ask in the Discord.
          </Faq>
          <Faq q="A plugin does not show up">
            Open Decal before launching and check the plugin is listed and ticked, and that its DLL is unblocked.
          </Faq>
        </Section>

        <Section id="links" title="All the links">
          <div className="grid sm:grid-cols-2 gap-x-6 gap-y-1">
            <OutLink href={SERVER.discordUrl}>{SERVER.name} Discord</OutLink>
            <OutLink href={LINKS.emulatorGuide}>ACEmulator how-to-play guide</OutLink>
            <OutLink href={LINKS.thwargLauncher}>ThwargLauncher</OutLink>
            <OutLink href={LINKS.acUnreal}>AC:Unreal</OutLink>
            <OutLink href={LINKS.decal}>Decal</OutLink>
            <OutLink href={LINKS.pluginList}>Plugin archive (accpp.net)</OutLink>
            <OutLink href={LINKS.utilityBelt}>UtilityBelt</OutLink>
          </div>
          <p className="text-neutral-500 text-xs">
            Downloads come from other people's sites. Only install files from the links above or from staff in the Discord.
          </p>
        </Section>
      </div>
    </div>
  )
}

function Section({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section id={`htp-${id}`} className="scroll-mt-16 space-y-3 text-sm leading-relaxed text-neutral-300">
      <h2 className="text-lg md:text-xl font-black text-white tracking-tight">{title}</h2>
      {children}
    </section>
  )
}

function Step({ n, title, children }: { n: number; title: string; children: ReactNode }) {
  return (
    <li className="flex gap-3 bg-neutral-900 border border-neutral-800 rounded-2xl p-4">
      <span className="w-7 h-7 shrink-0 rounded-full bg-violet-600/20 border border-violet-500/40 text-violet-300 text-xs font-black flex items-center justify-center">{n}</span>
      <div className="min-w-0 flex-1 space-y-2">
        <h3 className="font-bold text-white">{title}</h3>
        {children}
      </div>
    </li>
  )
}

function Faq({ q, children }: { q: string; children: ReactNode }) {
  return (
    <details className="bg-neutral-900 border border-neutral-800 rounded-xl">
      <summary className="px-4 py-3 font-bold text-white cursor-pointer">{q}</summary>
      <div className="px-4 pb-4 text-neutral-300">{children}</div>
    </details>
  )
}

function Code({ children }: { children: ReactNode }) {
  return <code className="font-mono text-[12px] bg-neutral-800 rounded px-1 py-0.5 break-all">{children}</code>
}

function OutLink({ href, children }: { href: string; children: ReactNode }) {
  return (
    <a href={href} target="_blank" rel="noopener noreferrer" className="flex items-center gap-1.5 py-1.5 font-semibold text-blue-400 hover:text-blue-300">
      <ExternalLink className="w-3.5 h-3.5 shrink-0" /> <span className="min-w-0">{children}</span>
    </a>
  )
}

function PortalLink({ to, children }: { to: string; children: ReactNode }) {
  return <Link to={to} className="font-semibold text-blue-400 hover:text-blue-300 underline underline-offset-2">{children}</Link>
}

function ExternalButton({ href, className, children }: { href: string; className: string; children: ReactNode }) {
  return (
    <a href={href} target="_blank" rel="noopener noreferrer" className={`flex items-center justify-center gap-2 rounded-2xl px-5 py-3 text-sm font-black ${className}`}>
      {children}
    </a>
  )
}

function CopyRow({ label, value }: { label: string; value: string }) {
  const [state, setState] = useState<'idle' | 'copied' | 'failed'>('idle')
  const copy = async () => {
    setState(await copyToClipboard(value) ? 'copied' : 'failed')
    setTimeout(() => setState('idle'), 2000)
  }
  return (
    <div className="flex items-center gap-3">
      <div className="min-w-0 flex-1">
        <div className="text-[10px] font-bold uppercase tracking-wider text-neutral-500">{label}</div>
        <div className="font-mono text-sm text-white break-all">{value}</div>
      </div>
      <button onClick={copy} aria-label={`Copy ${label}`} className="shrink-0 w-10 h-10 rounded-lg bg-neutral-800 hover:bg-neutral-700 flex items-center justify-center cursor-pointer">
        {state === 'copied' ? <Check className="w-4 h-4 text-green-400" /> : <Copy className="w-4 h-4" />}
      </button>
      <span role="status" className="sr-only">{state === 'copied' ? `${label} copied` : state === 'failed' ? 'Copy failed' : ''}</span>
    </div>
  )
}
