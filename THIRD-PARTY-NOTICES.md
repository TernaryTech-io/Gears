# Third-party notices

Gears' file-server connectors include the following third-party libraries, each under its own
licence. This file is shipped with the Gears server.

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

## SSH.NET

- **Used by:** `Ternary.Gears.Connectors.Sftp` (the SFTP connector), for SSH and SFTP.
- **Version:** 2026.0.1, from NuGet (`SSH.NET`)
- **Copyright:** © Renci 2010-2026
- **Licence:** MIT
- **Source:** <https://github.com/sshnet/SSH.NET>

## Bouncy Castle

- **Used by:** SSH.NET, for its cryptography.
- **Version:** 2.7.0, from NuGet (`BouncyCastle.Cryptography`)
- **Copyright:** © Legion of the Bouncy Castle Inc. 2000-2026
- **Licence:** MIT
- **Source:** <https://github.com/bcgit/bc-csharp>

## The MIT licence (SSH.NET, Bouncy Castle)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT
OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
