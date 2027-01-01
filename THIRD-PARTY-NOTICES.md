# Third-party notices

Scarlett's own code is MIT licensed (see [LICENSE](LICENSE)). It ships with, downloads, or talks to the
following third-party software and services, which keep their own licenses and terms.

## Downloaded on your device

First-run setup and Controller settings show ASUS's product images of the ROG Ally models, taken from the
galleries on [rog.asus.com](https://rog.asus.com). They are not included in Scarlett's source or installer: the first
time one is needed, Scarlett downloads it from ASUS's image server (dlcdnwebimgs.asus.com) and keeps a cropped copy in
its local cache. The images belong to ASUSTeK.

## Bundled with the app

The PlayStation button faces — the ✕ ○ □ △ marks and the Create and Options symbols the prompts
draw while a PlayStation pad is connected — come from **PS5 Button Icons and Controls** by
**Zacksly** (<https://zacksly.itch.io>), licensed **CC BY 3.0**
(<https://creativecommons.org/licenses/by/3.0/>). The marks are cropped out of the pack's solid
button discs, because Scarlett draws its own ring around each prompt; the black marks are the
pack's own. Nothing else is altered.

Download mode switches the built-in screen off with the **Virtual Display Driver**
(<https://github.com/VirtualDrivers/Virtual-Display-Driver>), licensed **MIT**. The driver files
(`Assets/VirtualDisplay`: `MttVDD.inf`, `MttVDD.dll`, `MttVDD.cat`) are the project's signed release
26.12.3, signed by SignPath Foundation, unmodified. Scarlett installs the driver only when you approve
its screen-off set-up (one administrator prompt, from the update screen or **Settings**), keeps the
virtual display switched off except while download mode has the screen dark, and removes it again with
**Remove the screen-off set-up** in Settings.

On the ROG Xbox Ally, Xbox Ally X and X20, **Use the Xbox button for Scarlett** keeps the Xbox button from Windows
with **HidHide** by Nefarius (<https://github.com/nefarius/HidHide>), licensed **MIT**. The installer
(`Assets/HidHide/HidHide_1.5.230_x64.exe`) is the project's signed release 1.5.230, signed by Nefarius Software
Solutions e.U., unmodified. Scarlett installs it only when you approve its set-up (one administrator prompt, from the
update screen or **Settings → In game**), and then hides the device's own controller from `explorer.exe` and
`ShellHost.exe` only. **Remove Scarlett's set-up** in Settings takes Scarlett's entries out of HidHide again, and
uninstalls HidHide when Scarlett installed it and nothing else uses it. HidHide's license:

> MIT License
>
> Copyright (c) 2020 Eric Korff de Gidts  
> Copyright (c) 2021-2024 Benjamin Höglinger-Stelzer
>
> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
> documentation files (the "Software"), to deal in the Software without restriction, including without limitation
> the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and
> to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of
> the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO
> THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF
> CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS
> IN THE SOFTWARE.

Scarlett's frame limiter (experimental, off until you turn it on) is a small library of Scarlett's own,
`ScarlettLimiter64.dll`, that Scarlett loads into the game in front. Inside it is **MinHook**
(<https://github.com/TsudaKageyu/minhook>) 1.3.4 by Tsuda Kageyu, licensed **BSD 2-Clause**, which
includes the **Hacker Disassembler Engine** (HDE 32/64) by Vyacheslav Patkov, also BSD 2-Clause. Their
source is in `ScarlettLimiter/third_party/minhook`, unmodified, with the licence text in `LICENSE.txt`
there, and in full here:

```
MinHook - The Minimalistic API Hooking Library for x64/x86
Copyright (C) 2009-2017 Tsuda Kageyu.
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:

 1. Redistributions of source code must retain the above copyright
    notice, this list of conditions and the following disclaimer.
 2. Redistributions in binary form must reproduce the above copyright
    notice, this list of conditions and the following disclaimer in the
    documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED
TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A
PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER
OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

================================================================================
Portions of this software are Copyright (c) 2008-2009, Vyacheslav Patkov.
================================================================================
Hacker Disassembler Engine 32 C
Copyright (c) 2008-2009, Vyacheslav Patkov.
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:

 1. Redistributions of source code must retain the above copyright
    notice, this list of conditions and the following disclaimer.
 2. Redistributions in binary form must reproduce the above copyright
    notice, this list of conditions and the following disclaimer in the
    documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED
TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A
PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE REGENTS OR
CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

-------------------------------------------------------------------------------
Hacker Disassembler Engine 64 C
Copyright (c) 2008-2009, Vyacheslav Patkov.
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:

 1. Redistributions of source code must retain the above copyright
    notice, this list of conditions and the following disclaimer.
 2. Redistributions in binary form must reproduce the above copyright
    notice, this list of conditions and the following disclaimer in the
    documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED
TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A
PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE REGENTS OR
CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Code adapted from other projects

Scarlett's Legion Go helper (`Scarlett/Services/Power/LegionScripts.cs`) and the code around it
(`Scarlett/Services/Devices/Legion/`, `Scarlett/Services/Power/LegionPower.cs`) adapt the design of
**GoPilot** by **Daniel Lavía** (<https://github.com/dlavia/GoPilot>): an elevated helper answering on a named pipe,
the order in which power limits are written, the fan table's layout, the Legion Go S's factory fan curve, the
charge-limit feature, and following the firmware's mode-change event. Each adapted place says so in a comment.
GoPilot is licensed **MIT**:

> MIT License
>
> Copyright (c) 2026 Daniel Lavía
>
> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
> documentation files (the "Software"), to deal in the Software without restriction, including without limitation
> the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and
> to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of
> the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO
> THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF
> CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS
> IN THE SOFTWARE.

## NuGet packages (fetched at build time)

| Package | License |
|---|---|
| Microsoft.WindowsAppSDK, Microsoft.Windows.SDK.BuildTools | Microsoft Software License Terms |
| System.Management, System.ServiceProcess.ServiceController, System.Diagnostics.PerformanceCounter, System.Drawing.Common | MIT (.NET Foundation) |
| Microsoft.Gaming.XboxGameBar (Command Center widget) | Microsoft Software License Terms |
| Microsoft.NETCore.UniversalWindowsPlatform (Command Center widget) | MIT |
| [QRCoder](https://github.com/Shane32/QRCoder) (phone links) | MIT |
| [Jint](https://github.com/sebastienros/jint) (runs plugins), with its parser [Acornima](https://github.com/adams85/acornima) | BSD 2-Clause (Jint), BSD 3-Clause (Acornima) |
| [BouncyCastle.Cryptography](https://www.bouncycastle.org/) (signs Epic chat messages) | MIT |

## Downloaded at runtime, only if you use the feature

| Component | Use | License |
|---|---|---|
| [Legendary](https://github.com/legendary-gl/legendary) | Installing and launching Epic Games Store games | GPL-3.0. Downloaded from its official GitHub releases as a separate program; Scarlett only runs it, it is not linked into or distributed with Scarlett. |
| [Ludusavi](https://github.com/mtkennerly/ludusavi), with its [list of games](https://github.com/mtkennerly/ludusavi-manifest) | Finding, backing up and restoring game saves | MIT, Copyright (c) 2020 Matthew T. Kennerly. Downloaded from its official GitHub releases as a separate program; Scarlett only runs it, it is not linked into or distributed with Scarlett. The list's data comes largely from [PCGamingWiki](https://www.pcgamingwiki.com). |

## Online services

Scarlett reads public data from these services to build your library and store pages. It is not affiliated with or endorsed by any of them.

- Steam store, community and CDN (Valve)
- Epic Games Store
- Microsoft Store / Xbox catalog and Game Pass catalog
- GOG
- [SteamGridDB](https://www.steamgriddb.com) for artwork (with your own API key)
- [CheapShark](https://www.cheapshark.com) and [IsThereAnyDeal](https://isthereanydeal.com) for prices

## Trademarks

Xbox, Windows and Game Bar are trademarks of Microsoft. ROG and Armoury Crate are trademarks of ASUSTeK.
Steam is a trademark of Valve. Epic Games Store is a trademark of Epic Games. PlayStation, DualSense and the
PlayStation button shapes are trademarks of Sony Interactive Entertainment. Scarlett is an independent
project and is not affiliated with, endorsed by, or sponsored by any of these companies.

## MSI Claw EX experimental backend

The WMI and HID protocol facts used here are documented by [ClawConfigurator](https://github.com/Stev3FrencH/ClawConfigurator/blob/fdb2e3acfbafe94a584425f1185a616d0e329c42/docs/hardware-notes.md), MIT (Stev3FrencH). The implementation is Scarlett-specific. The HID transport uses [HidSharp 2.1.0](https://www.nuget.org/packages/HidSharp/2.1.0), Apache License 2.0 (<https://www.apache.org/licenses/LICENSE-2.0>).
