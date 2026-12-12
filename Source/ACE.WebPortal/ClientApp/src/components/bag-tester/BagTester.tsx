import BagSandbox from '../t11-guide/BagSandbox'

/** Player tool (signed in): try salvage bags on one of your own T11+ items, or on a rolled sample. Nothing is changed or saved. */
export default function BagTester() {
  return (
    <div className="max-w-5xl mx-auto p-4 sm:p-6 space-y-4">
      <h1 className="text-xl font-black text-white">Salvage Bag Tester</h1>
      <BagSandbox />
    </div>
  )
}
