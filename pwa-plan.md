# Progressive web app plan

Making the Studio, and later the apps Gears builds, installable as apps: their own window and an
icon on the home screen, dock or Start menu.

**Offline** is only a notice. A page opened without a connection shows the offline page, and while
a page is open a toast says the connection dropped and when it's back. Nothing is cached for use
offline: no data on the device and no queued saves.

## Phase 1: the Studio (done)

- [x] `web/studio/public/manifest.webmanifest`: Gears Studio, standalone, starting at `/projects`,
  scope `/`, theme color `#3673d1`.
- [x] Icons in `web/studio/public/icons/`: 192 and 512 pixels, a maskable 512 (white background,
  room for a circle or rounded-square crop) and the Apple touch icon (180).
  - [ ] Replace them with ones made from a large original logo (an SVG, or 1024 pixels or more).
    These are enlarged from the 128-pixel `gears-logo.png`, so they're a little soft.
- [x] `index.html`: the manifest link, the Apple touch icon and `theme-color`.
- [x] `public/sw.js`: a service worker that caches only the offline page and the logo. A page
  opened without a connection gets `offline.html`. Everything else goes to the server as before,
  so a deploy needs no update step.
- [x] `public/offline.html`: "You're offline", with Try again. It reloads by itself when the
  connection is back.
- [x] `src/pwa.ts`: registers the service worker. A toast says "You're offline" and stays until
  the connection is back, then says "Back online."
- [x] Server (`GearsServer.cs`): `.webmanifest` is served as `application/manifest+json`.
  `sw.js`, the manifest, `index.html` and `offline.html` are sent with `no-cache`, including
  `index.html` from the fallback route.
- [x] e2e: `pwa.spec.ts`. Service workers are blocked in every other spec
  (`playwright.config.ts`), because `page.route` doesn't see what a service worker fetches.
- [ ] Try installing it on Chrome or Edge on the desktop, Android, and iOS Safari (Share › Add to
  Home Screen). Installing needs HTTPS outside localhost.

## Phase 2: the app (later)

The long-term plan is for the app to run outside the Studio. Right now it's the Studio's
`AppView`, at `/projects/{id}/app/{env}/…`. Build its PWA support for where it's going, not into
the Studio:

- **Its own origin.** Running outside the Studio, each app has its own address (a domain, or a
  path the Gears server or the app itself serves). That address is where its manifest, service
  worker and offline page live, and its scope is the app, not the Studio.
- **A manifest per app and environment**, built from what Gears knows: the project name (the
  app's name), the theme's primary color for `theme_color`, its background for
  `background_color`, and the start page from the navigation's first page.
- **Icons from the app's logo**, resized to 192, 512, maskable 512 and Apple 180 when the logo is
  uploaded or when the app is built. With no logo, they're made from the project's initials, as
  the app's header shows them. This needs image resizing on the server (or at build).
- **The app's `index.html`** carries the manifest link, `theme-color`, the Apple touch icon and the
  title, all in the page as it's served. Browsers read the manifest link at load, so adding it
  later from Vue isn't reliable.
- **A service worker like the Studio's**, caching only the offline page, with that app's name and
  logo on it. The same toast while a page is open.
- **Sign-in in an installed app:** cookie sessions work. External logins, which redirect to
  another site, may leave the installed window on iOS; check where they return.
- **Until it runs outside the Studio:** installing an app from its Studio address would give an
  app scoped inside the Studio's. Wait for the move rather than build that twice.

## Log

- 2026-12-06: Phase 1 done: the Studio is installable, with the offline page and toast.
