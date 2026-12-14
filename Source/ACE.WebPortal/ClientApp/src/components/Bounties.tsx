import { useCallback, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { Coins, SlidersHorizontal } from 'lucide-react'
import PageHeader from './common/PageHeader'
import AdminToast, { AdminToastVariant } from './common/AdminToast'
import { useAuthStore } from '../store/useAuthStore'
import BountiesWorkspace from './ZoneControlBounties'
import { isBountyTab, type BountyTab } from './bountyTabs'

/**
 * The Bounties page (2026-12-06, Flawless): kill rewards, bounty items, drop chances, the drop mix, mystery rewards and the
 * bounty History, out of Zone Control into a page of their own. The tab is in the URL (#/bounties/<tab>).
 */
export default function Bounties() {
  const { tab: tabParam } = useParams<{ tab: string }>()
  const navigate = useNavigate()
  const canSeeZoneControl = useAuthStore(s => s.canAccessPage('zone-control'))
  const tab: BountyTab = isBountyTab(tabParam) ? tabParam : 'overview'
  const [toast, setToast] = useState<{ message: string; variant: AdminToastVariant } | null>(null)
  const dismissToast = useCallback(() => setToast(null), [])
  const notify = useCallback((message: string, variant: AdminToastVariant) => setToast({ message, variant }), [])

  return (
    <div className="p-4 md:p-8 h-full flex flex-col min-h-0">
      <PageHeader title="Bounties" icon={Coins}>
        {canSeeZoneControl && <Link to="/zone-control"
          className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-xs font-bold border border-neutral-800 bg-neutral-900/50 text-neutral-300 hover:text-white focus:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60">
          <SlidersHorizontal className="w-3.5 h-3.5" aria-hidden />Zone Control
        </Link>}
      </PageHeader>
      <div className="flex-1 min-h-0 overflow-y-auto custom-scrollbar">
        <BountiesWorkspace
          tab={tab}
          onTab={t => navigate(`/bounties/${t}`)}
          notify={notify}
          // the drop chances are Zone Control stats (bounty_odds): open that stat on the tier's defaults
          onOpenStat={variation => canSeeZoneControl
            ? navigate('/zone-control', { state: { openStat: { variation, stat: 'bounty_odds' } } })
            : notify('That setting is on the Zone Control page, which your account cannot open.', 'warning')}
        />
      </div>
      {toast && <AdminToast message={toast.message} variant={toast.variant} onDismiss={dismissToast} />}
    </div>
  )
}
