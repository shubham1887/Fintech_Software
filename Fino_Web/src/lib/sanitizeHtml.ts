/**
 * Makes admin-authored HTML (the public website's page sections) safe to put on the page.
 *
 * That HTML is typed into a rich-text box by whoever runs the panel and is then shown to every
 * anonymous visitor, so one compromised or careless admin account must not become script running
 * in every visitor's browser. This is an allow-list, not a block-list: only the tags and attributes
 * a formatted article needs survive; everything else - script, iframe, event handlers, javascript:
 * links, inline styles that can fetch - is dropped.
 */

const ALLOWED_TAGS = new Set([
  'a', 'abbr', 'b', 'blockquote', 'br', 'caption', 'code', 'col', 'colgroup', 'dd', 'div', 'dl', 'dt',
  'em', 'figcaption', 'figure', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'hr', 'i', 'img', 'li', 'mark',
  'ol', 'p', 'pre', 's', 'small', 'span', 'strong', 'sub', 'sup', 'table', 'tbody', 'td', 'tfoot',
  'th', 'thead', 'tr', 'u', 'ul',
]);

/** Dropped together with everything inside them. */
const DROP_WITH_CONTENT = new Set([
  'script', 'style', 'object', 'embed', 'template', 'noscript', 'svg', 'math', 'form',
  'textarea', 'select', 'button', 'input', 'link', 'meta', 'base', 'frame', 'frameset', 'applet',
]);

const ALLOWED_ATTRS: Record<string, Set<string>> = {
  '*': new Set(['class', 'title', 'dir', 'lang', 'align']),
  a: new Set(['href', 'target', 'rel']),
  img: new Set(['src', 'alt', 'width', 'height', 'loading']),
  td: new Set(['colspan', 'rowspan']),
  th: new Set(['colspan', 'rowspan', 'scope']),
  col: new Set(['span']),
  ol: new Set(['start', 'type']),
};

/** Video and map embeds an article may carry. Kept in step with frame-src in the Content-Security-Policy. */
const EMBED_HOSTS = [
  'https://www.youtube.com/embed/',
  'https://www.youtube-nocookie.com/embed/',
  'https://player.vimeo.com/video/',
  'https://www.google.com/maps/embed',
];

/** A CSS value that cannot load anything or run anything. */
const SAFE_STYLE_PROPS = new Set([
  'color', 'background-color', 'font-size', 'font-weight', 'font-style', 'text-align',
  'text-decoration', 'line-height', 'margin', 'margin-top', 'margin-bottom', 'margin-left',
  'margin-right', 'padding', 'padding-top', 'padding-bottom', 'padding-left', 'padding-right',
  'width', 'max-width', 'height', 'border', 'border-radius', 'list-style-type', 'vertical-align',
]);

function safeUrl(value: string, forImage: boolean): string | null {
  const v = value.trim();
  // Control characters and whitespace are how "java\nscript:" gets past a naive check.
  // eslint-disable-next-line no-control-regex
  const compact = v.replace(/[\u0000- \u007f-\u009f]/g, '').toLowerCase();
  if (compact.startsWith('http://') || compact.startsWith('https://') || compact.startsWith('//')) return v;
  if (compact.startsWith('/') || compact.startsWith('#') || compact.startsWith('./') || compact.startsWith('../')) return v;
  if (!forImage && (compact.startsWith('mailto:') || compact.startsWith('tel:'))) return v;
  if (forImage && /^data:image\/(png|jpe?g|gif|webp);base64,/.test(compact)) return v;
  // A bare relative path ("about.html") has no scheme; anything with one that is not listed is refused.
  if (!/^[a-z][a-z0-9+.-]*:/.test(compact)) return v;
  return null;
}

function safeStyle(value: string): string {
  return value
    .split(';')
    .map((decl) => {
      const i = decl.indexOf(':');
      if (i < 0) return '';
      const prop = decl.slice(0, i).trim().toLowerCase();
      const val = decl.slice(i + 1).trim();
      if (!SAFE_STYLE_PROPS.has(prop)) return '';
      if (/url\(|expression\(|javascript:|@import|\\|</i.test(val)) return '';
      return `${prop}: ${val}`;
    })
    .filter(Boolean)
    .join('; ');
}

function clean(node: Node, doc: Document): void {
  for (const child of Array.from(node.childNodes)) {
    if (child.nodeType === Node.TEXT_NODE) continue;
    if (child.nodeType !== Node.ELEMENT_NODE) { child.remove(); continue; }

    const el = child as Element;
    const tag = el.tagName.toLowerCase();

    // The one embed an article legitimately carries: a video or a map, from a short list of hosts.
    if (tag === 'iframe') {
      const src = (el.getAttribute('src') ?? '').trim();
      if (!EMBED_HOSTS.some((host) => src.toLowerCase().startsWith(host))) { el.remove(); continue; }
      const frame = doc.createElement('iframe');
      frame.setAttribute('src', src);
      frame.setAttribute('loading', 'lazy');
      frame.setAttribute('referrerpolicy', 'strict-origin-when-cross-origin');
      frame.setAttribute('allowfullscreen', '');
      for (const name of ['width', 'height', 'title', 'class']) {
        const v = el.getAttribute(name);
        if (v) frame.setAttribute(name, v);
      }
      el.replaceWith(frame);
      continue;
    }

    if (DROP_WITH_CONTENT.has(tag)) { el.remove(); continue; }

    if (!ALLOWED_TAGS.has(tag)) {
      // Unknown wrapper: keep what it contains, lose the element itself.
      clean(el, doc);
      el.replaceWith(...Array.from(el.childNodes));
      continue;
    }

    for (const attr of Array.from(el.attributes)) {
      const name = attr.name.toLowerCase();
      if (name === 'style') {
        const style = safeStyle(attr.value);
        if (style) el.setAttribute('style', style); else el.removeAttribute(attr.name);
        continue;
      }
      const allowed = ALLOWED_ATTRS['*'].has(name) || ALLOWED_ATTRS[tag]?.has(name);
      if (!allowed) { el.removeAttribute(attr.name); continue; }
      if (name === 'href' || name === 'src') {
        const url = safeUrl(attr.value, tag === 'img');
        if (url === null) el.removeAttribute(attr.name); else el.setAttribute(name, url);
      }
    }

    if (tag === 'a' && el.getAttribute('target') === '_blank') el.setAttribute('rel', 'noopener noreferrer');

    clean(el, doc);
  }
}

export function sanitizeHtml(html: string | null | undefined): string {
  if (!html) return '';
  if (typeof DOMParser === 'undefined') return '';
  // Parsed into an inert document: nothing in it loads or runs while it is being cleaned.
  const doc = new DOMParser().parseFromString(`<!doctype html><body>${html}`, 'text/html');
  clean(doc.body, doc);
  return doc.body.innerHTML;
}
