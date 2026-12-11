import { useState } from 'react';
import {
  ArrowLeft,
  ArrowUpRight,
  Layers,
  Workflow,
} from 'lucide-react';
import { useLocale } from '../../context/LocaleContext';
import { useTheme } from '../../context/ThemeContext';
import {
  FEATURE_FLOW_NODES,
  type FeatureFlowNode,
} from '../../data/featureFlow';

interface FeatureFlowPageProps {
  onBackHome: () => void;
  onInspectArchitecture: (nodeId?: string) => void;
}

interface NodePos {
  id: string;
  x: number;
  y: number;
}

const VIEW_W = 1160;
const VIEW_H = 440;
const BOX_W = 304;
const BOX_H = 74;

/** 3-column × 3-row balanced workflow layout inside 3 stage swimlanes */
const NODE_POSITIONS: NodePos[] = [
  // Stage 1: Intake (Left column)
  { id: 'flow-plugins', x: 196, y: 112 },
  { id: 'flow-import-drop', x: 196, y: 224 },
  { id: 'flow-import-review', x: 196, y: 336 },

  // Stage 2: Organize & Discover (Center column)
  { id: 'flow-gallery', x: 580, y: 112 },
  { id: 'flow-authors-tags', x: 580, y: 224 },
  { id: 'flow-discovery', x: 580, y: 336 },

  // Stage 3: Check & Play (Right column)
  { id: 'flow-card-viewer', x: 964, y: 112 },
  { id: 'flow-launcher', x: 964, y: 224 },
  { id: 'flow-analytics-mods', x: 964, y: 336 },
];

const FLOW_EDGES: { id: string; from: string; to: string; path: string; dashed?: boolean }[] = [
  // Stage 1 vertical
  { id: 'e-1-2', from: 'flow-plugins', to: 'flow-import-drop', path: 'M 196 149 L 196 187' },
  { id: 'e-2-3', from: 'flow-import-drop', to: 'flow-import-review', path: 'M 196 261 L 196 299' },

  // Stage 1 -> Stage 2
  {
    id: 'e-3-4',
    from: 'flow-import-review',
    to: 'flow-gallery',
    path: 'M 348 336 L 388 336 L 388 112 L 428 112',
  },

  // Stage 2 vertical & cross-discovery
  { id: 'e-4-5', from: 'flow-gallery', to: 'flow-authors-tags', path: 'M 580 149 L 580 187' },
  { id: 'e-5-6', from: 'flow-authors-tags', to: 'flow-discovery', path: 'M 580 261 L 580 299' },

  // Stage 2 -> Stage 3 (Gallery / Authors / Discovery -> Card Viewer)
  {
    id: 'e-4-7',
    from: 'flow-gallery',
    to: 'flow-card-viewer',
    path: 'M 732 112 L 812 112',
  },
  {
    id: 'e-6-7',
    from: 'flow-discovery',
    to: 'flow-card-viewer',
    path: 'M 732 336 L 772 336 L 772 112 L 812 112',
    dashed: true,
  },

  // Stage 3 vertical
  { id: 'e-7-8', from: 'flow-card-viewer', to: 'flow-launcher', path: 'M 964 149 L 964 187' },
  { id: 'e-8-9', from: 'flow-launcher', to: 'flow-analytics-mods', path: 'M 964 261 L 964 299' },
];

const STAGE_STYLE: Record<
  FeatureFlowNode['stage'],
  { fill: string; selected: string; badge: string; dot: string }
