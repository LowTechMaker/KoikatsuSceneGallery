import type { LocalizedText } from '../types/site';

export const HERO_CONTENT = {
  badge: {
    'zh-Hant': 'Windows 10/11 · WinUI 3 · .NET 10 · v0.5.0',
    en: 'Windows 10/11 · WinUI 3 · .NET 10 · v0.5.0',
  } satisfies LocalizedText,
  title: 'KoikatsuSceneGallery',
  tagline: {
    'zh-Hant':
      '收集，然後開導。',
    en:
      'Collect, then masturbate.',
  } satisfies LocalizedText,
  ctaPrimary: {
    'zh-Hant': '探索核心功能',
    en: 'Explore Features',
  } satisfies LocalizedText,
  ctaSecondary: {
    'zh-Hant': '查看系統架構',
    en: 'System Architecture',
  } satisfies LocalizedText,
};

export interface OverviewCard {
  id: string;
  eyebrow: LocalizedText;
  title: LocalizedText;
  body: LocalizedText;
}

export const OVERVIEW_CARDS: OverviewCard[] = [
  {
    id: 'problem',
    eyebrow: { 'zh-Hant': '我想解決的問題', en: 'Problem that I want to solve' },
    title: {
      'zh-Hant': '三萬張卡片收藏，但是不知道在哪裡',
      en: '30K cards without organized.',
    },
    body: {
      'zh-Hant':
        '卡片散落在下載、聊天軟體、硬碟上某個資料夾裡面，我已經被整理搞得筋疲力盡了。',
      en: 'Cards buried in downloads, chat and somewhere on my drive. I‵m fed up with organizing and drag `n drop all of the cards',
    },
  },
  {
    id: 'method',
    eyebrow: { 'zh-Hant': '不知道這張卡是誰的', en: 'I don‵t know who made this card.' },
    title: {
      'zh-Hant': '卡片收到最後變成一坨又一坨的屎山',
      en: 'Collecting all these cards makes me feel uncomfortable.',
    },
    body: {
      'zh-Hant':
        '我喜歡收集卡片，不管是我的朋友私下發給我，或是我自己上網找的。但我需要一個工具，可以幫我（半）自動管理這些卡片',
      en: 'I enjoy collecting all these special cards, either online or exchangewith my friends, but I want something that can (semi-) automatically organize my cards.',
    },
  },
  {
    id: 'sowhatibuild',
    eyebrow: { 'zh-Hant': '所以我打造了：', en: 'So I build this.' },
    title: {
      'zh-Hant': 'KoikatsuSceneGallery',
      en: 'KoikatsuSceneGallery',
    },
    body: {
      'zh-Hant':
        '收集線上或朋友的卡片，它會幫你用最快速的方式整理線上的，提供必要的工具協助你整理朋友卡片，讓你在道館之旅上暢行無阻。',
      en: 'Become a Koikatsu master, collect card from online & ur friends. It`ll help you organize online cards automatically, give you pages to help you organize friends`, makes your masturbate journey as elegant as f**k.',
    },
  },
];

