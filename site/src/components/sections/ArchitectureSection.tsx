import {
  ArrowRight,
  ChevronLeft,
  ChevronRight,
  Cpu,
  FileCode2,
  GitBranch,
  Layers,
  Link2,
  X,
} from 'lucide-react';
import { useLocale } from '../../context/LocaleContext';
import { ARCH_LAYERS, ARCH_NODES, DATA_FLOWS } from '../../data/architecture';
import { FEATURE_SLOTS } from '../../data/slots';
import type { ArchLayer } from '../../types/site';

export type ArchitectureMode = 'architecture' | 'dataflow';

interface ArchitectureSectionProps {
  sectionCode?: string;
  mode: ArchitectureMode;
  onModeChange: (mode: ArchitectureMode) => void;
  selectedNodeId: string;
  onSelectNode: (nodeId: string) => void;
  activeFlowId: string;
  onSelectFlow: (flowId: string) => void;
  activeStepIndex: number;
  onSelectStepIndex: (index: number) => void;
  linkedFeatureId: string | null;
  onClearLinkedFeature: () => void;
}

const LAYER_STYLES: Record<
  ArchLayer['accent'],
  { badge: string; border: string; activeRing: string }
> = {
  sky: {
    badge: 'bg-sky-500/10 text-sky-700 dark:bg-sky-400/15 dark:text-sky-300',
    border: 'border-sky-500/30 dark:border-sky-400/25',
    activeRing: 'border-sky-500 ring-2 ring-sky-500/30 dark:border-sky-400',
  },
  indigo: {
    badge: 'bg-indigo-500/10 text-indigo-700 dark:bg-indigo-400/15 dark:text-indigo-300',
    border: 'border-indigo-500/30 dark:border-indigo-400/25',
    activeRing: 'border-indigo-500 ring-2 ring-indigo-500/30 dark:border-indigo-400',
  },
  emerald: {
    badge: 'bg-emerald-500/10 text-emerald-700 dark:bg-emerald-400/15 dark:text-emerald-300',
    border: 'border-emerald-500/30 dark:border-emerald-400/25',
    activeRing: 'border-emerald-500 ring-2 ring-emerald-500/30 dark:border-emerald-400',
  },
  amber: {
    badge: 'bg-amber-500/10 text-amber-700 dark:bg-amber-400/15 dark:text-amber-300',
    border: 'border-amber-500/30 dark:border-amber-400/25',
    activeRing: 'border-amber-500 ring-2 ring-amber-500/30 dark:border-amber-400',
  },
};

