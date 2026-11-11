// An HTML component's HTML and CSS, made safe to draw: DOMPurify drops scripts, on… attributes,
// forms, frames, objects and embeds, and addresses that aren't https, a path on the app, #… or
// mailto: (the server refuses the same on save, PageRules.HtmlProblem). Its CSS loses @import,
// scripts and url()s that aren't https or the app's own. Values from expressions are escaped
// before they go in (escapeHtml).
import DOMPurify from 'dompurify'

const refused = ['script', 'form', 'iframe', 'frame', 'frameset', 'object', 'embed', 'applet', 'base', 'meta', 'link', 'input', 'select', 'textarea', 'noscript', 'style']
// https, a path on the app (not //host), #…, mailto:.
const safeAddress = /^(?:https:|mailto:|#|\/(?!\/))/i

/** Text made safe to put in HTML (an expression's value). */
export function escapeHtml(text: string): string {
  return text.replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]!))
}

/** The HTML as it's drawn: cleaned of what isn't allowed. */
export function cleanHtml(html: string): string {
  return DOMPurify.sanitize(html, {
    FORBID_TAGS: refused,
    FORBID_ATTR: ['formaction', 'action', 'srcdoc', 'ping'],
    ALLOWED_URI_REGEXP: safeAddress,
    ALLOW_DATA_ATTR: true,
    RETURN_TRUSTED_TYPE: false
  }) as string
}

/** The CSS as it's drawn: no @import, no scripts, and only https or the app's own url()s. */
export function cleanCss(css: string): string {
  return css
    .replace(/@import[^;]*;?/gi, '')
    .replace(/expression\s*\(|javascript:/gi, '')
    .replace(/url\(\s*(['"]?)([^)'"]*)\1\s*\)/gi, (whole, _q, address: string) => (/^(?:https:|\/(?!\/))/i.test(address.trim()) ? whole : 'none'))
}

// A style attribute's url()s, as the CSS's.
// No data: addresses either (DOMPurify keeps them on images by default).
DOMPurify.addHook('uponSanitizeAttribute', (_node, data) => {
  if (data.attrName === 'style') data.attrValue = cleanCss(data.attrValue)
  else if (/^\s*data:/i.test(data.attrValue) && ['src', 'href', 'srcset', 'poster', 'xlink:href'].includes(data.attrName)) data.keepAttr = false
})

// The page's own style sheets (Tabler, Gears UI), copied once and shared by every HTML component's
// shadow root, so the theme's classes (btn, card, table) work inside too.
let shared: { count: number; sheets: CSSStyleSheet[] } | null = null
export function pageSheets(): CSSStyleSheet[] {
  if (shared && shared.count === document.styleSheets.length) return shared.sheets
  const sheets = [...document.styleSheets].map(s => {
    try {
      const copy = new CSSStyleSheet()
      // Tabler's `:host, :root` defaults would match the shadow's host and reset the theme there
      // (its light scheme, its accent): inside, they match nothing, and the app's carry through.
      copy.replaceSync([...s.cssRules].map(r => r.cssText).filter(t => !t.startsWith('@import')).map(t => t.replace(/:host(?![-\w(])/g, ':root')).join('\n'))
      return copy
    } catch {
      // Another site's sheet (a font's) can't be read.
      return null
    }
  }).filter((s): s is CSSStyleSheet => !!s)
  shared = { count: document.styleSheets.length, sheets }
  return sheets
}
