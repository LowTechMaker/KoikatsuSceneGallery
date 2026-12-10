import { useState } from 'react';
import {
  ArrowUpRight,
  Cpu,
  FileCode2,
  Link2,
  Workflow,
  X,
  ZoomIn,
  ZoomOut,
} from 'lucide-react';
import { useLocale } from '../../context/LocaleContext';
import { ARCH_NODES } from '../../data/architecture';
import { FEATURE_SLOTS } from '../../data/slots';
import type { LocalizedText } from '../../types/site';

interface FlowchartSectionProps {
  sectionCode?: string;
  selectedNodeId: string;
  onSelectNode: (nodeId: string) => void;
  onJumpToArchitecture: (nodeId: string) => void;
  linkedFeatureId: string | null;
  onClearLinkedFeature: () => void;
}

type PathFilter = 'all' | 'scan' | 'import';

interface FlowBox {
  id: string;
  nodeId: string;
  lane: 'shared' | 'scan' | 'import';
  x: number;
  y: number;
  w: number;
  h: number;
  shape: 'stadium' | 'process' | 'diamond';
  accent: 'sky' | 'indigo' | 'emerald' | 'amber' | 'slate';
  title: LocalizedText;
  subtitle?: LocalizedText;
}

interface FlowEdge {
  id: string;
  from: string;
  to: string;
  lane: 'shared' | 'scan' | 'import';
  path: string;
  label?: LocalizedText;
  labelX?: number;
  labelY?: number;
  dashed?: boolean;
}

const VIEW_W = 1160;
const VIEW_H = 770;

