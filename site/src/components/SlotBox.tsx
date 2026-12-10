import type { ReactNode } from 'react';

interface SlotBoxProps {
  slotKey: string;
  hint?: string;
  className?: string;
  children?: ReactNode;
}

/**
 * Reusable wireframe placeholder container for skeleton sections (01, 02, 05, 06).
 * Displays a clear monospace slot identifier without filling real copy.
 */
export function SlotBox({ slotKey, hint, className = '', children }: SlotBoxProps) {
  return (
    <div
      data-slot={slotKey}
      className={`rounded-xl border border-dashed border-slate-300/90 bg-slate-100/60 p-4 dark:border-slate-700/90 dark:bg-slate-900/50 ${className}`}
    >
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="font-mono text-xs font-medium tracking-wide text-slate-500 dark:text-slate-400">
          [{slotKey}]
        </span>
        {hint && (
          <span className="font-mono text-[11px] text-slate-400 dark:text-slate-500">
            {hint}
          </span>
        )}
      </div>
      {children}
    </div>
  );
}

export function SkeletonLines({ lines = 3 }: { lines?: number }) {
  const widths = ['w-full', 'w-11/12', 'w-4/5', 'w-3/4', 'w-2/3'];
  return (
    <div className="mt-3 space-y-2" aria-hidden="true">
      {Array.from({ length: lines }).map((_, idx) => (
        <div
          key={idx}
          className={`h-2.5 rounded-full bg-slate-200/90 dark:bg-slate-800 ${widths[idx % widths.length]}`}
        />
      ))}
    </div>
  );
}
