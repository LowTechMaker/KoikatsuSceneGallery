import { marked } from 'marked';
import { REPOSITORY_INFO } from './repository';

export interface ReleaseAsset {
  name: string;
  url: string;
  size: number;
}

export interface ReleaseInfo {
  tag: string;
  name: string;
  date: string;
  prerelease: boolean;
  url: string;
  html: string;
  assets: ReleaseAsset[];
}

interface ApiRelease {
  tag_name: string;
  name: string | null;
  published_at: string | null;
  prerelease: boolean;
  draft: boolean;
  html_url: string;
  body: string | null;
  assets: { name: string; browser_download_url: string; size: number }[];
}

let cache: Promise<ReleaseInfo[]> | undefined;

/**
 * Fetches releases once per build. Failure (offline, rate limit) yields an empty list;
 * pages then fall back to static links so the build never depends on the network.
 */
export function getReleases(): Promise<ReleaseInfo[]> {
  cache ??= load();
  return cache;
}

async function load(): Promise<ReleaseInfo[]> {
  const endpoint = `https://api.github.com/repos/${REPOSITORY_INFO.owner}/${REPOSITORY_INFO.name}/releases?per_page=30`;
  const headers: Record<string, string> = {
    Accept: 'application/vnd.github+json',
    'User-Agent': 'KoikatsuSceneGallery-site',
  };
  const token = process.env.GITHUB_TOKEN;
  if (token) headers.Authorization = `Bearer ${token}`;

  try {
    const res = await fetch(endpoint, { headers, signal: AbortSignal.timeout(10_000) });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const data = (await res.json()) as ApiRelease[];
    return data
      .filter((r) => !r.draft)
      .map((r) => ({
        tag: r.tag_name,
        name: r.name?.trim() || r.tag_name,
        date: r.published_at ?? '',
        prerelease: r.prerelease,
        url: r.html_url,
        html: marked.parse(r.body ?? '', { async: false, gfm: true }) as string,
        assets: r.assets.map((a) => ({ name: a.name, url: a.browser_download_url, size: a.size })),
      }));
  } catch (error) {
    console.warn(`[releases] GitHub API unavailable, using static fallback: ${String(error)}`);
    return [];
  }
}

export function formatSize(bytes: number): string {
  if (bytes >= 1024 * 1024) return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
  return `${Math.max(1, Math.round(bytes / 1024))} KB`;
}
