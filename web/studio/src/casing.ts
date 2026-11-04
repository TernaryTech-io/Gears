// Converts text between casing conventions, like Ternary.Data.Conversion's CasingExtensions (C#),
// with the same word boundaries: a lower-to-upper change, digits, and runs of separators (spaces,
// _, -, …). Letters, digits and "other punctuation" (. , ! ? # % & * / @ \ : ; " ') are kept;
// everything else separates words.

/** The Unicode categories the conversions tell apart. */
type Category = 'upper' | 'lower' | 'digit' | 'punctuation' | 'other'

function categoryOf(char: string): Category {
  if (/\p{Lu}/u.test(char)) return 'upper'
  if (/\p{Ll}/u.test(char)) return 'lower'
  if (/\p{Nd}/u.test(char)) return 'digit'
  if (/\p{Po}/u.test(char)) return 'punctuation'
  return 'other'
}

/** Whether a category separates words (anything but letters, digits and other punctuation). */
function isSeparator(category: Category) {
  return category === 'other'
}

/**
 * Walks the words of `value`: `emit(char, startsWord, isFirst)` for each kept character. A word
 * starts at an upper-case letter or digit after a different category, after separators, and at
 * the beginning.
 */
function walk(value: string, startAtBeginning: boolean, emit: (char: string, startsWord: boolean, isFirst: boolean) => void) {
  let current: Category = 'other'
  let startsWord = startAtBeginning
  let isFirst = true
  for (const char of value) {
    const previous = current
    current = categoryOf(char)
    startsWord = (previous !== current && (current === 'upper' || current === 'digit'))
      || (isSeparator(previous) && !isSeparator(current))
      || startsWord
    if (!isSeparator(current)) {
      emit(char, startsWord, isFirst)
      isFirst = false
      startsWord = false
    }
  }
}

/** Joins the words with `separator`, each word's first letter cased by `first`, the rest by `rest`. */
function separated(value: string, separator: string, first: (c: string) => string, rest: (c: string) => string) {
  let out = ''
  walk(value, true, (char, startsWord, isFirst) => {
    if (startsWord && !isFirst) out += separator
    out += startsWord ? first(char) : rest(char)
  })
  return out
}

const upper = (c: string) => c.toUpperCase()
const lower = (c: string) => c.toLowerCase()

/** `PascalCase`. */
export function toPascalCase(value: string) {
  let out = ''
  walk(value, true, (char, startsWord) => { out += startsWord ? upper(char) : lower(char) })
  return out
}

/** `camelCase`. */
export function toCamelCase(value: string) {
  let out = ''
  walk(value, false, (char, startsWord, isFirst) => { out += startsWord && !isFirst ? upper(char) : lower(char) })
  return out
}

/** `_camelCase`. */
export function toUnderscoreCamelCase(value: string) {
  return '_' + toCamelCase(value)
}

/** `kebab-case`. */
export function toKebabCase(value: string) { return separated(value, '-', lower, lower) }

/** `snake_case`. */
export function toSnakeCase(value: string) { return separated(value, '_', lower, lower) }

/** `MACRO_CASE`. */
export function toMacroCase(value: string) { return separated(value, '_', upper, upper) }

/** `Train-Case`. */
export function toTrainCase(value: string) { return separated(value, '-', upper, lower) }

/** `Title Case` (words separated by spaces). */
export function toTitleCase(value: string) { return separated(value, ' ', upper, lower) }

/** The casing conventions, as Ternary.Data's `CasingOption` names them. */
export type CasingOption = 'None' | 'SnakeCase' | 'KebabCase' | 'UpperCase' | 'LowerCase' | 'TrainCase' | 'CamelCase'
  | 'PascalCase' | 'TitleCase' | 'MacroCase' | 'UnderScoreCamelCase'

/** Converts `value` to `option`; `None` returns it unchanged. */
export function toCase(value: string, option: CasingOption) {
  switch (option) {
    case 'SnakeCase': return toSnakeCase(value)
    case 'KebabCase': return toKebabCase(value)
    case 'UpperCase': return value.toUpperCase()
    case 'LowerCase': return value.toLowerCase()
    case 'TrainCase': return toTrainCase(value)
    case 'CamelCase': return toCamelCase(value)
    case 'PascalCase': return toPascalCase(value)
    case 'TitleCase': return toTitleCase(value)
    case 'MacroCase': return toMacroCase(value)
    case 'UnderScoreCamelCase': return toUnderscoreCamelCase(value)
    default: return value
  }
}

/** Removes punctuation and symbols (`!@#$%^&*()_-+=,<>?/[{}]|\~`:;"'`), like `Sanitize` in C#. */
export function sanitize(value: string) {
  return value.replace(/[!@#$%^&*()_\-+=,<>?/[{}\]|\\~`:;"']/g, '')
}

/**
 * A C# identifier for what a person typed, in PascalCase: "first name" → FirstName, "unit-price"
 * → UnitPrice, "FIRST_NAME" and "First_name" → FirstName. Letters and digits alone only get their
 * first letter capitalized, so names like SKU or OrderID stay as they are. Anything an identifier
 * can't hold is dropped. Check the result with {@link identifierProblem}: it can still start with
 * a digit.
 */
export function toIdentifier(value: string) {
  const trimmed = value.trim()
  if (/^\p{L}[\p{L}\p{Nd}]*$/u.test(trimmed)) return trimmed[0].toUpperCase() + trimmed.slice(1)
  return toPascalCase(trimmed).replace(/[^\p{L}\p{Nd}_]/gu, '')
}

/** Why `name` can't be an identifier, or `null` when it can: it must start with a letter or `_`. */
export function identifierProblem(name: string): string | null {
  if (name.length === 0) return 'Give it a name.'
  return /^[\p{L}_]/u.test(name) ? null : 'Start the name with a letter.'
}