const FLOW_BOXES: FlowBox[] = [
  // Top Entry
  {
    id: 'entry',
    nodeId: 'winui-shell',
    lane: 'shared',
    x: 580,
    y: 44,
    w: 340,
    h: 50,
    shape: 'stadium',
    accent: 'sky',
    title: { 'zh-Hant': '使用者開啟 App ／ 拖放卡片', en: 'Launch App / Drag & Drop Cards' },
    subtitle: { 'zh-Hant': 'WinUI 3 Shell 入口', en: 'WinUI 3 Shell Entry' },
  },

  // PATH A: Local Scan & Thumbnail Pipeline (Left Swimlane: x 20..564)
  {
    id: 'scan',
    nodeId: 'library-engine',
    lane: 'scan',
    x: 280,
    y: 176,
    w: 296,
    h: 56,
    shape: 'process',
    accent: 'indigo',
    title: { 'zh-Hant': '單次目錄列舉 & Stamp 比對', en: 'Single-Pass File Stamp Diff' },
    subtitle: { 'zh-Hant': 'File Size + LastWriteTime', en: 'File Size + LastWriteTime' },
  },
  {
    id: 'dec-changed',
    nodeId: 'library-engine',
    lane: 'scan',
    x: 280,
    y: 284,
    w: 196,
    h: 70,
    shape: 'diamond',
    accent: 'indigo',
    title: { 'zh-Hant': '檔案是否異動？', en: 'File Changed?' },
  },
  {
    id: 'core-parse',
    nodeId: 'core-library',
    lane: 'scan',
    x: 162,
    y: 398,
    w: 252,
    h: 58,
    shape: 'process',
    accent: 'emerald',
    title: { 'zh-Hant': 'Pure Core 解析 PNG', en: 'Pure Core PNG / MsgPack' },
    subtitle: { 'zh-Hant': '計算 Content Hash 與 Mod 清單', en: 'Content Hash & ZIPMOD Refs' },
  },
  {
    id: 'thumb-sched',
    nodeId: 'thumbnail-pipeline',
    lane: 'scan',
    x: 292,
    y: 504,
    w: 312,
    h: 58,
    shape: 'process',
    accent: 'indigo',
    title: { 'zh-Hant': '捲動感知縮圖排程器', en: 'Scroll-Aware Thumbnail Scheduler' },
    subtitle: {
      'zh-Hant': '滑動: 4x 快取直讀 ｜ 停 140ms: 2x 解碼',
      en: 'Scroll: 4x Cache | 140ms: 2x Decode',
    },
  },
  {
    id: 'gallery-ui',
    nodeId: 'winui-shell',
    lane: 'scan',
    x: 292,
    y: 608,
    w: 312,
    h: 56,
    shape: 'process',
    accent: 'sky',
    title: { 'zh-Hant': '虛擬化圖片牆與多維篩選', en: 'Virtualized Gallery & Filters' },
    subtitle: { 'zh-Hant': '首屏 200 張 ＋ 每批 1,000 張注入', en: '200 First Screen + 1k Batches' },
  },

  // PATH B: Batch Import & Plugins (Right Swimlane: x 596..1140)
  {
    id: 'import-inspect',
    nodeId: 'import-pipeline',
    lane: 'import',
    x: 868,
    y: 176,
    w: 296,
    h: 56,
    shape: 'process',
    accent: 'indigo',
    title: { 'zh-Hant': '匯入檢驗 & 內容雜湊去重', en: 'Import Inspect & Hash Dedup' },
    subtitle: { 'zh-Hant': 'ImportInspectionService', en: 'ImportInspectionService' },
  },
  {
    id: 'dec-lookup',
    nodeId: 'import-pipeline',
    lane: 'import',
    x: 868,
    y: 284,
    w: 196,
    h: 70,
    shape: 'diamond',
    accent: 'amber',
    title: { 'zh-Hant': '需來源反查？', en: 'Remote Lookup?' },
  },
  {
    id: 'plugin-dispatch',
    nodeId: 'plugin-runtime',
    lane: 'import',
    x: 996,
    y: 398,
    w: 252,
    h: 58,
    shape: 'process',
    accent: 'amber',
    title: { 'zh-Hant': 'SDK 2.x 能力派發', en: 'SDK 2.x Capability Dispatch' },
    subtitle: {
      'zh-Hant': 'CapabilityRegistry + Profile Lease',
      en: 'CapabilityRegistry + Profile Lease',
    },
  },
  {
    id: 'ext-plugins',
    nodeId: 'external-plugins',
    lane: 'import',
    x: 996,
    y: 504,
    w: 252,
    h: 58,
    shape: 'process',
    accent: 'amber',
    title: { 'zh-Hant': '6 隔離插件 & PluginCore', en: '6 Isolated Plugins & Core' },
    subtitle: { 'zh-Hant': 'Pixiv / Fanbox / Patreon / Bepis…', en: 'Pixiv / Fanbox / Patreon / Bepis…' },
  },
  {
    id: 'review-board',
    nodeId: 'mvvm-viewmodels',
    lane: 'import',
    x: 726,
    y: 504,
    w: 238,
    h: 58,
    shape: 'process',
    accent: 'sky',
    title: { 'zh-Hant': '批次審核與衝突處理', en: 'Batch Review Workspace' },
    subtitle: { 'zh-Hant': 'ImportBoard / DialogGate', en: 'ImportBoard / DialogGate' },
  },
  {
    id: 'atomic-commit',
    nodeId: 'infra-resilience',
    lane: 'import',
    x: 840,
    y: 608,
    w: 312,
    h: 56,
    shape: 'process',
    accent: 'emerald',
    title: { 'zh-Hant': '交易式提交 & 原子落盤', en: 'Transactional Commit & Atomic I/O' },
    subtitle: { 'zh-Hant': 'AtomicFileWriter（失敗整批回滾）', en: 'AtomicFileWriter (Full Rollback)' },
  },

  // Bottom Convergence
  {
    id: 'mod-launch',
    nodeId: 'mod-launcher',
    lane: 'scan',
    x: 340,
    y: 716,
    w: 320,
    h: 50,
    shape: 'stadium',
    accent: 'indigo',
    title: { 'zh-Hant': 'Mod 相依驗證 → 一鍵啟動遊戲', en: 'ZIPMOD Check → Launch Game' },
    subtitle: { 'zh-Hant': 'LauncherService / StudioCompanion', en: 'LauncherService / StudioCompanion' },
  },
  {
    id: 'shutdown',
    nodeId: 'infra-resilience',
    lane: 'shared',
    x: 820,
    y: 716,
    w: 320,
    h: 50,
    shape: 'stadium',
    accent: 'slate',
    title: { 'zh-Hant': '優雅關閉與資源收尾', en: 'Graceful Shutdown & Drain' },
    subtitle: { 'zh-Hant': 'ShutdownCoordinator · 10s Deadline', en: 'ShutdownCoordinator · 10s Deadline' },
  },
];

