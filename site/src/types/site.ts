export type Locale = 'zh-Hant' | 'en';

export type ThemePreference = 'system' | 'light' | 'dark';

export interface LocalizedText {
  'zh-Hant': string;
  en: string;
}

export interface FeatureSlot {
  id: string;
  title: LocalizedText;
  summary: LocalizedText;
  description: LocalizedText;
  screenshot: Record<'light' | 'dark', ImageMetadata>;
  screenshotSize: { width: number; height: number };
  screenshotAlt: LocalizedText;
  /** Architecture node IDs highlighted when this feature is active */
  linkedNodeIds: string[];
  /** Optional default data flow ID to pair with this feature slot */
  linkedFlowId?: string;
}

export type ArchLayerId = 'presentation' | 'application' | 'core' | 'plugins';

export interface ArchLayer {
  id: ArchLayerId;
  order: number;
  label: LocalizedText;
  subtitle: LocalizedText;
  accent: 'sky' | 'indigo' | 'emerald' | 'amber';
}

export interface ArchNode {
  id: string;
  layer: ArchLayerId;
  title: LocalizedText;
  shortTag: string;
  summary: LocalizedText;
  responsibilities: {
    'zh-Hant': string[];
    en: string[];
  };
  keyFiles: string[];
  connectsTo: string[];
}

export interface DataFlowStep {
  step: number;
  nodeId: string;
  title: LocalizedText;
  detail: LocalizedText;
  artifact: LocalizedText;
}

export interface DataFlow {
  id: string;
  code: string;
  title: LocalizedText;
  subtitle: LocalizedText;
  steps: DataFlowStep[];
}

export interface TechStackItem {
  name: string;
  version?: string;
  role: LocalizedText;
}

export interface TechStackCategory {
  id: string;
  title: LocalizedText;
  description: LocalizedText;
  items: TechStackItem[];
}

export interface ChallengeSlot {
  id: string;
  code: string;
  slotKey: string;
}
