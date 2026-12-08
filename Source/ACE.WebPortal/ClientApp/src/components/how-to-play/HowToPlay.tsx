import { Fragment, ReactNode, useEffect, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { Check, Copy, Download, ExternalLink, MessageCircle, Rocket } from 'lucide-react'
import { copyToClipboard } from '../../utils/clipboard'
import { CLIENTS, CLIENT_KINDS, COMMON_PROBLEMS, SERVER } from './content'

/**
 * Public "How to Play" page (#/how-to-play): the server details and our Discord, which are the same for everyone,
 * then a client picker that shows only that client's download, Discord and setup steps. The clients are data in
 * content.ts. Written for phones first, since people often read it there before they get to their PC.
 */
export default function HowToPlay() {
  // The chosen client is in the address, so a link to one client's steps can be shared.
  const [params, setParams] = useSearchParams()
  const client = CLIENTS.find(c => c.id === params.get('client')) ?? CLIENTS[0]

  return (
    <div className="absolute inset-0 bg-neutral-950 text-neutral-200 overflow-y-auto overflow-x-hidden">
      <div className="max-w-3xl mx-auto px-4 md:px-8 py-6 md:py-10 space-y-8">
        <header className="space-y-4">
          <div className="flex items-center gap-3">
            <div className="w-11 h-11 shrink-0 rounded-xl bg-gradient-to-tr from-violet-600 to-rose-500 flex items-center justify-center">
              <Rocket className="w-5 h-5 text-white" />
            </div>
            <div className="min-w-0">
              <h1 className="text-2xl md:text-3xl font-extrabold tracking-tight text-white">How to Play</h1>
              <p className="text-sm text-neutral-400">Join {SERVER.name}: our server details, then pick your client</p>
            </div>
          </div>

          <div className="grid gap-3 sm:grid-cols-[1fr_auto]">
            <div className="bg-neutral-900 border border-neutral-800 rounded-2xl p-4 space-y-2">
              <CopyRow label="Server address" value={SERVER.host} />
              <CopyRow label="Port" value={SERVER.port} />
              <CopyRow label="Launcher format" value={`${SERVER.host}:${SERVER.port}`} />
            </div>
            <ExternalButton href={SERVER.discordUrl} className="bg-violet-600 hover:bg-violet-500 text-white text-center sm:flex-col sm:max-w-48">
              <MessageCircle className="w-5 h-5 shrink-0" /> Join the {SERVER.name} Discord
            </ExternalButton>
          </div>
        </header>

        <Section title="1. Choose your client">
          {CLIENT_KINDS.map(group => (
            <div key={group.kind} className="space-y-2">
              <h3 className="font-bold text-white">{group.title}</h3>
              <p className="text-neutral-400">{group.text}</p>
              <div className="grid gap-3 sm:grid-cols-2">
                {CLIENTS.filter(c => c.kind === group.kind).map(c => (
                  <button
                    key={c.id}
                    type="button"
                    onClick={() => setParams({ client: c.id }, { replace: true })}
                    aria-pressed={c.id === client.id}
                    className={`flex flex-col text-left rounded-2xl border p-4 cursor-pointer ${c.id === client.id ? 'border-violet-500 bg-violet-600/15' : 'border-neutral-800 bg-neutral-900 hover:border-neutral-600'}`}
                  >
                    <span className="w-full flex items-center justify-between gap-2 font-black text-white">
                      {c.name}
                      {c.id === client.id && <Check className="w-4 h-4 shrink-0 text-violet-300" />}
                    </span>
                    <span className="mt-1 text-neutral-400">{c.summary}</span>
                  </button>
                ))}
              </div>
            </div>
          ))}
        </Section>

        <Section title={`2. Set up: ${client.name}`}>
          <div className="bg-neutral-900 border border-neutral-800 rounded-2xl p-4 space-y-3">
            <p><Rich text={client.about} /></p>
            <ul className="list-disc pl-5 space-y-1">
              {client.needs.map(n => <li key={n}><Rich text={n} /></li>)}
            </ul>
            <div className="flex flex-col sm:flex-row gap-2">
              <ExternalButton href={client.download.url} className="bg-blue-600 hover:bg-blue-500 text-white">
                <Download className="w-4 h-4 shrink-0" /> {client.download.label}
              </ExternalButton>
              {client.discord && (
                <ExternalButton href={client.discord.url} className="bg-neutral-800 hover:bg-neutral-700 text-white">
                  <MessageCircle className="w-4 h-4 shrink-0" /> {client.discord.name}
                </ExternalButton>
              )}
            </div>
            <p className="text-xs text-neutral-500">
              {client.discord
                ? `${client.discord.name} is a Discord for help with this client. For anything about our server, use our Discord above.`
                : 'For help, use our Discord above.'}
            </p>
          </div>

          {client.note && (
            <p className="rounded-xl border border-amber-500/30 bg-amber-500/10 px-4 py-3 text-amber-200">{client.note}</p>
          )}

          <ol className="space-y-3">
            {client.steps.map((step, i) => (
              <li key={`${client.id}/${step.title}`} className="flex gap-3 bg-neutral-900 border border-neutral-800 rounded-2xl p-4">
                <span className="w-7 h-7 shrink-0 rounded-full bg-violet-600/20 border border-violet-500/40 text-violet-300 text-xs font-black flex items-center justify-center">{i + 1}</span>
                <div className="min-w-0 flex-1 space-y-2">
                  <h3 className="font-bold text-white">{step.title}</h3>
                  <p><Rich text={step.text} /></p>
                  {step.settings && (
                    <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 bg-neutral-950 border border-neutral-800 rounded-xl p-3">
                      {step.settings.map(([name, value]) => (
                        <Fragment key={name}>
                          <dt className="text-neutral-500">{name}</dt>
                          <dd className="font-mono break-all">{value}</dd>
                        </Fragment>
                      ))}
                    </dl>
                  )}
                  {step.downloads?.map(d => (
                    <div key={d.url} className="space-y-1">
                      <ExternalButton href={d.url} className="bg-blue-600 hover:bg-blue-500 text-white">
                        <Download className="w-4 h-4 shrink-0" /> {d.label}
                      </ExternalButton>
                      <p className="text-xs text-neutral-500">{d.host}</p>
                    </div>
                  ))}
                  {step.links?.map(l => <OutLink key={l.label} href={l.url}>{l.label}</OutLink>)}
                </div>
              </li>
            ))}
          </ol>
        </Section>

        {client.plugins && (
          <Section title="Plugins (optional)">
            <p>None are required. Ask in our Discord what is allowed before you automate anything.</p>
            <ul className="grid gap-2 sm:grid-cols-2">
              {client.plugins.map(p => (
                <li key={p.name} className="bg-neutral-900 border border-neutral-800 rounded-xl p-3">
                  <div className="font-bold text-white">{p.name}</div>
                  <div className="text-neutral-400">{p.what}</div>
                  <OutLink href={p.link.url}>{p.link.label}</OutLink>
                </li>
              ))}
            </ul>
          </Section>
        )}

        <Section title="If something goes wrong">
          {[...(client.problems ?? []), ...COMMON_PROBLEMS].map(p => (
            <details key={p.question} className="bg-neutral-900 border border-neutral-800 rounded-xl">
              <summary className="px-4 py-3 font-bold text-white cursor-pointer">{p.question}</summary>
              <div className="px-4 pb-4">
                <Rich text={p.answer} />
                {p.link && <OutLink href={p.link.url}>{p.link.label}</OutLink>}
              </div>
            </details>
          ))}
        </Section>

        <Section title="Your first steps">
          <ul className="list-disc pl-5 space-y-1.5">
            <li>In the training area, talk to the Society Greeter: walk up with <Code>W</Code> and double-click.</li>
            <li>Sign in here with your game account to see your characters and the leaderboards.</li>
            <li>Read <PortalLink to="/beyond-retail">what is different from retail</PortalLink> and the <PortalLink to="/patch-notes">latest patch notes</PortalLink>.</li>
            <li>When you are ready for more: <PortalLink to="/pets">Pet Guide</PortalLink>, <PortalLink to="/recipes">Recipes</PortalLink>, <PortalLink to="/dressing-room">Dressing Room</PortalLink> and the <PortalLink to="/t11">T11+ Guide</PortalLink>.</li>
          </ul>
        </Section>

        <p className="text-neutral-500 text-xs">
          Downloads come from other people's sites. Only install files from the links above or from staff in our Discord.
        </p>
      </div>
    </div>
  )
}

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="space-y-3 text-sm leading-relaxed text-neutral-300">
      <h2 className="text-lg md:text-xl font-black text-white tracking-tight">{title}</h2>
      {children}
    </section>
  )
}

