# Third-party notices

Glimpse's own code is [MIT licensed](LICENSE).

The released `Glimpse.exe` is *self-contained*: it bundles the .NET runtime, Windows Forms, WPF (only its UI
Automation part is used) and Microsoft's WebView2 SDK, so it runs without installing anything. Those are:

- **.NET runtime, Windows Forms and WPF**: Copyright (c) .NET Foundation and Contributors, MIT License.
  Source and full notices: <https://github.com/dotnet/runtime>, <https://github.com/dotnet/winforms> and
  <https://github.com/dotnet/wpf> (see their `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT`).
- **Microsoft.Web.WebView2** (the SDK: `Microsoft.Web.WebView2.Core`, `.WinForms`, `.Wpf` and
  `WebView2Loader.dll`), version 1.0.2792.45, under the license below.

Pages are shown by the Microsoft Edge WebView2 Runtime that's part of Windows; Glimpse doesn't include it.

## Microsoft.Web.WebView2

```text
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors 
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```