> = {
  intake: {
    fill: 'fill-amber-50/95 stroke-amber-400/80 dark:fill-amber-950/65 dark:stroke-amber-500/70',
    selected: 'fill-amber-100 stroke-amber-600 dark:fill-amber-900/85 dark:stroke-amber-400',
    badge: 'bg-amber-500/10 text-amber-700 dark:bg-amber-400/15 dark:text-amber-300',
    dot: 'fill-amber-500 dark:fill-amber-400',
  },
  organize: {
    fill: 'fill-sky-50/95 stroke-sky-400/80 dark:fill-sky-950/65 dark:stroke-sky-500/70',
    selected: 'fill-sky-100 stroke-sky-600 dark:fill-sky-900/85 dark:stroke-sky-400',
    badge: 'bg-sky-500/10 text-sky-700 dark:bg-sky-400/15 dark:text-sky-300',
    dot: 'fill-sky-500 dark:fill-sky-400',
  },
  play: {
    fill: 'fill-emerald-50/95 stroke-emerald-400/80 dark:fill-emerald-950/65 dark:stroke-emerald-500/70',
    selected: 'fill-emerald-100 stroke-emerald-600 dark:fill-emerald-900/85 dark:stroke-emerald-400',
    badge: 'bg-emerald-500/10 text-emerald-700 dark:bg-emerald-400/15 dark:text-emerald-300',
    dot: 'fill-emerald-500 dark:fill-emerald-400',
  },
};