const FLOW_EDGES: FlowEdge[] = [
  {
    id: 'e-entry-scan',
    from: 'entry',
    to: 'scan',
    lane: 'scan',
    path: 'M 490 69 L 490 96 L 280 96 L 280 148',
    label: { 'zh-Hant': '瀏覽收藏庫', en: 'Browse Library' },
    labelX: 385,
    labelY: 90,
  },
  {
    id: 'e-entry-import',
    from: 'entry',
    to: 'import-inspect',
    lane: 'import',
    path: 'M 670 69 L 670 96 L 868 96 L 868 148',
    label: { 'zh-Hant': '拖放匯入', en: 'Drop Import' },
    labelX: 770,
    labelY: 90,
  },

  // PATH A
  {
    id: 'e-scan-dec',
    from: 'scan',
    to: 'dec-changed',
    lane: 'scan',
    path: 'M 280 204 L 280 249',
  },
  {
    id: 'e-dec-yes-core',
    from: 'dec-changed',
    to: 'core-parse',
    lane: 'scan',
    path: 'M 182 284 L 162 284 L 162 369',
    label: { 'zh-Hant': '是 (Yes)', en: 'Yes' },
    labelX: 128,
    labelY: 322,
  },
  {
    id: 'e-dec-no-thumb',
    from: 'dec-changed',
    to: 'thumb-sched',
    lane: 'scan',
    path: 'M 378 284 L 408 284 L 408 475',
    label: { 'zh-Hant': '否 (跳過開檔)', en: 'No (Skip I/O)' },
    labelX: 462,
    labelY: 374,
    dashed: true,
  },
  {
    id: 'e-core-thumb',
    from: 'core-parse',
    to: 'thumb-sched',
    lane: 'scan',
    path: 'M 224 427 L 224 475',
  },
  {
    id: 'e-thumb-gallery',
    from: 'thumb-sched',
    to: 'gallery-ui',
    lane: 'scan',
    path: 'M 292 533 L 292 580',
  },

  // PATH B
  {
    id: 'e-import-dec',
    from: 'import-inspect',
    to: 'dec-lookup',
    lane: 'import',
    path: 'M 868 204 L 868 249',
  },
  {
    id: 'e-dec-yes-plugin',
    from: 'dec-lookup',
    to: 'plugin-dispatch',
    lane: 'import',
    path: 'M 966 284 L 996 284 L 996 369',
    label: { 'zh-Hant': '是 (Yes)', en: 'Yes' },
    labelX: 1032,
    labelY: 322,
  },
  {
    id: 'e-dec-no-review',
    from: 'dec-lookup',
    to: 'review-board',
    lane: 'import',
    path: 'M 770 284 L 726 284 L 726 475',
    label: { 'zh-Hant': '否 (本機資訊)', en: 'No (Local)' },
    labelX: 676,
    labelY: 374,
    dashed: true,
  },
  {
    id: 'e-plugin-ext',
    from: 'plugin-dispatch',
    to: 'ext-plugins',
    lane: 'import',
    path: 'M 996 427 L 996 475',
  },
  {
    id: 'e-ext-review',
    from: 'ext-plugins',
    to: 'review-board',
    lane: 'import',
    path: 'M 870 504 L 845 504',
  },
  {
    id: 'e-review-commit',
    from: 'review-board',
    to: 'atomic-commit',
    lane: 'import',
    path: 'M 726 533 L 726 558 L 840 558 L 840 580',
  },

  // Cross-lane index refresh
  {
    id: 'e-commit-gallery',
    from: 'atomic-commit',
    to: 'gallery-ui',
    lane: 'shared',
    path: 'M 684 608 L 448 608',
    label: { 'zh-Hant': '即時更新索引', en: 'Refresh Index' },
    labelX: 566,
    labelY: 598,
    dashed: true,
  },

  // Bottom convergence
  {
    id: 'e-gallery-launch',
    from: 'gallery-ui',
    to: 'mod-launch',
    lane: 'scan',
    path: 'M 292 636 L 292 664 L 340 664 L 340 691',
  },
  {
    id: 'e-commit-shutdown',
    from: 'atomic-commit',
    to: 'shutdown',
    lane: 'shared',
    path: 'M 840 636 L 840 664 L 820 664 L 820 691',
  },
];

