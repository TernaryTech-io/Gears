# Third-party notices

Gears includes the following third-party libraries, each under its own licence. This file is
shipped with the Gears server.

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

## ITfoxtec Identity SAML 2.0

- **Used by:** the Gears server, for sign-in with SAML 2.0 identity providers.
- **Version:** 4.23.1, from NuGet (`ITfoxtec.Identity.Saml2`)
- **Copyright:** © 2025 ITfoxtec (Anders Revsgaard)
- **Licence:** BSD 3-Clause, below
- **Source:** <https://github.com/ITfoxtec/ITfoxtec.Identity.Saml2>

> BSD 3-Clause License
>
> Copyright (c) 2025, ITfoxtec
> All rights reserved.
>
> Redistribution and use in source and binary forms, with or without
> modification, are permitted provided that the following conditions are met:
>
> * Redistributions of source code must retain the above copyright notice, this
>   list of conditions and the following disclaimer.
>
> * Redistributions in binary form must reproduce the above copyright notice,
>   this list of conditions and the following disclaimer in the documentation
>   and/or other materials provided with the distribution.
>
> * Neither the name of the copyright holder nor the names of its
>   contributors may be used to endorse or promote products derived from
>   this software without specific prior written permission.
>
> THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
> AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
> IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
> DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
> FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
> DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
> SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
> CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
> OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
> OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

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