/** Text from content.ts: **double stars** are bold, `backticks` are code. */
function Rich({ text }: { text: string }) {
  return (
    <>
      {text.split(/(\*\*[^*]+\*\*|`[^`]+`)/).map((part, i) => {
        if (part.startsWith('**') && part.endsWith('**')) return <b key={i}>{part.slice(2, -2)}</b>
        if (part.startsWith('`') && part.endsWith('`')) return <Code key={i}>{part.slice(1, -1)}</Code>
        return part
      })}
    </>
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
  const reset = useRef<number>(undefined)
  useEffect(() => () => window.clearTimeout(reset.current), [])
  const copy = async () => {
    const ok = await copyToClipboard(value)
    window.clearTimeout(reset.current)
    setState(ok ? 'copied' : 'failed')
    reset.current = window.setTimeout(() => setState('idle'), ok ? 2000 : 5000)
  }
  return (
    <div className="flex items-center gap-3">
      <div className="min-w-0 flex-1">
        <div className="text-[10px] font-bold uppercase tracking-wider text-neutral-500">{label}</div>
        <div className="font-mono text-sm text-white break-all select-all">{value}</div>
        {state === 'failed' && <div className="text-xs text-red-400">Could not copy. Select the text and copy it yourself.</div>}
      </div>
      <button onClick={copy} aria-label={`Copy ${label}`} className="shrink-0 w-10 h-10 rounded-lg bg-neutral-800 hover:bg-neutral-700 flex items-center justify-center cursor-pointer">
        {state === 'copied' ? <Check className="w-4 h-4 text-green-400" /> : <Copy className="w-4 h-4" />}
      </button>
      <span role="status" className="sr-only">{state === 'copied' ? `${label} copied` : state === 'failed' ? 'Copy failed' : ''}</span>
    </div>
  )
}
