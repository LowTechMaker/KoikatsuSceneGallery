import { defineConfig } from 'astro/config';

// GitHub Pages project site: https://lowtechmaker.github.io/KoikatsuSceneGallery/
export default defineConfig({
  site: 'https://lowtechmaker.github.io',
  base: '/KoikatsuSceneGallery',
  trailingSlash: 'always',
  build: { format: 'directory' },
  devToolbar: { enabled: false },
});
