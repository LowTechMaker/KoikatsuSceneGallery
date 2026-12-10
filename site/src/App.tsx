import { useEffect, useState } from 'react';
import { ArrowLeft, Cpu } from 'lucide-react';
import { Navbar, type SitePage } from './components/Navbar';
import {
  ArchitectureSection,
  type ArchitectureMode,
} from './components/sections/ArchitectureSection';
import { ChallengesSection } from './components/sections/ChallengesSection';
import { FeatureFlowPage } from './components/sections/FeatureFlowPage';
import { FeaturesSection } from './components/sections/FeaturesSection';
import { FlowchartSection } from './components/sections/FlowchartSection';
import { FunctionalArchitectureSection } from './components/sections/FunctionalArchitectureSection';
import { HeroOverviewSection } from './components/sections/HeroOverviewSection';
import { RepoFooterSection } from './components/sections/RepoFooterSection';
import { TechStackSection } from './components/sections/TechStackSection';
import { LocaleProvider, useLocale } from './context/LocaleContext';
import { ThemeProvider } from './context/ThemeContext';
import { ARCH_NODES, DATA_FLOWS } from './data/architecture';
import { FEATURE_SLOTS } from './data/slots';

function parsePageFromHash(): SitePage {
  if (typeof window === 'undefined') return 'home';
  const normalized = window.location.hash.replace(/^#\/?/, '').split(/[?#]/)[0].toLowerCase();
  if (normalized === 'architecture') return 'architecture';
  if (normalized === 'features') return 'features';
  return 'home';
}

function EngineeringPageBanner({ onBackHome }: { onBackHome: () => void }) {
  const { locale } = useLocale();

  return (
    <div className="border-b border-slate-200/80 bg-slate-100/70 py-10 dark:border-slate-800/80 dark:bg-slate-900/50">
      <div className="mx-auto max-w-6xl px-4 sm:px-6">
        <button
          type="button"
          onClick={onBackHome}
          className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs font-medium text-slate-600 transition hover:border-slate-300 hover:text-slate-950 dark:border-slate-800 dark:bg-slate-950 dark:text-slate-300 dark:hover:border-slate-700 dark:hover:text-white"
        >
          <ArrowLeft className="h-3.5 w-3.5" />
          <span>{locale === 'zh-Hant' ? '返回產品首頁' : 'Back to Product Home'}</span>
        </button>

        <div className="mt-5 flex items-center gap-2 font-mono text-xs font-semibold uppercase tracking-widest text-sky-600 dark:text-sky-400">
          <Cpu className="h-3.5 w-3.5" />
          <span>{locale === 'zh-Hant' ? '工程技術深度頁' : 'Engineering Deep Dive'}</span>
        </div>
        <h1 className="mt-2 text-3xl font-bold tracking-tight text-slate-950 sm:text-4xl dark:text-white">
          {locale === 'zh-Hant'
            ? '系統分層架構、端到端流程圖與技術棧'
            : 'System Architecture, Flowchart & Tech Stack'}
        </h1>
        <p className="mt-2 max-w-2xl text-sm text-slate-600 dark:text-slate-400">
          {locale === 'zh-Hant'
            ? '深入檢視 WinUI 3 與純 net10.0 核心庫的邊界設計、三萬張卡片掃描與縮圖排程流程、ADR-005 插件隔離平台與核心技術選型。'
            : 'Explore the boundary between WinUI 3 and pure net10.0 Core, the 30k+ scan and thumbnail pipeline, the ADR-005 plugin platform, and core tooling.'}
        </p>
      </div>
    </div>
  );
}

function SiteLayout() {
  const [currentPage, setCurrentPage] = useState<SitePage>(parsePageFromHash);
  const [activeFeatureId, setActiveFeatureId] = useState<string>(FEATURE_SLOTS[0].id);
  const [linkedFeatureId, setLinkedFeatureId] = useState<string | null>(null);
  const [archMode, setArchMode] = useState<ArchitectureMode>('architecture');
  const [selectedNodeId, setSelectedNodeId] = useState<string>(ARCH_NODES[0].id);
  const [activeFlowId, setActiveFlowId] = useState<string>(DATA_FLOWS[0].id);
  const [activeStepIndex, setActiveStepIndex] = useState<number>(0);

  useEffect(() => {
    const syncFromHash = () => {
      setCurrentPage(parsePageFromHash());
    };
    window.addEventListener('hashchange', syncFromHash);
    window.addEventListener('popstate', syncFromHash);
    return () => {
      window.removeEventListener('hashchange', syncFromHash);
      window.removeEventListener('popstate', syncFromHash);
    };
  }, []);

  const navigatePage = (page: SitePage, sectionId?: string) => {
    const targetHash =
      page === 'architecture' ? '#/architecture' : page === 'features' ? '#/features' : '#/';
    const isPageChanged = page !== currentPage;

    if (window.location.hash !== targetHash) {
      window.history.pushState(null, '', targetHash);
    }
    setCurrentPage(page);

    if (sectionId) {
      window.setTimeout(() => {
        document.getElementById(sectionId)?.scrollIntoView({ behavior: 'smooth' });
      }, isPageChanged ? 60 : 0);
    } else if (isPageChanged) {
      window.scrollTo(0, 0);
    } else {
      window.scrollTo({ top: 0, behavior: 'smooth' });
    }
  };

  const handleSelectFeature = (featureId: string) => {
    setActiveFeatureId(featureId);
    const slot = FEATURE_SLOTS.find((f) => f.id === featureId);
    if (slot) {
      setLinkedFeatureId(featureId);
      if (slot.linkedNodeIds[0]) {
        setSelectedNodeId(slot.linkedNodeIds[0]);
      }
      if (slot.linkedFlowId) {
        setActiveFlowId(slot.linkedFlowId);
        setActiveStepIndex(0);
      }
    }
  };

  const handleInspectInArchitecture = (featureId: string) => {
    handleSelectFeature(featureId);
    setArchMode('architecture');
    navigatePage('architecture', 'architecture');
  };

  const handleExploreEngineering = (nodeId?: string) => {
    setLinkedFeatureId(null);
    if (nodeId) {
      setSelectedNodeId(nodeId);
    }
    setArchMode('architecture');
    navigatePage('architecture', nodeId ? 'architecture' : undefined);
  };

  const handleJumpToArchitecture = (nodeId: string) => {
    setSelectedNodeId(nodeId);
    setArchMode('architecture');
    document.getElementById('architecture')?.scrollIntoView({ behavior: 'smooth' });
  };

  return (
    <div className="min-h-screen bg-slate-50 text-slate-900 dark:bg-slate-950 dark:text-slate-100">
      <Navbar currentPage={currentPage} onNavigatePage={navigatePage} />

      {currentPage === 'home' ? (
        <main>
          <HeroOverviewSection />
          <FeaturesSection
            activeFeatureId={activeFeatureId}
            onSelectFeature={handleSelectFeature}
            onInspectInArchitecture={handleInspectInArchitecture}
          />
          <FunctionalArchitectureSection onExploreEngineering={handleExploreEngineering} />
          <RepoFooterSection sectionCode="04" onNavigatePage={navigatePage} />
        </main>
      ) : currentPage === 'features' ? (
        <main>
          <FeatureFlowPage
            onBackHome={() => navigatePage('home')}
            onInspectArchitecture={handleExploreEngineering}
          />
          <RepoFooterSection sectionCode="03" onNavigatePage={navigatePage} />
        </main>
      ) : (
        <main>
          <EngineeringPageBanner onBackHome={() => navigatePage('home')} />
          <ArchitectureSection
            sectionCode="01"
            mode={archMode}
            onModeChange={setArchMode}
            selectedNodeId={selectedNodeId}
            onSelectNode={setSelectedNodeId}
            activeFlowId={activeFlowId}
            onSelectFlow={setActiveFlowId}
            activeStepIndex={activeStepIndex}
            onSelectStepIndex={setActiveStepIndex}
            linkedFeatureId={linkedFeatureId}
            onClearLinkedFeature={() => setLinkedFeatureId(null)}
          />
          <FlowchartSection
            sectionCode="02"
            selectedNodeId={selectedNodeId}
            onSelectNode={setSelectedNodeId}
            onJumpToArchitecture={handleJumpToArchitecture}
            linkedFeatureId={linkedFeatureId}
            onClearLinkedFeature={() => setLinkedFeatureId(null)}
          />
          <TechStackSection sectionCode="03" />
          <ChallengesSection sectionCode="04" />
          <RepoFooterSection sectionCode="05" onNavigatePage={navigatePage} />
        </main>
      )}
    </div>
  );
}

export default function App() {
  return (
    <ThemeProvider>
      <LocaleProvider>
        <SiteLayout />
      </LocaleProvider>
    </ThemeProvider>
  );
}
