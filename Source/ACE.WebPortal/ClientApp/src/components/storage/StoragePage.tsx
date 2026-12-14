import { Archive } from 'lucide-react'
import PageHeader from '../common/PageHeader'
import StorageView from './StorageView'

/** The storage of the logged-in account. */
export default function StoragePage() {
  return (
    <div className="flex-1 flex flex-col min-h-0 bg-neutral-900 text-neutral-100 overflow-y-auto lg:overflow-hidden p-4 lg:p-8 lg:pb-6">
      <PageHeader title="Storage" icon={Archive} className="!mb-4 shrink-0" />
      <StorageView className="flex-none lg:flex-1" />
    </div>
  )
}
