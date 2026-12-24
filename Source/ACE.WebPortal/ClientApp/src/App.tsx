import { useEffect } from 'react'

import { Routes, Route, Navigate, useLocation } from 'react-router-dom'

import WorldViewer from './components/WorldViewer'

import PropertyExplorer from './components/PropertyExplorer'

import LookupTables from './components/LookupTables'

import ServerParams from './components/ServerParams'

import ZoneControl from './components/ZoneControl'
import Bounties from './components/Bounties'
import TieredColosseum from './components/TieredColosseum'

import ServerEvents from './components/ServerEvents'

import ItemSearch from './components/ItemSearch'

import StampSearch from './components/StampSearch'

import LoginPage from './components/LoginPage'
import Dashboard from './components/dashboard/Dashboard'
import ReportPage from './components/feedback/ReportPage'
import FeedbackManage from './components/feedback/FeedbackManage'

import CharacterList from './components/CharacterList'

import CharacterDetail from './components/CharacterDetail'

import Leaderboards from './components/Leaderboards'
import ConnectionHistory from './components/ConnectionHistory'
import BagTester from './components/bag-tester/BagTester'
import StoragePage from './components/storage/StoragePage'

import { useAuthStore } from './store/useAuthStore'

import PlayerList from './components/PlayerList'

import CombatCalculator from './components/CombatCalculator'
import PetBreedingCalculator from './components/PetBreedingCalculator'
import PetGuide from './components/pet-guide/PetGuide'
import RecipeGuide from './components/recipe-guide/RecipeGuide'
import DressingRoomGuide from './components/dressing-room/DressingRoomGuide'
import TierGuide from './components/t11-guide/TierGuide'
import Bonuses from './components/Bonuses'
import BonusesPublic from './components/BonusesPublic'
import BeyondRetail from './components/beyond-retail/BeyondRetail'
import BeyondRetailPublicShell from './components/beyond-retail/BeyondRetailPublicShell'
import HowToPlay from './components/how-to-play/HowToPlay'

import QuestBuilder from './components/quest-builder/QuestBuilder'

import PortalSecurity from './components/PortalSecurity'
import MenuLayout from './components/MenuLayout'

import AuditLog from './components/AuditLog'
import PyrealLedger from './components/PyrealLedger'
import Market from './components/market/Market'
import Economy from './components/Economy'
import KillRates from './components/KillRates'
import DiscordRoles from './components/DiscordRoles'
import PlayerReports from './components/PlayerReports'
import CorpseFinder from './components/CorpseFinder'
import PetNameApprovals from './components/admin/PetNameApprovals'

import MainLayout from './layouts/MainLayout'
import { isPublicPatchNotesPath } from './utils/patchNotesPaths'

import ProtectedRoute from './components/common/ProtectedRoute'

import ModPageFrame from './components/common/ModPageFrame'

import PatchNotesList from './components/patch-notes/PatchNotesList'

import PatchNoteDetail from './components/patch-notes/PatchNoteDetail'

import PatchNotesManage from './components/patch-notes/PatchNotesManage'

import PlayerTools from './components/player-tools/PlayerTools'
import PlayerToolView from './components/player-tools/PlayerToolView'
import PlayerToolsManage from './components/player-tools/PlayerToolsManage'

import { FileCode, Terminal, Activity } from 'lucide-react'



