// The Studio as an installable app: its service worker (public/sw.js, which shows the offline page
// when a page is opened without a connection), and, while it's open, a notice when the connection
// drops that stays until it's back.
import { useToast } from '@ternarytech-io/gears-ui'

export function startPwa() {
  if ('serviceWorker' in navigator && window.isSecureContext)
    navigator.serviceWorker.register('/sw.js').catch(() => { /* Installing is extra: the Studio works without it. */ })

  const toast = useToast()
  let offline: number | null = null
  const dropped = () => {
    if (offline != null) return
    offline = toast.add({
      title: 'You\'re offline.', description: 'Changes can\'t be saved until the connection is back.',
      color: 'warning', icon: 'wifi-off', duration: 0, onClose: () => { offline = null }
    })
  }
  window.addEventListener('offline', dropped)
  window.addEventListener('online', () => {
    if (offline == null) return
    toast.remove(offline)
    toast.add({ title: 'Back online.', color: 'success', icon: 'wifi' })
  })
  if (!navigator.onLine) dropped()
}
