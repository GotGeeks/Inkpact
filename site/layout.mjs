// What is around every page of the website: the head, the bar at the top and the footer.
import { escapeHtml } from './markdown.mjs'
import { REPOSITORY, SITE, brandName, icon } from './repo.mjs'

const NAV = [
  ['features', 'features.html', 'Features'],
  ['guides', 'guides/index.html', 'Guides'],
  ['screenshots', 'screenshots.html', 'Screenshots'],
]

/** Nothing from elsewhere is loaded, and there are no scripts or styles in the pages themselves, as in the app. */
const POLICY =
  "default-src 'none'; img-src 'self'; style-src 'self'; script-src 'self'; base-uri 'none'; form-action 'none'"

/** `path` is the page's place on the site; `root` leads from the page to the site's root (an address, for the page of a 404). */
export function layout({ title, description, path, nav, body, root = '../'.repeat(path.split('/').length - 1) }) {
  const home = path === 'index.html'
  const full = home ? title : `${title} · Inkpact`
  const address = SITE + (home ? '' : path.replace(/index\.html$/, ''))
  const about = escapeHtml(description)
  return `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta http-equiv="Content-Security-Policy" content="${POLICY}">
<meta name="color-scheme" content="light dark">
<title>${escapeHtml(full)}</title>
<meta name="description" content="${about}">
<link rel="canonical" href="${address}">
<meta property="og:type" content="website">
<meta property="og:site_name" content="Inkpact">
<meta property="og:title" content="${escapeHtml(full)}">
<meta property="og:description" content="${about}">
<meta property="og:url" content="${address}">
<meta property="og:image" content="${SITE}assets/social-preview.png">
<meta property="og:image:width" content="1280">
<meta property="og:image:height" content="640">
<meta property="og:image:alt" content="The logo of Inkpact: the nib of a pen in two tones, and the name">
<meta name="twitter:card" content="summary_large_image">
<link rel="icon" href="${root}icons/logo.svg" type="image/svg+xml">
<link rel="apple-touch-icon" href="${root}icons/apple-touch-icon.png">
<link rel="stylesheet" href="${root}assets/tokens.css">
<link rel="stylesheet" href="${root}assets/site.css">
<script type="module" src="${root}assets/site.js"></script>
</head>
<body>
<a class="skip" href="#main">Skip to the content</a>
<header class="top">
<div class="wide top-inner">
<a class="brand" href="${root}index.html"><img src="${root}icons/logo.svg" alt="" width="28" height="28">${brandName()}</a>
<nav aria-label="Main">
${NAV.map(([key, href, label]) => `<a href="${root}${href}"${key === nav ? ' aria-current="page"' : ''}>${label}</a>`).join('\n')}
<a href="${REPOSITORY}">GitHub</a>
</nav>
</div>
</header>
<main id="main">
${body}
</main>
<footer class="foot">
<div class="wide foot-inner">
<div>
<p class="brand"><img src="${root}icons/logo.svg" alt="" width="28" height="28">${brandName()}</p>
<p>Inkpact is free software under the <a href="${REPOSITORY}/blob/main/LICENSE">AGPL-3.0</a>. This site sets no cookies and counts nobody.</p>
</div>
<ul>
<li><a href="${root}guides/install.html">Install</a></li>
<li><a href="${REPOSITORY}/releases">Releases</a></li>
<li><a href="${REPOSITORY}/discussions">Discussions</a></li>
<li><a href="${REPOSITORY}/issues">Report a problem</a></li>
<li><a href="${root}brand.html">Brand</a></li>
<li><a href="${REPOSITORY}/blob/main/.github/SECURITY.md">Security</a></li>
</ul>
</div>
</footer>
</body>
</html>
`
}

export { icon }