function App() {

  const { isAuthenticated, bootstrap, isPortalDisabled, isBootstrapping } = useAuthStore()

  const location = useLocation()


  useEffect(() => {

    bootstrap()

  }, [bootstrap])



  if (isBootstrapping || isPortalDisabled) {

    const label = isPortalDisabled ? "Portal Disabled" : "Restoring Session...";

    return (

      <div className="min-h-screen bg-neutral-950 flex flex-col items-center justify-center p-8 text-center space-y-6">

        <Activity className="w-10 h-10 text-blue-500 animate-spin opacity-50" />

        <div className="text-[10px] font-black text-neutral-600 uppercase tracking-[0.2em]">{label}</div>

      </div>

    );

  }



  // Lower case: the router matches paths whatever their case, so the guest checks below must too.
  const normalizedPath = (location.pathname.replace(/\/+$/, '') || '/').toLowerCase();

  const isPetGuidePath = normalizedPath === '/pets' || normalizedPath.startsWith('/pets/');

  // The showcase is the page adverts link to: guests get it full width, without the portal sidebar.
  if (!isAuthenticated && normalizedPath === '/beyond-retail') {
    return (
      <BeyondRetailPublicShell>
        <BeyondRetail />
      </BeyondRetailPublicShell>
    );
  }

  // Player Tools: guests see the tools open to everyone. Managing them needs a login, so that page goes to sign-in.
  const isPlayerToolsPath = normalizedPath === '/tools' || (normalizedPath.startsWith('/tools/') && normalizedPath !== '/tools/manage');

  // Pages from server mods: guests see the public ones (the server only lists what this login may see).
  const isModPagePath = normalizedPath.startsWith('/mod/');

  const isRecipesPath = normalizedPath === '/recipes' || normalizedPath.startsWith('/recipes/');
  const isPatchNotesPath = isPublicPatchNotesPath(normalizedPath);

  const isGuestPage = ['/how-to-play', '/map', '/pet-breeding', '/dressing-room', '/t11', '/active-bonuses'].includes(normalizedPath);

  if (!isAuthenticated && (isGuestPage || isRecipesPath || isPatchNotesPath || isModPagePath || isPetGuidePath || isPlayerToolsPath)) {
    return (
      <MainLayout>
        <Routes>
          <Route path="/how-to-play" element={<HowToPlay />} />
          <Route path="/patch-notes" element={<PatchNotesList />} />
          <Route path="/patch-notes/:slug" element={<PatchNoteDetail />} />
          <Route path="/patch-notes/*" element={<Navigate to="/patch-notes" replace />} />
          <Route path="/recipes/:wcid?" element={<RecipeGuide />} />
          <Route path="/recipes/*" element={<Navigate to="/recipes" replace />} />
          <Route path="/map" element={
            <div className="w-full h-full bg-neutral-950"><WorldViewer /></div>
          } />
          <Route path="/pet-breeding" element={<PetBreedingCalculator />} />
        <Route path="/pets/:section?" element={<PetGuide />} />
          <Route path="/tools" element={<PlayerTools />} />
          <Route path="/tools/:id" element={<PlayerToolView />} />
          <Route path="/dressing-room" element={<DressingRoomGuide />} />
          <Route path="/t11" element={<TierGuide />} />
          <Route path="/active-bonuses" element={<BonusesPublic />} />
          <Route path="/mod/:mod/:key" element={<ModPageFrame />} />
          <Route path="*" element={<Navigate to="/map" replace />} />
        </Routes>
      </MainLayout>
    );
  }

  if (!isAuthenticated) {
    return <LoginPage />
  }



  return (

    <MainLayout>

      <Routes>

        <Route path="/" element={<Navigate to="/dashboard" replace />} />
        <Route path="/mod/:mod/:key" element={<ModPageFrame />} />



        <Route path="/patch-notes/manage" element={
          <ProtectedRoute pageKey="patch-notes-admin">
            <PatchNotesManage />
          </ProtectedRoute>
        } />

        <Route path="/patch-notes" element={<PatchNotesList />} />

        <Route path="/patch-notes/:slug" element={<PatchNoteDetail />} />



        <Route path="/market" element={
          <ProtectedRoute pageKey="market">
            <Market />
          </ProtectedRoute>
        } />

        <Route path="/market/listing/:id" element={
          <ProtectedRoute pageKey="market">
            <Market />
          </ProtectedRoute>
        } />

        <Route path="/dashboard" element={<Dashboard />} />

        <Route path="/feedback" element={<ReportPage />} />

        <Route path="/feedback/manage" element={
          <ProtectedRoute pageKey="feedback-admin">
            <FeedbackManage />
          </ProtectedRoute>
        } />

        <Route path="/characters" element={

          <ProtectedRoute pageKey="characters">

            <CharacterList />

          </ProtectedRoute>

        } />

        <Route path="/characters/:guid/:tab?" element={

          <ProtectedRoute pageKey="characters">

            <CharacterDetail />

          </ProtectedRoute>

        } />



        <Route path="/leaderboards" element={

          <ProtectedRoute pageKey="leaderboards">

            <Leaderboards />

          </ProtectedRoute>

        } />



        <Route path="/connection-history" element={
          <ProtectedRoute pageKey="connection-history">
            <ConnectionHistory />
          </ProtectedRoute>
        } />

        <Route path="/storage" element={
          <ProtectedRoute pageKey="storage">
            <StoragePage />
          </ProtectedRoute>
        } />

        <Route path="/bag-tester" element={
          <ProtectedRoute pageKey="bag-tester">
            <BagTester />
          </ProtectedRoute>
        } />

        <Route path="/players" element={

          <ProtectedRoute pageKey="players">

            <PlayerList />

          </ProtectedRoute>

        } />

        <Route path="/players/:guid/:tab?" element={

          <ProtectedRoute pageKey="players">

            <CharacterDetail />

          </ProtectedRoute>

        } />



        <Route path="/audit" element={

          <ProtectedRoute pageKey="audit-log">

            <AuditLog />

          </ProtectedRoute>

        } />

        <Route path="/audit/pyreals/:kind?/:id?" element={
          <ProtectedRoute pageKey="pyreal-ledger">
            <PyrealLedger />
          </ProtectedRoute>
        } />

        <Route path="/audit/economy/:currency?" element={
          <ProtectedRoute pageKey="economy">
            <Economy />
          </ProtectedRoute>
        } />

        <Route path="/audit/kill-rates" element={
          <ProtectedRoute pageKey="kill-rates">
            <KillRates />
          </ProtectedRoute>
        } />

        <Route path="/corpse-finder" element={

          <ProtectedRoute pageKey="corpse-finder">

            <CorpseFinder />

          </ProtectedRoute>

        } />

        <Route path="/pet-names" element={

          <ProtectedRoute pageKey="pet-naming">

            <PetNameApprovals />

          </ProtectedRoute>

        } />



        <Route path="/map" element={

          <ProtectedRoute pageKey="map">

            <div className="w-full h-full bg-neutral-950"><WorldViewer /></div>

          </ProtectedRoute>

        } />



        <Route path="/properties" element={

          <ProtectedRoute pageKey="properties">

            <PropertyExplorer navigateToEnum={(name) => window.location.hash = `#/lookup?enum=${name}`} />

          </ProtectedRoute>

        } />



        <Route path="/lookup" element={

          <ProtectedRoute pageKey="lookup">

            <LookupTables />

          </ProtectedRoute>

        } />



        <Route path="/params" element={

          <ProtectedRoute pageKey="params">

            <ServerParams />

          </ProtectedRoute>

        } />



        <Route path="/bounties" element={<ProtectedRoute pageKey="bounties"><Bounties /></ProtectedRoute>} />
        <Route path="/bounties/:tab" element={<ProtectedRoute pageKey="bounties"><Bounties /></ProtectedRoute>} />
        <Route path="/tiered-colosseum" element={
          <ProtectedRoute pageKey="tiered-colosseum">
            <TieredColosseum />
          </ProtectedRoute>
        } />

        <Route path="/zone-control" element={

          <ProtectedRoute pageKey="zone-control">

            <ZoneControl />

          </ProtectedRoute>

        } />



        <Route path="/events" element={

          <ProtectedRoute pageKey="events">

            <ServerEvents />

          </ProtectedRoute>

        } />



        <Route path="/items" element={

          <ProtectedRoute pageKey="items">

            <ItemSearch />

          </ProtectedRoute>

        } />



        <Route path="/stamps" element={

          <ProtectedRoute pageKey="stamps">

            <StampSearch />

          </ProtectedRoute>

        } />



        <Route path="/combat-calculator" element={

          <ProtectedRoute pageKey="combat-calculator">

            <CombatCalculator />

          </ProtectedRoute>

        } />

        <Route path="/pets/:section?" element={
          <ProtectedRoute pageKey="pet-guide">
            <PetGuide />
          </ProtectedRoute>
        } />

        <Route path="/tools" element={
          <ProtectedRoute pageKey="player-tools">
            <PlayerTools />
          </ProtectedRoute>
        } />

        <Route path="/tools/manage" element={
          <ProtectedRoute pageKey="player-tools-admin">
            <PlayerToolsManage />
          </ProtectedRoute>
        } />

        <Route path="/tools/:id" element={
          <ProtectedRoute pageKey="player-tools">
            <PlayerToolView />
          </ProtectedRoute>
        } />

        <Route path="/active-bonuses" element={
          <ProtectedRoute pageKey="active-bonuses">
            <BonusesPublic />
          </ProtectedRoute>
        } />

        <Route path="/bonuses" element={
          <ProtectedRoute pageKey="bonuses">
            <Bonuses />
          </ProtectedRoute>
        } />

        <Route path="/beyond-retail" element={<BeyondRetail />} />
        <Route path="/how-to-play" element={<HowToPlay />} />

        <Route path="/t11" element={<TierGuide />} />
        <Route path="/recipes/:wcid?" element={<RecipeGuide />} />

        <Route path="/dressing-room" element={
          <ProtectedRoute pageKey="dressing-room">
            <DressingRoomGuide />
          </ProtectedRoute>
        } />

        <Route path="/pet-breeding" element={

          <ProtectedRoute pageKey="pet-breeding">

            <PetBreedingCalculator />

          </ProtectedRoute>

        } />



        <Route path="/quest-builder" element={

          <ProtectedRoute pageKey="quest-builder">

            <QuestBuilder />

          </ProtectedRoute>

        } />



        <Route path="/portal-security" element={

          <ProtectedRoute pageKey="portal-security">

            <PortalSecurity />

          </ProtectedRoute>

        } />

        <Route path="/discord-roles" element={
          <ProtectedRoute pageKey="discord-roles">
            <DiscordRoles />
          </ProtectedRoute>
        } />

        <Route path="/player-reports" element={
          <ProtectedRoute pageKey="player-reports">
            <PlayerReports />
          </ProtectedRoute>
        } />



        <Route path="/menu-layout" element={
          <ProtectedRoute pageKey="menu-layout">
            <MenuLayout />
          </ProtectedRoute>
        } />

        <Route path="/weenie" element={

          <ProtectedRoute pageKey="weenie">

            <ConstructionPlaceholder icon={<FileCode className="w-8 h-8" />} label="Weenie Editor" />

          </ProtectedRoute>

        } />



        <Route path="/console" element={

          <ProtectedRoute pageKey="console">

            <ConstructionPlaceholder icon={<Terminal className="w-8 h-8" />} label="Console" />

          </ProtectedRoute>

        } />

        <Route path="*" element={<Navigate to="/dashboard" replace />} />

      </Routes>

    </MainLayout>

  )

}



function ConstructionPlaceholder({ icon, label }: { icon: React.ReactNode, label: string }) {

  return (

    <div className="absolute inset-0 bg-neutral-900 flex flex-col items-center justify-center space-y-4">

      <div className="w-16 h-16 rounded-2xl bg-neutral-800 flex items-center justify-center text-neutral-600 border border-neutral-700/50">

        {icon}

      </div>

      <div className="text-neutral-500 text-sm font-medium uppercase tracking-widest">

        {label} Under Construction

      </div>

      <p className="text-neutral-600 text-xs px-12 text-center max-w-sm leading-relaxed">

        This module is currently being finalized. Management tools for this section will be live soon.

      </p>

    </div>

  )

}



export default App;


