// An input's validation rules (ValidationRule on the server): required, a minimum or maximum
// length, and patterns, built in (email, url) or a custom regular expression the whole value must
// match. An empty value only fails Required. The built-in patterns are here so the model builder
// can use them too later.
import type { JsonValue, ValidationRule } from '../../api'

export const patterns: Record<string, { label: string; regex: RegExp; message: string }> = {
  email: { label: 'Email', regex: /^[^\s@]+@[^\s@]+\.[^\s@]+$/, message: 'Enter an email address, such as name@example.com.' },
  url: { label: 'URL', regex: /^https?:\/\/[^\s/$.?#][^\s]*$/i, message: 'Enter a web address, such as https://example.com.' }
}

export const ruleKinds: { rule: ValidationRule['rule']; label: string; once: boolean }[] = [
  { rule: 'required', label: 'Required', once: true },
  { rule: 'minLength', label: 'Min length', once: true },
  { rule: 'maxLength', label: 'Max length', once: true },
  { rule: 'pattern', label: 'Pattern', once: false }
]

/** An input's rules, from its property. */
export function rulesOf(value: JsonValue | undefined): ValidationRule[] {
  return Array.isArray(value) ? value as unknown as ValidationRule[] : []
}

const characters = (n: number) => `${n.toLocaleString()} ${n === 1 ? 'character' : 'characters'}`

/** The message a rule shows when it isn't met. */
export function ruleMessage(rule: ValidationRule) {
  if (rule.message) return rule.message
  switch (rule.rule) {
    case 'required': return 'This is required.'
    case 'minLength': return `At least ${characters(rule.length ?? 0)}.`
    case 'maxLength': return `At most ${characters(rule.length ?? 0)}.`
    default: return rule.pattern && patterns[rule.pattern] ? patterns[rule.pattern]!.message : "This isn't in the right format."
  }
}

/** What's wrong with a value under these rules (the first rule it fails); null when it's fine. */
export function validate(value: string, rules: ValidationRule[]): string | null {
  for (const rule of rules) {
    if (rule.rule === 'required') {
      if (!value.trim()) return ruleMessage(rule)
      continue
    }
    if (!value) continue
    if (rule.rule === 'minLength' && value.length < (rule.length ?? 0)) return ruleMessage(rule)
    if (rule.rule === 'maxLength' && value.length > (rule.length ?? Infinity)) return ruleMessage(rule)
    if (rule.rule === 'pattern') {
      let regex: RegExp | null = rule.pattern && rule.pattern !== 'custom' ? patterns[rule.pattern]?.regex ?? null : null
      if (rule.pattern === 'custom' && rule.regex) {
        try {
          regex = new RegExp(`^(?:${rule.regex})$`)
        } catch {
          regex = null
        }
      }
      if (regex && !regex.test(value)) return ruleMessage(rule)
    }
  }
  return null
}
