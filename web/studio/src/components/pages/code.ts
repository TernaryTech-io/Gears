// A Code editor's language: the one chosen, or (Auto detect) what the code looks like: JSON when it
// parses as JSON, SQL when it starts with a statement, C# when it has C#'s marks, plain text
// otherwise. Names are Monaco's.

export function detectLanguage(code: string): string {
  const text = code.trim()
  if (!text) return 'plaintext'
  if (/^[[{]/.test(text)) {
    try {
      JSON.parse(text)
      return 'json'
    } catch { /* not JSON */ }
  }
  if (/^(select|insert|update|delete|with|create|alter|drop|merge|exec|declare)\b/i.test(text)) return 'sql'
  if (/\b(using\s+[\w.]+;|namespace\s+[\w.]+|(public|private|internal|protected)\s+(sealed\s+|static\s+|partial\s+)*(class|record|interface|struct|enum)\b|var\s+\w+\s*=)/.test(text)) return 'csharp'
  if (/^[[{]/.test(text)) return 'json'
  return 'plaintext'
}

/** The Monaco language for a Code editor's Language property and code. */
export function languageOf(language: string, code: string) {
  return ['json', 'sql', 'csharp'].includes(language) ? language : detectLanguage(code)
}

export const languageLabels: Record<string, string> = { json: 'JSON', sql: 'SQL', csharp: 'C#', plaintext: 'Text' }
