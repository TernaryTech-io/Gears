/** A short description of a browser from its user agent: "Firefox on Linux". */
export function describeAgent(agent: string | null): string {
  if (!agent) return 'Unknown browser'
  const browser = /Edg\//.test(agent) ? 'Edge' : /OPR\//.test(agent) ? 'Opera' : /Firefox\//.test(agent) ? 'Firefox'
    : /Chrome\//.test(agent) ? 'Chrome' : /Safari\//.test(agent) ? 'Safari' : null
  const os = /Windows/.test(agent) ? 'Windows' : /iPhone|iPad/.test(agent) ? 'iOS' : /Mac OS X/.test(agent) ? 'macOS'
    : /Android/.test(agent) ? 'Android' : /Linux/.test(agent) ? 'Linux' : null
  return browser && os ? `${browser} on ${os}` : browser ?? os ?? agent.slice(0, 40)
}

/** Up to two initials for an avatar: "Ada Lovelace" → "AL". */
export function initials(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean)
  if (parts.length === 0) return '?'
  return (parts.length === 1 ? parts[0].slice(0, 2) : parts[0][0] + parts[parts.length - 1][0]).toUpperCase()
}

/**
 * What to tell someone whose sign-in or link through an identity provider was refused, from the
 * reason Gears sends back (`/login?sso=…`, `/account?link=…`). The sign-in log has the details.
 */
export function ssoProblem(code: string): string {
  const problems: Record<string, string> = {
    SsoFailed: 'The identity provider\'s answer didn\'t pass Gears\' checks. Try again, or ask an admin to look at the sign-in log.',
    NotLinked: 'No Gears user is linked to this account. Ask an admin, or sign in another way and link it from your Account page.',
    EmailTaken: 'Another Gears user has this account\'s email. Sign in as that user and link the identity provider from your Account page.',
    NoEmail: 'The identity provider didn\'t send an email address, and Gears needs one.',
    EmailNotVerified: 'The identity provider hasn\'t verified this account\'s email.',
    DomainNotAllowed: 'This account\'s email domain isn\'t one this identity provider lets in.',
    NoRoom: 'The license has no room for another user. Ask an admin.',
    MfaRequired: 'Sign in at the identity provider with a second factor, such as a passkey or a code.',
    Disabled: 'This account is disabled.',
    AlreadyLinked: 'That account is already linked to another Gears user, or you\'re already linked to another account at this identity provider.',
    NoMapping: 'None of your groups at the identity provider gives access to Gears. Ask an admin.',
    Expired: 'The link request expired. Try again.'
  }
  return problems[code] ?? 'The sign-in didn\'t go through.'
}
