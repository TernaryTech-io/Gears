// A hero's slides (the Slides property kind), as the app, the canvas and the inspector read them:
// each with its id, its label and its background (none, a color, or a picture fitted to the slide),
// and an optional fade: a color strongest at one edge, fading to transparent across the slide.
import type { EnvironmentSlug, HeroSlide, JsonValue } from '../../api'
import { cssColor } from './look'
import { sourceOf, urlOf } from './media/media'

/** The most slides a hero has (ComponentCatalog.MaxSlides). */
export const maxSlides = 12

/** A Slides property's value: its slides, with what isn't set at its default. */
export function slidesOf(value: JsonValue | undefined): HeroSlide[] {
  if (!Array.isArray(value)) return []
  return value.flatMap(v => {
    if (!v || typeof v !== 'object' || Array.isArray(v) || typeof v.id !== 'string' || !v.id) return []
    const background = v.background === 'color' || v.background === 'image' ? v.background : 'none'
    const fade = v.fade === 'bottom' || v.fade === 'top' || v.fade === 'left' || v.fade === 'right' ? v.fade : 'none'
    return [{
      id: v.id, label: String(v.label || v.id), background,
      color: typeof v.color === 'string' ? v.color : null,
      image: v.image && typeof v.image === 'object' && !Array.isArray(v.image) ? sourceOf(v.image) : null,
      fit: v.fit === 'contain' ? 'contain' : 'cover',
      fade, fadeColor: typeof v.fadeColor === 'string' ? v.fadeColor : null
    } satisfies HeroSlide]
  })
}

/** A slide as it's saved: what's at its default is left out. */
export function savedSlide(slide: HeroSlide): HeroSlide {
  const saved: HeroSlide = { id: slide.id, label: slide.label, background: slide.background }
  if (slide.background === 'color' && slide.color) saved.color = slide.color
  if (slide.background === 'image') {
    if (slide.image) saved.image = slide.image
    if (slide.fit === 'contain') saved.fit = 'contain'
  }
  if (slide.fade && slide.fade !== 'none') {
    saved.fade = slide.fade
    if (slide.fadeColor) saved.fadeColor = slide.fadeColor
  }
  return saved
}

/** A slide's background, as CSS. */
export function backgroundOf(slide: HeroSlide, projectId: string, environment: EnvironmentSlug): Record<string, string> {
  if (slide.background === 'color') return { backgroundColor: cssColor(slide.color ?? 'primary', 'transparent') }
  if (slide.background !== 'image' || !slide.image) return {}
  const url = urlOf(slide.image, projectId, environment)
  return url
    ? { backgroundImage: `url(${JSON.stringify(url)})`, backgroundSize: slide.fit === 'contain' ? 'contain' : 'cover', backgroundPosition: 'center', backgroundRepeat: 'no-repeat' }
    : {}
}

const across: Record<string, string> = { bottom: 'to top', top: 'to bottom', left: 'to right', right: 'to left' }
/** A slide's fade, as CSS for a layer over its background; null for none. */
export function fadeOf(slide: HeroSlide): Record<string, string> | null {
  const direction = slide.fade ? across[slide.fade] : undefined
  if (!direction) return null
  return { backgroundImage: `linear-gradient(${direction}, ${cssColor(slide.fadeColor ?? 'default', '#000')}, transparent)` }
}

/** The dots' and arrows' color: white on a picture or a color, the text's otherwise, unless chosen (light or dark). */
export function controlsColor(choice: JsonValue | undefined, slide: HeroSlide | undefined): string {
  if (choice === 'light') return '#fff'
  if (choice === 'dark') return '#000'
  return slide && slide.background !== 'none' ? '#fff' : 'var(--tblr-body-color)'
}