export function ArchitectureSection({
  sectionCode = '01',
  mode,
  onModeChange,
  selectedNodeId,
  onSelectNode,
  activeFlowId,
  onSelectFlow,
  activeStepIndex,
  onSelectStepIndex,
  linkedFeatureId,
  onClearLinkedFeature,
}: ArchitectureSectionProps) {
  const { locale, t } = useLocale();

  const selectedNode = ARCH_NODES.find((n) => n.id === selectedNodeId) ?? ARCH_NODES[0];
  const activeFlow = DATA_FLOWS.find((f) => f.id === activeFlowId) ?? DATA_FLOWS[0];
  const safeStepIndex = Math.min(activeStepIndex, activeFlow.steps.length - 1);
  const currentStep = activeFlow.steps[safeStepIndex];

  const linkedFeature = linkedFeatureId
    ? FEATURE_SLOTS.find((f) => f.id === linkedFeatureId) ?? null
    : null;
  const linkedNodeSet = new Set(linkedFeature?.linkedNodeIds ?? []);

  const relatedNodeSet = new Set<string>([
    ...selectedNode.connectsTo,
    ...ARCH_NODES.filter((n) => n.connectsTo.includes(selectedNode.id)).map((n) => n.id),
  ]);

  const handleSelectFlow = (flowId: string) => {
    const flow = DATA_FLOWS.find((f) => f.id === flowId);
    onSelectFlow(flowId);
    onSelectStepIndex(0);
    if (flow && flow.steps[0]) {
      onSelectNode(flow.steps[0].nodeId);
    }
  };

  const handleSelectStep = (idx: number) => {
    onSelectStepIndex(idx);
    const step = activeFlow.steps[idx];
    if (step) {
      onSelectNode(step.nodeId);
    }
  };

  return (
    <section
      id="architecture"
      className="scroll-mt-20 border-b border-slate-200/80 py-16 sm:py-24 dark:border-slate-800/80"
    >
      <div className="mx-auto max-w-6xl px-4 sm:px-6">
        {/* Section Header */}
        <div className="mb-8 flex flex-col gap-4 lg:flex-row lg:items-end lg:justify-between">
          <div>
            <span className="font-mono text-xs font-semibold uppercase tracking-widest text-sky-600 dark:text-sky-400">
              {sectionCode} — System Architecture &amp; Data Flow
            </span>
            <h2 className="mt-2 text-2xl font-bold tracking-tight text-slate-950 sm:text-3xl dark:text-white">
              {locale === 'zh-Hant'
                ? '系統分層架構與核心資料流'
                : 'Layered Architecture & Core Data Flows'}
            </h2>
            <p className="mt-2 max-w-2xl text-sm text-slate-600 dark:text-slate-400">
              {locale === 'zh-Hant'
                ? '點選任意模組檢視職責與程式碼落點，或切換至資料流模式逐步追蹤三萬張卡片掃描、交易式匯入與插件生命週期。'
                : 'Click any module to inspect responsibilities and source locations, or switch to Data Flows to step through 30k+ scanning, transactional import, and plugin isolation.'}
            </p>
          </div>

          {/* Mode Toggle */}
          <div className="inline-flex w-fit flex-wrap rounded-xl border border-slate-200 bg-slate-100 p-1 dark:border-slate-800 dark:bg-slate-900">
            <button
              type="button"
              onClick={() => onModeChange('architecture')}
              className={`inline-flex items-center gap-1.5 rounded-lg px-3.5 py-2 text-xs font-semibold transition ${
                mode === 'architecture'
                  ? 'bg-white text-slate-950 shadow-xs dark:bg-slate-800 dark:text-white'
                  : 'text-slate-600 hover:text-slate-900 dark:text-slate-400 dark:hover:text-slate-200'
              }`}
            >
              <Layers className="h-3.5 w-3.5" />
              <span>{locale === 'zh-Hant' ? '系統架構圖' : 'Architecture'}</span>
            </button>
            <button
              type="button"
              onClick={() => {
                onModeChange('dataflow');
                if (currentStep) onSelectNode(currentStep.nodeId);
              }}
              className={`inline-flex items-center gap-1.5 rounded-lg px-3.5 py-2 text-xs font-semibold transition ${
                mode === 'dataflow'
                  ? 'bg-white text-slate-950 shadow-xs dark:bg-slate-800 dark:text-white'
                  : 'text-slate-600 hover:text-slate-900 dark:text-slate-400 dark:hover:text-slate-200'
              }`}
            >
              <GitBranch className="h-3.5 w-3.5" />
              <span>{locale === 'zh-Hant' ? '核心資料流' : 'Data Flows'}</span>
            </button>
          </div>
        </div>

        {/* Cross-section Feature Linkage Banner */}
        {linkedFeature && (
          <div className="mb-6 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-sky-500/40 bg-sky-500/10 px-4 py-2.5 text-xs text-sky-800 dark:text-sky-200">
            <div className="flex items-center gap-2">
              <Link2 className="h-4 w-4 shrink-0" />
              <span>
                {locale === 'zh-Hant'
                  ? `「${linkedFeature.title[locale]}」連動的 ${linkedFeature.linkedNodeIds.length} 個架構模組`
                  : `${linkedFeature.linkedNodeIds.length} modules linked to ${linkedFeature.title[locale]}`}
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

        <div className="grid gap-6 lg:grid-cols-12 lg:items-start">
          {/* Left Canvas: Architecture Layers OR Data Flow Stepper */}
          <div className="lg:col-span-8">
            {mode === 'architecture' ? (
              <div className="space-y-4 rounded-2xl border border-slate-200 bg-slate-100/60 p-4 sm:p-5 bg-dot-grid dark:border-slate-800 dark:bg-slate-900/40">
                {ARCH_LAYERS.map((layer) => {
                  const style = LAYER_STYLES[layer.accent];
                  const nodes = ARCH_NODES.filter((n) => n.layer === layer.id);
                  return (
                    <div
                      key={layer.id}
                      className={`rounded-xl border bg-white/90 p-4 dark:bg-slate-950/80 ${style.border}`}
                    >
                      <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
                        <div className="flex items-center gap-2">
                          <span
                            className={`rounded-md px-2 py-0.5 font-mono text-[11px] font-semibold ${style.badge}`}
                          >
                            L{layer.order}
                          </span>
                          <h3 className="text-sm font-semibold text-slate-900 dark:text-slate-100">
                            {t(layer.label)}
                          </h3>
                        </div>
                        <span className="text-xs text-slate-500 dark:text-slate-400">
                          {t(layer.subtitle)}
                        </span>
                      </div>

                      <div className="grid gap-2.5 sm:grid-cols-2">
                        {nodes.map((node) => {
                          const isSelected = node.id === selectedNode.id;
                          const isLinked = linkedNodeSet.has(node.id);
                          const isConnected = relatedNodeSet.has(node.id);
                          const isDimmed =
                            linkedFeature !== null && !isLinked && !isSelected;

                          return (
                            <button
                              key={node.id}
                              type="button"
                              onClick={() => onSelectNode(node.id)}
                              className={`rounded-xl border p-3.5 text-left transition ${
                                isSelected
                                  ? `${style.activeRing} bg-slate-50 dark:bg-slate-900`
                                  : isLinked
                                    ? 'border-sky-500/80 bg-sky-500/5 ring-1 ring-sky-500/30 dark:border-sky-400/80 dark:bg-sky-400/10'
                                    : isConnected
                                      ? 'border-slate-400 bg-white dark:border-slate-600 dark:bg-slate-900/80'
                                      : 'border-slate-200 bg-white hover:border-slate-300 dark:border-slate-800 dark:bg-slate-900/50 dark:hover:border-slate-700'
                              } ${isDimmed ? 'opacity-45 hover:opacity-85' : ''}`}
                            >
                              <div className="flex items-start justify-between gap-2">
                                <span className="text-sm font-semibold text-slate-900 dark:text-slate-100">
                                  {t(node.title)}
                                </span>
                                {isLinked && (
                                  <span className="shrink-0 rounded bg-sky-500/15 px-1.5 py-0.5 font-mono text-[10px] font-semibold text-sky-700 dark:text-sky-300">
                                    LINKED
                                  </span>
                                )}
                              </div>
                              <div className="mt-1 font-mono text-[11px] text-slate-500 dark:text-slate-400">
                                {node.shortTag}
                              </div>
                            </button>
                          );
                        })}
                      </div>
                    </div>
                  );
                })}
              </div>
            ) : (
              <div className="space-y-5 rounded-2xl border border-slate-200 bg-slate-100/60 p-4 sm:p-5 bg-dot-grid dark:border-slate-800 dark:bg-slate-900/40">
                {/* Flow Selector Tabs */}
                <div className="grid gap-2.5 sm:grid-cols-3">
                  {DATA_FLOWS.map((flow) => {
                    const isActive = flow.id === activeFlow.id;
                    return (
                      <button
                        key={flow.id}
                        type="button"
                        onClick={() => handleSelectFlow(flow.id)}
                        className={`rounded-xl border p-3.5 text-left transition ${
                          isActive
                            ? 'border-sky-500 bg-white shadow-xs ring-1 ring-sky-500/30 dark:border-sky-400 dark:bg-slate-950'
                            : 'border-slate-200 bg-white/70 hover:border-slate-300 dark:border-slate-800 dark:bg-slate-950/50 dark:hover:border-slate-700'
                        }`}
                      >
                        <div className="font-mono text-[11px] font-semibold text-sky-600 dark:text-sky-400">
                          {flow.code}
                        </div>
                        <div className="mt-1 text-xs font-semibold text-slate-900 dark:text-slate-100">
                          {t(flow.title)}
                        </div>
                      </button>
                    );
                  })}
                </div>

                {/* Flow Subtitle & Step Controls */}
                <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-200 bg-white px-4 py-3 dark:border-slate-800 dark:bg-slate-950">
                  <p className="text-xs font-medium text-slate-600 dark:text-slate-300">
                    {t(activeFlow.subtitle)}
                  </p>
                  <div className="flex items-center gap-1.5">
                    <button
                      type="button"
                      disabled={safeStepIndex === 0}
                      onClick={() => handleSelectStep(safeStepIndex - 1)}
                      className="inline-flex h-7 w-7 items-center justify-center rounded-lg border border-slate-200 text-slate-700 transition hover:bg-slate-100 disabled:opacity-40 dark:border-slate-800 dark:text-slate-300 dark:hover:bg-slate-900"
                      aria-label="Previous step"
                    >
                      <ChevronLeft className="h-4 w-4" />
                    </button>
                    <span className="px-2 font-mono text-xs text-slate-500 dark:text-slate-400">
                      {safeStepIndex + 1} / {activeFlow.steps.length}
                    </span>
                    <button
                      type="button"
                      disabled={safeStepIndex >= activeFlow.steps.length - 1}
                      onClick={() => handleSelectStep(safeStepIndex + 1)}
                      className="inline-flex h-7 w-7 items-center justify-center rounded-lg border border-slate-200 text-slate-700 transition hover:bg-slate-100 disabled:opacity-40 dark:border-slate-800 dark:text-slate-300 dark:hover:bg-slate-900"
                      aria-label="Next step"
                    >
                      <ChevronRight className="h-4 w-4" />
                    </button>
                  </div>
                </div>

                {/* Interactive Pipeline Steps */}
                <div className="space-y-2.5">
                  {activeFlow.steps.map((step, idx) => {
                    const isCurrent = idx === safeStepIndex;
                    const owner = ARCH_NODES.find((n) => n.id === step.nodeId);
                    return (
                      <button
                        key={step.step}
                        type="button"
                        onClick={() => handleSelectStep(idx)}
                        className={`w-full rounded-xl border p-4 text-left transition ${
                          isCurrent
                            ? 'border-sky-500 bg-white shadow-sm ring-2 ring-sky-500/20 dark:border-sky-400 dark:bg-slate-950'
                            : 'border-slate-200 bg-white/80 hover:border-slate-300 dark:border-slate-800 dark:bg-slate-950/60 dark:hover:border-slate-700'
                        }`}
                      >
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <div className="flex items-center gap-2.5">
                            <span
                              className={`inline-flex h-6 w-6 items-center justify-center rounded-full font-mono text-xs font-bold ${
                                isCurrent
                                  ? 'bg-sky-600 text-white dark:bg-sky-500'
                                  : 'bg-slate-200 text-slate-700 dark:bg-slate-800 dark:text-slate-300'
                              }`}
                            >
                              {step.step}
                            </span>
                            <span className="text-sm font-semibold text-slate-900 dark:text-slate-100">
                              {t(step.title)}
                            </span>
                          </div>
                          {owner && (
                            <span className="rounded-md bg-slate-100 px-2 py-0.5 font-mono text-[11px] text-slate-600 dark:bg-slate-900 dark:text-slate-400">
                              {t(owner.title)}
                            </span>
                          )}
                        </div>
                        <p className="mt-2 pl-8 text-xs leading-relaxed text-slate-600 dark:text-slate-400">
                          {t(step.detail)}
                        </p>
                        <div className="mt-2.5 flex items-center gap-1.5 pl-8 font-mono text-[11px] text-emerald-700 dark:text-emerald-400">
                          <ArrowRight className="h-3 w-3" />
                          <span>{t(step.artifact)}</span>
                        </div>
                      </button>
                    );
                  })}
                </div>
              </div>
            )}
          </div>

          {/* Right Sticky Module Inspector */}
          <aside className="rounded-2xl border border-slate-200 bg-white p-5 shadow-xs lg:sticky lg:top-24 lg:col-span-4 dark:border-slate-800 dark:bg-slate-900/70">
            <div className="flex items-center gap-2 font-mono text-[11px] font-semibold uppercase tracking-wider text-slate-400 dark:text-slate-500">
              <Cpu className="h-3.5 w-3.5" />
              <span>{locale === 'zh-Hant' ? '模組檢視器' : 'Module Inspector'}</span>
            </div>

            <h3 className="mt-2 text-lg font-bold text-slate-950 dark:text-white">
              {t(selectedNode.title)}
            </h3>
            <div className="mt-1 font-mono text-xs text-sky-600 dark:text-sky-400">
              {selectedNode.shortTag}
            </div>

            <p className="mt-3 text-sm leading-relaxed text-slate-600 dark:text-slate-300">
              {t(selectedNode.summary)}
            </p>

            <div className="mt-5 border-t border-slate-200 pt-4 dark:border-slate-800">
              <h4 className="text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400">
                {locale === 'zh-Hant' ? '核心職責' : 'Key Responsibilities'}
              </h4>
              <ul className="mt-2.5 space-y-2 text-xs leading-relaxed text-slate-700 dark:text-slate-300">
                {selectedNode.responsibilities[locale].map((item, idx) => (
                  <li key={idx} className="flex gap-2">
                    <span className="mt-1.5 h-1.5 w-1.5 shrink-0 rounded-full bg-sky-500" />
                    <span>{item}</span>
                  </li>
                ))}
              </ul>
            </div>

            <div className="mt-5 border-t border-slate-200 pt-4 dark:border-slate-800">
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

            {selectedNode.connectsTo.length > 0 && (
              <div className="mt-5 border-t border-slate-200 pt-4 dark:border-slate-800">
                <h4 className="text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400">
                  {locale === 'zh-Hant' ? '下游依賴模組' : 'Connects To'}
                </h4>
                <div className="mt-2 flex flex-wrap gap-1.5">
                  {selectedNode.connectsTo.map((targetId) => {
                    const target = ARCH_NODES.find((n) => n.id === targetId);
                    if (!target) return null;
                    return (
                      <button
                        key={targetId}
                        type="button"
                        onClick={() => onSelectNode(targetId)}
                        className="inline-flex items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-2.5 py-1 text-xs font-medium text-slate-700 transition hover:border-sky-400 hover:text-sky-700 dark:border-slate-700 dark:bg-slate-800/80 dark:text-slate-200 dark:hover:border-sky-500 dark:hover:text-sky-300"
                      >
                        <ArrowRight className="h-3 w-3" />
                        <span>{t(target.title)}</span>
                      </button>
                    );
                  })}
                </div>
              </div>
            )}
          </aside>
        </div>
      </div>
    </section>
  );
}
