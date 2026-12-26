# File viewer and share links: a plan (2026-11-28, decided)

Opening a file, in the Studio or in an app, should show it in a viewer rather than download it.
The viewer should be able to share the file as a link: a public one, which needs no sign-in, or
an authenticated one. Builders can turn public links off for a project.

## What there is today

- **Opening a file downloads it.**
  - In the Studio's file explorer (FileExplorerPanel), it opens the file's content address
    (`/api/projects/{id}/environments/{kind}/files/{file}/content`) in a new tab.
  - The app's Files page (AppFilesPage) does the same through the running app's `/files/{id}`.
  - File cells in tables (TableCell) and file fields (FileInputControl) are download links.
- **Viewers that already exist:**
  - Gears UI has `TPdfViewer` (pdf.js), used by the App Builder's PDF component.
  - The App Builder also has image, gallery and presentation components.
  - Audio and video play natively in the browser.
- **Who can see a file** is already worked out per environment: project roles, User Groups, and
  file category grants (File Storage S6).
- **No share links.** Apps have no sign-in of their own yet; their users are Gears users with a
  project role (issue-log #6).

## The library

[vue-files-preview](https://github.com/VueFilesPreview/vue-files-preview) was considered and
isn't used directly:
- The repo has no LICENSE file. Only the npm package declares MIT.
- It unpacks to 83 MB and loads every renderer together.
- It pins its own copy of Vue as a regular dependency.
- Its PowerPoint renderer (`pptx-preview`) has no public source.

It's a thin wrapper, though, and the libraries it wraps are clearly licensed. Gears uses those
directly:

| Files | Renderer |
|---|---|
| Word (.docx) | `@vue-office/docx` (MIT) |
| Excel (.xlsx) | `@vue-office/excel` (MIT) |
| Code, JSON, XML | CodeMirror (MIT) |
| Markdown | `markdown-it` (MIT) |
| PDF | Gears UI's own pdf.js viewer |
| Images, audio, video | native |

## Decisions (the user, 2026-11-28)

1. **Gears builds the viewer's frame, using those libraries.**
   - `TFileViewer` in Gears UI has Gears' own toolbar and loads one renderer per type, only when
     it's needed.
   - Anything without a renderer gets a card that offers the download. That includes PowerPoint
     and Outlook .msg files for now.
2. **An authenticated link never widens access.** It opens only for people who can already see
   the file (roles, User Groups, category grants). Anyone else gets "you don't have access".
3. **Each link's expiry is chosen when it's shared:** 1 day, 7 days, 30 days, or never.
   - Public links default to 7 days; authenticated links default to never.
   - Any link can be revoked.
4. **Anyone who can see a file can share it.**
   - Public links follow the project's switch.
   - Builders and Owners can see and revoke every link in the project.

## Proposed

1. **The viewer (Gears UI).** `TFileViewer` takes a file (name, type, size, and how to read its
   content) and shows:
   - a toolbar: the name, Download, Share (when the host offers it), close, and previous/next
     when it's opened from a list;
   - the renderer for the type, loaded only when needed;
   - a download card when there's no renderer, or when the file is larger than a renderer's
     limit. The limits keep a 500 MB spreadsheet from being loaded into the browser.

   It works both as a full-window dialog and as a page. A Gears UI release follows; the user
   publishes it.
2. **Opening a file opens the viewer, in the Studio and in apps.**
   - The file explorer, the app's Files page, file cells in tables, file fields and gallery
     items open the viewer. Previous/next walks the folder or the list it came from.
   - Download is unchanged everywhere: a Download action or button still downloads.
   - Content is read through the same routes as today, so access checks don't change.
3. **Share links (Core and Server).**
   - A link is kept in the Gears database. It holds:
     - the project, the environment and the file;
     - public or authenticated;
     - when it expires;
     - who made it and when;
     - how many times it's been opened, and when it was last opened;
     - whether it's been revoked.
   - Its token is random and long, and only a hash of it is kept, so a database copy can't open
     links.
   - Routes:
     - create, list and revoke a file's links;
     - list every link in the project (Builders and Owners);
     - read a link's file details and content by its token.
   - A link stops working when it's revoked, when it expires, when the file is deleted, or (for a
     public link) when public links are switched off. Switching public links back on brings back
     the ones that haven't expired.
   - Deleting a file or a project deletes its links (compare issue-log #12).
4. **The public switch.**
   - It's set in `.gears/sharing.json` (`{ "publicLinks": true }`), committed with the project
     and the same in every environment.
   - Public links are allowed when the file is missing.
   - It's set from the project's Settings, beside a list of every link with Revoke.
5. **The share page.**
   - A link opens `/share/{token}`: a small page served by Gears with the viewer, outside the
     Studio's shell and outside the app.
   - A public link shows the file with no sign-in.
   - An authenticated link sends people to sign in first, then checks they can see the file.
   - An expired, revoked or switched-off link shows a plain "this link no longer works", with no
     file details.
6. **Share in the viewer.** Share opens a panel beside the file, inside the viewer (built as a
   panel, not a dialog, because a dialog over the viewer would compete with it for Escape and for
   being on top):
   - public or signed-in (public is greyed out, with the reason, while the switch is off);
   - expiry;
   - Copy link;
   - the file's existing links, with who made them, opens, expiry and Revoke. People see their
     own links; Builders and Owners see everyone's.
7. **Exit test.**
   - Open files of each type in the Studio and in an app; download still downloads.
   - Share a file publicly and open it signed out.
   - Share it signed-in, then open it as someone with access and as someone without.
   - Expire a link, revoke one, and switch public links off and on again.

## Open, small (to settle at step reviews)

- **Download from a share page:** allowed by default. A per-link "view only" option could come
  later. It can't stop someone saving what they can see.
- **Where the app's files are read (settled in step 7):** the app's Files page lists and uploads
  the same files, by the same ids, that Gears reads through the environment catalogs. A link to an
  app file works whether or not the app is running.
- **Opens are counted per load, not per person,** and IP addresses aren't kept.