const BOX_STYLES: Record<FlowBox['accent'], { fill: string; selected: string; dot: string }> = {
  sky: {
    fill: 'fill-sky-50/95 stroke-sky-400/85 dark:fill-sky-950/75 dark:stroke-sky-500/75',
    selected: 'fill-sky-100 stroke-sky-600 dark:fill-sky-900/90 dark:stroke-sky-400',
    dot: 'fill-sky-500 dark:fill-sky-400',
  },
  indigo: {
    fill: 'fill-indigo-50/95 stroke-indigo-400/85 dark:fill-indigo-950/75 dark:stroke-indigo-500/75',
    selected: 'fill-indigo-100 stroke-indigo-600 dark:fill-indigo-900/90 dark:stroke-indigo-400',
    dot: 'fill-indigo-500 dark:fill-indigo-400',
  },
  emerald: {
    fill: 'fill-emerald-50/95 stroke-emerald-400/85 dark:fill-emerald-950/75 dark:stroke-emerald-500/75',
    selected: 'fill-emerald-100 stroke-emerald-600 dark:fill-emerald-900/90 dark:stroke-emerald-400',
    dot: 'fill-emerald-500 dark:fill-emerald-400',
  },
  amber: {
    fill: 'fill-amber-50/95 stroke-amber-400/85 dark:fill-amber-950/75 dark:stroke-amber-500/75',
    selected: 'fill-amber-100 stroke-amber-600 dark:fill-amber-900/90 dark:stroke-amber-400',
    dot: 'fill-amber-500 dark:fill-amber-400',
  },
  slate: {
    fill: 'fill-slate-100 stroke-slate-400/85 dark:fill-slate-900/90 dark:stroke-slate-600',
    selected: 'fill-slate-200 stroke-sky-500 dark:fill-slate-800 dark:stroke-sky-400',
    dot: 'fill-slate-500 dark:fill-slate-400',
  },
};