export function FeatureFlowPage({
  onBackHome,
  onInspectArchitecture,
}: FeatureFlowPageProps) {
  const { locale, t } = useLocale();
  const { resolvedTheme } = useTheme();
  const [selectedId, setSelectedId] = useState<string>(FEATURE_FLOW_NODES[0].id);

  const selectedNode =
    FEATURE_FLOW_NODES.find((n) => n.id === selectedId) ?? FEATURE_FLOW_NODES[0];
  const nodeById = new Map(FEATURE_FLOW_NODES.map((n) => [n.id, n]));

  const activeScreenshotSrc =
    resolvedTheme === 'dark'
      ? selectedNode.screenshot.darkSrc
      : selectedNode.screenshot.lightSrc;

  return (
    <div>
      {/* Page Banner */}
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
            <Workflow className="h-3.5 w-3.5" />
            <span>{locale === 'zh-Hant' ? 'App 功能流程導覽' : 'App Feature Walkthrough'}</span>
          </div>
          <h1 className="mt-2 text-3xl font-bold tracking-tight text-slate-950 sm:text-4xl dark:text-white">
            {locale === 'zh-Hant'
              ? '功能流程圖與應用畫面導覽'
              : 'Feature Flowchart & App Screenshots'}
          </h1>
          <p className="mt-2 max-w-2xl text-sm text-slate-600 dark:text-slate-400">
            {locale === 'zh-Hant'
              ? '依照實際使用順序串聯 9 個核心功能節點：從來源外掛與批次匯入、圖庫與作者標籤探索，到缺 Mod 檢查、一鍵啟動遊戲與遊玩統計。點選任一節點即可於下方檢視對應畫面。'
              : 'Follow all 9 core features in real usage order—from plugins and batch import, through gallery & discovery, to ZIPMOD checks, launcher, and analytics. Click any node to inspect its screen below.'}
          </p>
        </div>
      </div>

      {/* Main Content */}
      <section id="feature-flowchart" className="scroll-mt-20 py-14 sm:py-20">
        <div className="mx-auto max-w-7xl px-4 sm:px-6">
          {/* Full-Width Feature Flowchart SVG */}
          <div className="rounded-2xl border border-slate-200 bg-slate-100/60 p-4 sm:p-5 bg-dot-grid dark:border-slate-800 dark:bg-slate-900/40">
            <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white/95 dark:border-slate-800 dark:bg-slate-950/90">
              <div className="min-w-[860px]">
                <svg
                  viewBox={`0 0 ${VIEW_W} ${VIEW_H}`}
                  className="block h-auto w-full select-none"
                  role="img"
                  aria-label={
                    locale === 'zh-Hant'
                      ? 'KoikatsuSceneGallery 功能流程圖'
                      : 'KoikatsuSceneGallery Feature Workflow Flowchart'
                  }
                >
                  <defs>
                    <marker
                      id="ff-arrow"
                      viewBox="0 0 10 10"
                      refX="8.5"
                      refY="5"
                      markerWidth="7"
                      markerHeight="7"
                      orient="auto-start-reverse"
                    >
                      <path d="M 0 1.5 L 9 5 L 0 8.5 z" className="fill-slate-400 dark:fill-slate-500" />
                    </marker>
                    <marker
                      id="ff-arrow-active"
                      viewBox="0 0 10 10"
                      refX="8.5"
                      refY="5"
                      markerWidth="7.5"
                      markerHeight="7.5"
                      orient="auto-start-reverse"
                    >
                      <path d="M 0 1.5 L 9 5 L 0 8.5 z" className="fill-sky-500 dark:fill-sky-400" />
                    </marker>
                  </defs>

                  {/* 3 Stage Swimlanes */}
                  <g>
                    {[
                      {
                        stage: 'intake' as const,
                        x: 22,
                        label: { 'zh-Hant': 'STAGE 1 · 取得與匯入', en: 'STAGE 1 · INTAKE & IMPORT' },
                      },
                      {
                        stage: 'organize' as const,
                        x: 406,
                        label: { 'zh-Hant': 'STAGE 2 · 瀏覽與探索', en: 'STAGE 2 · BROWSE & DISCOVER' },
                      },
                      {
                        stage: 'play' as const,
                        x: 790,
                        label: { 'zh-Hant': 'STAGE 3 · 檢查與啟動', en: 'STAGE 3 · CHECK & LAUNCH' },
                      },
                    ].map((lane) => (
                      <g key={lane.stage}>
                        <rect
                          x={lane.x}
                          y={24}
                          width={348}
                          height={392}
                          rx={18}
                          className="fill-slate-50/75 stroke-slate-200/90 dark:fill-slate-900/40 dark:stroke-slate-800/80"
                          strokeDasharray="6 4"
                        />
                        <text
                          x={lane.x + 20}
                          y={50}
                          className="fill-slate-500 font-mono text-[11px] font-semibold uppercase tracking-wider dark:fill-slate-400"
                        >
                          {t(lane.label)}
                        </text>
                      </g>
                    ))}
                  </g>

                  {/* Edges */}
                  <g fill="none">
                    {FLOW_EDGES.map((edge) => {
                      const isConnected =
                        edge.from === selectedId || edge.to === selectedId;
                      return (
                        <path
                          key={edge.id}
                          d={edge.path}
                          className={
                            isConnected
                              ? 'stroke-sky-500 dark:stroke-sky-400'
                              : 'stroke-slate-300 dark:stroke-slate-600'
                          }
                          strokeWidth={isConnected ? 2.5 : 1.8}
                          strokeDasharray={edge.dashed ? '6 4' : undefined}
                          markerEnd={isConnected ? 'url(#ff-arrow-active)' : 'url(#ff-arrow)'}
                        />
                      );
                    })}
                  </g>

                  {/* Nodes */}
                  {NODE_POSITIONS.map((pos) => {
                    const node = nodeById.get(pos.id);
                    if (!node) return null;
                    const isSelected = node.id === selectedId;
                    const style = STAGE_STYLE[node.stage];

                    return (
                      <g
                        key={node.id}
                        transform={`translate(${pos.x - BOX_W / 2}, ${pos.y - BOX_H / 2})`}
                        onClick={() => setSelectedId(node.id)}
                        className="cursor-pointer transition-opacity"
                      >
                        <rect
                          width={BOX_W}
                          height={BOX_H}
                          rx={14}
                          className={isSelected ? style.selected : style.fill}
                          strokeWidth={isSelected ? 2.5 : 1.5}
                        />
                        <rect
                          x={14}
                          y={16}
                          width={28}
                          height={20}
                          rx={6}
                          className="fill-slate-900/10 dark:fill-white/10"
                        />
                        <text
                          x={28}
                          y={30}
                          textAnchor="middle"
                          className="fill-slate-800 font-mono text-[11px] font-bold dark:fill-slate-100"
                        >
                          {node.stepCode}
                        </text>
                        <text
                          x={52}
                          y={31}
                          className="fill-slate-950 text-[13.5px] font-bold dark:fill-white"
                        >
                          {t(node.title)}
                        </text>
                        <text
                          x={52}
                          y={53}
                          className="fill-slate-600 font-mono text-[10.5px] dark:fill-slate-300"
                        >
                          {t(node.shortTag)}
                        </text>
                        <circle cx={BOX_W - 18} cy={22} r={4} className={style.dot} />
                      </g>
                    );
                  })}
                </svg>
              </div>
            </div>

            {/* Bottom Screenshot & Description Panel */}
            <div
              id="feature-showcase"
              className="mt-5 rounded-2xl border border-slate-200 bg-white p-5 sm:p-6 shadow-xs dark:border-slate-800 dark:bg-slate-950"
            >
              {/* Showcase Header */}
              <div className="mb-5 flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 pb-4 dark:border-slate-800">
                <div className="flex flex-wrap items-center gap-2.5">
                  <span
                    className={`rounded-md px-2 py-0.5 font-mono text-xs font-bold ${STAGE_STYLE[selectedNode.stage].badge}`}
                  >
                    STEP {selectedNode.stepCode}
                  </span>
                  <h2 className="text-lg font-bold text-slate-950 dark:text-white">
                    {t(selectedNode.title)}
                  </h2>
                </div>

                <button
                  type="button"
                  onClick={() => onInspectArchitecture(selectedNode.linkedArchNodeIds[0])}
                  className="inline-flex cursor-pointer items-center gap-1.5 rounded-lg border border-sky-500/40 bg-sky-500/10 px-3 py-1.5 text-xs font-semibold text-sky-700 transition hover:bg-sky-500/20 dark:text-sky-300"
                >
                  <Layers className="h-3.5 w-3.5" />
                  <span>
                    {locale === 'zh-Hant' ? '查看底層技術架構' : 'Inspect Architecture'}
                  </span>
                  <ArrowUpRight className="h-3.5 w-3.5" />
                </button>
              </div>

              {/* Dual-Theme Screenshot + Two-Part Plain Description */}
              <div className="grid gap-6 lg:grid-cols-12 lg:items-start">
                <div className="lg:col-span-8">
                  {activeScreenshotSrc && (
                    <figure className="overflow-hidden rounded-xl border border-slate-200 shadow-xs dark:border-slate-800">
                      <a
                        href={activeScreenshotSrc}
                        aria-label={locale === 'zh-Hant' ? '查看原尺寸截圖' : 'View full-size screenshot'}
                        className="block focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-sky-500"
                      >
                        <img
                          src={activeScreenshotSrc}
                          width={selectedNode.screenshot.width}
                          height={selectedNode.screenshot.height}
                          loading="lazy"
                          decoding="async"
                          alt={
                            selectedNode.screenshot.alt
                              ? t(selectedNode.screenshot.alt)
                              : t(selectedNode.title)
                          }
                          className="h-auto w-full"
                        />
                      </a>
                    </figure>
                  )}
                </div>

                <div className="space-y-4 lg:col-span-4">
                  <div className="rounded-xl border border-slate-200 bg-slate-50/70 p-4 dark:border-slate-800 dark:bg-slate-900/50">
                    <h3 className="font-mono text-[11px] font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400">
                      {locale === 'zh-Hant' ? '畫面用途' : 'What this screen does'}
                    </h3>
                    <p className="mt-2 text-sm leading-relaxed text-slate-700 dark:text-slate-200">
                      {t(selectedNode.overview)}
                    </p>
                  </div>

                  <div className="rounded-xl border border-slate-200 bg-slate-50/70 p-4 dark:border-slate-800 dark:bg-slate-900/50">
                    <h3 className="font-mono text-[11px] font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400">
                      {locale === 'zh-Hant' ? '主要操作' : 'What you can do'}
                    </h3>
                    <ul className="mt-2.5 space-y-2 text-sm leading-relaxed text-slate-700 dark:text-slate-300">
                      {selectedNode.actions[locale].map((item, idx) => (
                        <li key={idx} className="flex gap-2">
                          <span className="mt-2 h-1.5 w-1.5 shrink-0 rounded-full bg-sky-500" />
                          <span>{item}</span>
                        </li>
                      ))}
                    </ul>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </div>
      </section>
    </div>
  );
}