export const THIRTY_K_CHALLENGE = {
  eyebrow: {
    'zh-Hant': '核心工程專題 · 30,000+ CARDS SCALE',
    en: 'CORE ENGINEERING CASE STUDY · 30,000+ CARDS SCALE',
  } satisfies LocalizedText,
  title: {
    'zh-Hant': '讓三萬多張卡片，滑起來跟只有三十張一樣順',
    en: 'Making 30,000+ Cards Scroll Like Thirty',
  } satisfies LocalizedText,
  subtitle: {
    'zh-Hant':
      '解碼已經夠快了，但是要怎麼只解碼畫面上顯示的部分？要怎麼確保 WinUI 3 介面不會卡頓或崩潰？',
    en: 'Decoding is fast enough, so how to make it only decode visible cards? How to make sure that WinUI won`t crash and laggy, like Windows 11?',
  } satisfies LocalizedText,
  metrics: [
    {
      value: '30,262+',
      label: { 'zh-Hant': '實測本機卡片量', en: 'Real Local Cards Tested' },
    },
    {
      value: '140 ms',
      label: { 'zh-Hant': '停手後才升級解碼', en: 'Idle Settle Before Decode' },
    },
    {
      value: '4 / 2',
      label: { 'zh-Hant': '快取直讀 / 原圖解碼並發', en: 'Cache Probe / Decode Workers' },
    },
    {
      value: '200 → 1,000',
      label: { 'zh-Hant': '首屏與分批注入 UI', en: 'First Screen & Batch Hydration' },
    },
  ],
  problem: {
    title: { 'zh-Hant': '遇到的瓶頸與致命閃退', en: 'Bottlenecks & Fatal Crash' },
    points: {
      'zh-Hant': [
        '捲動時若逐張從原始 PNG 生成縮圖，隨機磁碟 I/O 立刻塞爆並造成畫面掉幀。',
        '開 App 一次塞進三萬張卡片或逐檔檢查存在性，會讓啟動期畫面完全凍結。',
        '早期縮圖排程使用會觸發 Windows 訊息幫浦的鎖，UI 執行緒等鎖時撞上 WinUI 重入保護直接閃退（0xc000027b）。',
      ],
      en: [
        'Generating thumbnails from raw PNGs during scroll saturates random disk I/O and drops frames.',
        'Hydrating 30k items at once or probing every file on startup freezes the UI thread.',
        'An early lock that pumped Windows messages while waiting on the UI thread tripped WinUI re-entrancy protection and crashed with 0xc000027b.',
      ],
    },
  },
  solution: {
    title: { 'zh-Hant': '核心排程與防當設計', en: 'Scheduling & Crash-Free Design' },
    points: {
      'zh-Hant': [
        '把「滑動中」定義為明確狀態：捲動期只由 4 條輕量工作讀取現成快取；手停 140ms 後才升級為最多 2 並發（佇列上限 128）的原圖解碼。',
        '拆成「可見車道」與「預載車道」，正在看的卡片永遠優先；滑出畫面立即取消過期工作，解碼完成才淡入避免黑閃。',
        '增量掃描以「檔案大小＋寫入時間」跳過未異動 PNG，並改用不處理 Windows 訊息的鎖根治 0xc000027b 閃退。',
      ],
      en: [
        'Treats scrolling as an explicit state: 4 lightweight workers read cached thumbs only; 140ms after settle, unlocks max-2 concurrent raw decoding (128 queue cap).',
        'Splits visible vs. prefetch lanes so on-screen cards always win; cancels off-screen work immediately and swaps placeholders only after decode completes.',
        'Skips unchanged PNGs via file size + LastWriteTime stamps and replaces message-pumping locks to eliminate the 0xc000027b crash.',
      ],
    },
  },
  result: {
    title: { 'zh-Hant': '實際成果與可查紀錄', en: 'Verified Outcome & Records' },
    points: {
      'zh-Hant': [
        '三萬多張真實收藏庫在日常快速捲動、篩選與切換分類時皆維持可操作與穩定，不再出現捲動掉幀或排程閃退。',
        '首屏 200 張立即顯示、後續每批 1,000 張讓出 UI 執行緒，啟動與切換頁面不卡死。',
        '完整排程萃取與 0xc000027b 事故分析皆留存於專案文件，並受自動化測試保護。',
      ],
      en: [
        'Daily fast scrolling, filtering, and switching across 30,000+ real cards stays responsive without frame drops or scheduler crashes.',
        'First-screen 200 cards render immediately while remaining batches of 1,000 yield the UI thread.',
        'Scheduler behavior and lock safety are covered by automated unit tests.',
      ],
    },
    links: [
      {
        label: { 'zh-Hant': '0xc000027b 閃退事故紀錄', en: '0xc000027b Crash Post-Mortem' },
        path: 'docs/crash-2026-09-06.md',
        href: 'https://github.com/LowTechMaker/KoikatsuSceneGallery/blob/master/docs/crash-2026-09-06.md',
      },
      {
        label: { 'zh-Hant': '縮圖排程管線設計', en: 'Thumbnail Pipeline Design' },
        path: 'docs/thumbnail-flow-extraction.md',
        href: 'https://github.com/LowTechMaker/KoikatsuSceneGallery/blob/master/docs/thumbnail-flow-extraction.md',
      },
    ],
  },
};
