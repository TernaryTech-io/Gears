# Third-party notices

Gears includes the following third-party software, under its own licence. This file is shipped
with the Gears server.

## SMBLibrary

- **Used by:** `Ternary.Gears.Connectors.Smb` (the SMB connector), for SMB 2 and 3.
- **Version:** 1.5.8.1, from NuGet (`SMBLibrary`)
- **Copyright:** © Tal Aloni 2014-2026
- **Licence:** GNU Lesser General Public License v3.0 or later
  ([LGPL-3.0-or-later](https://www.gnu.org/licenses/lgpl-3.0.html))
- **Source:** <https://github.com/TalAloni/SMBLibrary>

Gears uses SMBLibrary unmodified, as its own assembly (`SMBLibrary.dll`), loaded by the SMB
connector. Under the LGPL you may replace that assembly with another build of SMBLibrary
compatible with this version. Its source is at the address above.