export function FlowchartSection({
  sectionCode = '02',
  selectedNodeId,
  onSelectNode,
  onJumpToArchitecture,
  linkedFeatureId,
  onClearLinkedFeature,
}: FlowchartSectionProps) {
  const { locale, t } = useLocale();
  const [pathFilter, setPathFilter] = useState<PathFilter>('all');
  const [zoom, setZoom] = useState<number>(1);

  const selectedNode = ARCH_NODES.find((n) => n.id === selectedNodeId) ?? ARCH_NODES[0];
  const linkedFeature = linkedFeatureId
    ? FEATURE_SLOTS.find((f) => f.id === linkedFeatureId) ?? null
    : null;
  const linkedNodeSet = new Set(linkedFeature?.linkedNodeIds ?? []);
  const boxById = new Map(FLOW_BOXES.map((b) => [b.id, b]));

  const isLaneActive = (lane: 'shared' | 'scan' | 'import') =>
    pathFilter === 'all' || lane === 'shared' || lane === pathFilter;

  return (
    <section
      id="flowchart"
      className="scroll-mt-20 border-b border-slate-200/80 py-16 sm:py-24 dark:border-slate-800/80"
    >
      <div className="mx-auto max-w-7xl px-4 sm:px-6">
        {/* Section Header */}
        <div className="mb-8 flex flex-col gap-4 lg:flex-row lg:items-end lg:justify-between">
          <div>
            <span className="font-mono text-xs font-semibold uppercase tracking-widest text-sky-600 dark:text-sky-400">
              {sectionCode} — System Flowchart
            </span>
            <h2 className="mt-2 text-2xl font-bold tracking-tight text-slate-950 sm:text-3xl dark:text-white">
              {locale === 'zh-Hant' ? '端到端系統流程圖' : 'End-to-End System Flowchart'}
            </h2>
            <p className="mt-2 max-w-2xl text-sm text-slate-600 dark:text-slate-400">
              {locale === 'zh-Hant'
                ? '全景呈現卡片掃描、捲動縮圖排程、批次匯入、插件反查、Mod 驗證與優雅關閉之間的決策與流向；點擊任一節點即可於下方檢視模組細節。'
                : 'Full-width view of card scanning, scroll-aware thumbnails, batch import, plugin dispatch, ZIPMOD checks, and graceful shutdown. Click any node to inspect details below.'}
            </p>
          </div>

          {/* Path Focus Filter */}
          <div className="inline-flex w-fit flex-wrap rounded-xl border border-slate-200 bg-slate-100 p-1 dark:border-slate-800 dark:bg-slate-900">
            {(
              [
                { id: 'all', label: { 'zh-Hant': '全部流程', en: 'All Paths' } },
                { id: 'scan', label: { 'zh-Hant': 'PATH A · 掃描與縮圖', en: 'PATH A · Scan' } },
                { id: 'import', label: { 'zh-Hant': 'PATH B · 匯入與插件', en: 'PATH B · Import' } },
              ] as const
            ).map((opt) => (
              <button
                key={opt.id}
                type="button"
                onClick={() => setPathFilter(opt.id)}
                className={`rounded-lg px-3 py-1.5 text-xs font-semibold transition ${
                  pathFilter === opt.id
                    ? 'bg-white text-slate-950 shadow-xs dark:bg-slate-800 dark:text-white'
                    : 'text-slate-600 hover:text-slate-900 dark:text-slate-400 dark:hover:text-slate-200'
                }`}
              >
                {t(opt.label)}
              </button>
            ))}
          </div>
        </div>

        {/* Optional Cross-Section Linkage Banner */}
        {linkedFeature && (
          <div className="mb-5 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-sky-500/40 bg-sky-500/10 px-4 py-2.5 text-xs text-sky-800 dark:text-sky-200">
            <div className="flex items-center gap-2">
              <Link2 className="h-4 w-4 shrink-0" />
              <span>
                {locale === 'zh-Hant'
                  ? `已連動「${t(linkedFeature.title)}」：正在高亮對應流程節點`
                  : `Linked from "${t(linkedFeature.title)}": highlighting related flowchart nodes`}
              </span>
            </div>
            <button
              type="button"
              onClick={onClearLinkedFeature}
              className="inline-flex items-center gap-1 rounded-md bg-sky-500/15 px-2 py-1 font-medium transition hover:bg-sky-500/25"
            >
              <X className="h-3.5 w-3.5" />
              <span>{locale === 'zh-Hant' ? '清除連動' : 'Clear'}</span>
            </button>
          </div>
        )}

        {/* Full-Width Flowchart Card */}
        <div className="rounded-2xl border border-slate-200 bg-slate-100/60 p-4 sm:p-5 bg-dot-grid dark:border-slate-800 dark:bg-slate-900/40">
          {/* Toolbar & Legend */}
          <div className="mb-4 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-200 bg-white px-4 py-2.5 dark:border-slate-800 dark:bg-slate-950">
            <div className="flex flex-wrap items-center gap-4 text-xs text-slate-600 dark:text-slate-300">
              <span className="inline-flex items-center gap-1.5 font-medium">
                <Workflow className="h-4 w-4 text-sky-600 dark:text-sky-400" />
                {locale === 'zh-Hant' ? '點擊節點檢視對應模組' : 'Click any node to inspect'}
              </span>
              <span className="hidden items-center gap-1.5 text-slate-500 sm:inline-flex dark:text-slate-400">
                <span className="inline-block h-2.5 w-4 rounded-full border border-sky-400 bg-sky-50 dark:bg-sky-950" />
                {locale === 'zh-Hant' ? '入口／終端' : 'Entry / Terminal'}
              </span>
              <span className="hidden items-center gap-1.5 text-slate-500 sm:inline-flex dark:text-slate-400">
                <span className="inline-block h-2.5 w-4 rounded-sm border border-indigo-400 bg-indigo-50 dark:bg-indigo-950" />
                {locale === 'zh-Hant' ? '處理步驟' : 'Process'}
              </span>
              <span className="hidden items-center gap-1.5 text-slate-500 sm:inline-flex dark:text-slate-400">
                <span className="inline-block h-2.5 w-2.5 rotate-45 border border-amber-400 bg-amber-50 dark:bg-amber-950" />
                {locale === 'zh-Hant' ? '條件判斷' : 'Decision'}
              </span>
            </div>

            <div className="inline-flex items-center rounded-lg border border-slate-200 p-0.5 dark:border-slate-800">
              <button
                type="button"
                onClick={() => setZoom((z) => Math.max(0.8, Number((z - 0.1).toFixed(1))))}
                aria-label="Zoom out"
                className="inline-flex h-7 w-7 items-center justify-center rounded text-slate-600 hover:bg-slate-100 dark:text-slate-300 dark:hover:bg-slate-900"
              >
                <ZoomOut className="h-3.5 w-3.5" />
              </button>
              <button
                type="button"
                onClick={() => setZoom(1)}
                className="px-2 font-mono text-xs text-slate-500 hover:text-slate-900 dark:text-slate-400 dark:hover:text-slate-100"
              >
                {Math.round(zoom * 100)}%
              </button>
              <button
                type="button"
                onClick={() => setZoom((z) => Math.min(1.4, Number((z + 0.1).toFixed(1))))}
                aria-label="Zoom in"
                className="inline-flex h-7 w-7 items-center justify-center rounded text-slate-600 hover:bg-slate-100 dark:text-slate-300 dark:hover:bg-slate-900"
              >
                <ZoomIn className="h-3.5 w-3.5" />
              </button>
            </div>
          </div>

          {/* Scrollable SVG Canvas */}
          <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white/95 dark:border-slate-800 dark:bg-slate-950/90">
            <div
              style={{
                width: `${Math.round(zoom * 100)}%`,
                minWidth: zoom > 1 ? `${Math.round(980 * zoom)}px` : '860px',
              }}
              className="mx-auto transition-[width] duration-200"
            >
              <svg
                viewBox={`0 0 ${VIEW_W} ${VIEW_H}`}
                className="block h-auto w-full select-none"
                role="img"
                aria-label={
                  locale === 'zh-Hant'
                    ? 'KoikatsuSceneGallery 端到端系統流程圖'
                    : 'KoikatsuSceneGallery End-to-End System Flowchart'
                }
              >
                <defs>
                  <marker
                    id="sfg-arrow"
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
                    id="sfg-arrow-active"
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

                {/* Swimlanes with generous header clearance */}
                <g>
                  <rect
                    x={20}
                    y={112}
                    width={544}
                    height={544}
                    rx={18}
                    className="fill-slate-50/75 stroke-slate-200/90 dark:fill-slate-900/40 dark:stroke-slate-800/80"
                    strokeDasharray="6 4"
                    opacity={isLaneActive('scan') ? 1 : 0.45}
                  />
                  <text
                    x={38}
                    y={135}
                    className="fill-slate-500 font-mono text-[11px] font-semibold uppercase tracking-wider dark:fill-slate-400"
                  >
                    {locale === 'zh-Hant'
                      ? 'PATH A · 本機掃描與縮圖渲染'
                      : 'PATH A · LOCAL SCAN & THUMBNAILS'}
                  </text>

                  <rect
                    x={596}
                    y={112}
                    width={544}
                    height={544}
                    rx={18}
                    className="fill-slate-50/75 stroke-slate-200/90 dark:fill-slate-900/40 dark:stroke-slate-800/80"
                    strokeDasharray="6 4"
                    opacity={isLaneActive('import') ? 1 : 0.45}
                  />
                  <text
                    x={614}
                    y={135}
                    className="fill-slate-500 font-mono text-[11px] font-semibold uppercase tracking-wider dark:fill-slate-400"
                  >
                    {locale === 'zh-Hant'
                      ? 'PATH B · 批次匯入與插件反查'
                      : 'PATH B · BATCH IMPORT & PLUGINS'}
                  </text>
                </g>

                {/* Flow Edges */}
                <g fill="none">
                  {FLOW_EDGES.map((edge) => {
                    const fromBox = boxById.get(edge.from);
                    const toBox = boxById.get(edge.to);
                    const laneMatch = isLaneActive(edge.lane);
                    const isNodeActive =
                      fromBox?.nodeId === selectedNodeId ||
                      toBox?.nodeId === selectedNodeId ||
                      (fromBox ? linkedNodeSet.has(fromBox.nodeId) : false) ||
                      (toBox ? linkedNodeSet.has(toBox.nodeId) : false);
                    const highlight = laneMatch && isNodeActive;

                    return (
                      <g key={edge.id} opacity={laneMatch ? 1 : 0.3}>
                        <path
                          d={edge.path}
                          className={
                            highlight
                              ? 'stroke-sky-500 dark:stroke-sky-400'
                              : 'stroke-slate-300 dark:stroke-slate-600'
                          }
                          strokeWidth={highlight ? 2.5 : 1.75}
                          strokeDasharray={edge.dashed ? '6 4' : undefined}
                          markerEnd={highlight ? 'url(#sfg-arrow-active)' : 'url(#sfg-arrow)'}
                        />
                        {edge.label && edge.labelX !== undefined && edge.labelY !== undefined && (
                          <text
                            x={edge.labelX}
                            y={edge.labelY}
                            textAnchor="middle"
                            className="fill-slate-600 font-mono text-[10.5px] font-medium dark:fill-slate-300"
                          >
                            {t(edge.label)}
                          </text>
                        )}
                      </g>
                    );
                  })}
                </g>

                {/* Flowchart Nodes */}
                {FLOW_BOXES.map((box) => {
                  const isSelected = box.nodeId === selectedNodeId;
                  const isLinked = linkedNodeSet.has(box.nodeId);
                  const laneMatch = isLaneActive(box.lane);
                  const isDimmed =
                    !laneMatch || (linkedFeature !== null && !isLinked && !isSelected);
                  const style = BOX_STYLES[box.accent];
                  const shapeClass = isSelected ? style.selected : style.fill;

                  if (box.shape === 'diamond') {
                    const hw = box.w / 2;
                    const hh = box.h / 2;
                    const points = `${box.x},${box.y - hh} ${box.x + hw},${box.y} ${box.x},${box.y + hh} ${box.x - hw},${box.y}`;

                    return (
                      <g
                        key={box.id}
                        onClick={() => onSelectNode(box.nodeId)}
                        className="cursor-pointer transition-opacity"
                        opacity={isDimmed ? 0.48 : 1}
                      >
                        <polygon
                          points={points}
                          className={shapeClass}
                          strokeWidth={isSelected ? 2.5 : isLinked ? 2.2 : 1.6}
                        />
                        <text
                          x={box.x}
                          y={box.y + 4.5}
                          textAnchor="middle"
                          className="fill-slate-900 text-[12.5px] font-bold dark:fill-slate-100"
                        >
                          {t(box.title)}
                        </text>
                      </g>
                    );
                  }

                  const left = box.x - box.w / 2;
                  const top = box.y - box.h / 2;
                  const rx = box.shape === 'stadium' ? box.h / 2 : 14;

                  return (
                    <g
                      key={box.id}
                      transform={`translate(${left}, ${top})`}
                      onClick={() => onSelectNode(box.nodeId)}
                      className="cursor-pointer transition-opacity"
                      opacity={isDimmed ? 0.48 : 1}
                    >
                      <rect
                        width={box.w}
                        height={box.h}
                        rx={rx}
                        className={shapeClass}
                        strokeWidth={isSelected ? 2.5 : isLinked ? 2.2 : 1.5}
                      />
                      {box.shape === 'process' && (
                        <circle cx={16} cy={21} r={4} className={style.dot} />
                      )}
                      <text
                        x={box.shape === 'stadium' ? box.w / 2 : 28}
                        y={box.subtitle ? 24 : box.h / 2 + 4.5}
                        textAnchor={box.shape === 'stadium' ? 'middle' : 'start'}
                        className="fill-slate-900 text-[13px] font-bold dark:fill-slate-100"
                      >
                        {t(box.title)}
                      </text>
                      {box.subtitle && (
                        <text
                          x={box.shape === 'stadium' ? box.w / 2 : 28}
                          y={43}
                          textAnchor={box.shape === 'stadium' ? 'middle' : 'start'}
                          className="fill-slate-600 font-mono text-[10.5px] dark:fill-slate-300"
                        >
                          {t(box.subtitle)}
                        </text>
                      )}
                      {isLinked && (
                        <g transform={`translate(${box.w - 50}, 7)`}>
                          <rect width={42} height={15} rx={4} className="fill-sky-500/20" />
                          <text
                            x={21}
                            y={11}
                            textAnchor="middle"
                            className="fill-sky-700 font-mono text-[8.5px] font-bold dark:fill-sky-300"
                          >
                            LINKED
                          </text>
                        </g>
                      )}
                    </g>
                  );
                })}
              </svg>
            </div>
          </div>

          {/* Full-Width Horizontal Module Inspector Bar */}
          <div className="mt-4 rounded-xl border border-slate-200 bg-white p-5 shadow-xs dark:border-slate-800 dark:bg-slate-950">
            <div className="grid gap-6 lg:grid-cols-12">
              {/* Col 1: Module Identity & Summary */}
              <div className="lg:col-span-4">
                <div className="flex items-center gap-2 font-mono text-[11px] font-semibold uppercase tracking-wider text-slate-400 dark:text-slate-500">
                  <Cpu className="h-3.5 w-3.5" />
                  <span>{locale === 'zh-Hant' ? '已選取流程模組' : 'Selected Module'}</span>
                </div>
                <h3 className="mt-1.5 text-lg font-bold text-slate-950 dark:text-white">
                  {t(selectedNode.title)}
                </h3>
                <div className="mt-0.5 font-mono text-xs text-sky-600 dark:text-sky-400">
                  {selectedNode.shortTag}
                </div>
                <p className="mt-2.5 text-xs leading-relaxed text-slate-600 dark:text-slate-300">
                  {t(selectedNode.summary)}
                </p>
              </div>

              {/* Col 2: Core Responsibilities */}
              <div className="border-t border-slate-200 pt-4 lg:col-span-5 lg:border-l lg:border-t-0 lg:pl-6 lg:pt-0 dark:border-slate-800">
                <h4 className="text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400">
                  {locale === 'zh-Hant' ? '核心職責' : 'Key Responsibilities'}
                </h4>
                <ul className="mt-2.5 space-y-1.5 text-xs leading-relaxed text-slate-700 dark:text-slate-300">
                  {selectedNode.responsibilities[locale].map((item, idx) => (
                    <li key={idx} className="flex gap-2">
                      <span className="mt-1.5 h-1.5 w-1.5 shrink-0 rounded-full bg-sky-500" />
                      <span>{item}</span>
                    </li>
                  ))}
                </ul>
              </div>

              {/* Col 3: Key Paths & Jump to Architecture */}
              <div className="flex flex-col justify-between gap-4 border-t border-slate-200 pt-4 lg:col-span-3 lg:border-l lg:border-t-0 lg:pl-6 lg:pt-0 dark:border-slate-800">
                <div>
                  <h4 className="flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400">
                    <FileCode2 className="h-3.5 w-3.5" />
                    <span>{locale === 'zh-Hant' ? '關鍵程式碼路徑' : 'Key Paths'}</span>
                  </h4>
                  <div className="mt-2.5 flex flex-wrap gap-1.5">
                    {selectedNode.keyFiles
                      .filter((file) => locale === 'zh-Hant' || !file.endsWith('.md'))
                      .map((file) => (
                      <code
                        key={file}
                        className="rounded-md bg-slate-100 px-2 py-1 font-mono text-[11px] text-slate-700 dark:bg-slate-800 dark:text-slate-300"
                      >
                        {file}
                      </code>
                    ))}
                  </div>
                </div>

                <button
                  type="button"
                  onClick={() => onJumpToArchitecture(selectedNode.id)}
                  className="inline-flex w-fit items-center gap-1.5 rounded-lg border border-sky-500/40 bg-sky-500/10 px-3 py-1.5 text-xs font-semibold text-sky-700 transition hover:bg-sky-500/20 dark:text-sky-300"
                >
                  <span>
                    {locale === 'zh-Hant' ? '在系統架構圖檢視' : 'Inspect in Architecture'}
                  </span>
                  <ArrowUpRight className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          </div>
        </div>
      </div>
    </section>
  );
}
