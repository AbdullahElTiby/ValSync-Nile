# VALSYNC Nile

<p align="center"><img src="docs/screenshot.png" width="420" alt="VALSYNC Nile setup window"></p>

VALSYNC Nile unblocks websites and game voice chat on Egyptian ISPs: WE (TE Data), Vodafone, Orange and Etisalat/e&. It's a one-file Windows app built on two open-source engines that run side by side:

- **Websites (TCP):** the [GoodbyeDPI](https://github.com/ValdikSS/GoodbyeDPI) 0.2.2 engine. Egyptian ISPs block sites by reading the domain name (SNI) in the TLS handshake and by tampering with DNS answers. GoodbyeDPI splits the TLS ClientHello and sends fake packets so the DPI box can't read the domain. DNS goes to Yandex on port 1253, a non-standard port the ISP doesn't intercept.
- **Voice chat in games and calls (UDP):** the [zapret](https://github.com/bol-van/zapret) `winws` v72.13 engine. It covers Valorant/Vivox, Discord voice, WhatsApp and Telegram calls (STUN), and other UDP voice. GoodbyeDPI can't handle UDP, so voice needs this separate process. It only touches UDP, and GoodbyeDPI only touches TCP and DNS, so the two never handle the same packets. Voice needs 64-bit Windows.

This is **not a VPN**. Your IP isn't hidden, and traffic isn't encrypted beyond normal HTTPS. Sites and voice servers that are blocked by IP address, or traffic that is only throttled, won't be fixed by this.

## Setup (Windows 7/8/10/11)

1. Download **`VALSYNC-Nile.exe`** from the [latest release](https://github.com/AbdullahElTiby/ValSync-Nile/releases/latest).
2. Double-click it and press **Yes** on the administrator prompt. If Windows SmartScreen shows "Windows protected your PC", click **More info → Run anyway**. The app isn't code-signed yet.
3. Press **CONNECT**. In **Automatic** mode, the app tests website modes against sites blocked in Egypt and picks the best-working mode (stopping as soon as one opens all test sites). This takes up to a minute the first time, and you can cancel it while it runs. If you're offline, it tells you instead of waiting.
4. Pick a **Game voice chat** level. **Full** covers Valorant; **Light** covers Discord voice and WhatsApp/Telegram calls. Then restart your game or Discord once. Only need voice chat? Choose **Off — voice only** under **Websites**; the website bypass stays off and only game voice runs.
5. Close the window. **VALSYNC Nile keeps working without it.** The app only sets up two Windows services (`ValSync` and `ValSync-Voice`). With **Start automatically with Windows** on, they come back after every restart, and they restart automatically if they stop unexpectedly.

To change settings, open the app again; if it's already open, launching it focuses the existing window. To remove everything, open it and click **Uninstall**. The app needs .NET Framework 4.5 or newer, which is built into Windows 10 and 11.

Handy links in the app: **Edit list** under Mode 6 opens `egypt-blacklist.txt` so you can add or remove domains (disconnect and reconnect after saving to apply changes); **Logs** opens the GUI diagnostic log at `C:\ProgramData\ValSync-Nile\valsync.log`; click the version number at the bottom to check GitHub for a newer release.

### Verify your download

Each GitHub release includes a `SHA256SUMS.txt` file. In PowerShell, in the folder where you downloaded the EXE, run:

```powershell
(Get-FileHash .\VALSYNC-Nile.exe -Algorithm SHA256).Hash
```

The output must match the line for `VALSYNC-Nile.exe` in `SHA256SUMS.txt` from the [latest release](https://github.com/AbdullahElTiby/ValSync-Nile/releases/latest). If it doesn't match, delete the file and download it again.

## Advanced: batch scripts

The repository also has the original batch scripts, for people who prefer them. Download the source zip, extract it somewhere permanent, and follow these steps.

1. Right-click `valsync_nile.cmd` → **Run as administrator**.
2. **Websites:** choose `1` and open a blocked site in a new tab. If it doesn't load, close the VALSYNC Nile window and try 2 → 3 → 4 → 5.
3. **Voice:** choose `V1`, then fully restart the game or Discord. If voice still fails, close the "VALSYNC Nile Voice" window and try `V2`.
4. Once both work, run `service_install.cmd` as administrator to install them as services that start with Windows.
| File | What it does |
|---|---|
| `valsync_nile.cmd` | Menu: try website and voice profiles, install or remove services |
| `quick_start.cmd` | One-click start with website profile 1 |
| `service_install.cmd` | Installs the `ValSync` and (optional) `ValSync-Voice` services |
| `service_remove.cmd` | Removes both services and the WinDivert drivers |
| `profiles.cmd` | Website profile flags. Edit this file to tune a profile. |
| `voice_profiles.cmd` | Voice profile flags |
| `egypt-blacklist.txt` | Domains used by website profile 6. Add one domain per line. |
| `voice\` | zapret `winws.exe` and its WinDivert 2.2 driver |
| `gui\` | Source and build script for `VALSYNC-Nile.exe` (`powershell -File gui\build.ps1`) |

### Website profiles

| # | Flags | When to use |
|---|---|---|
| 1 | `-9` + DNS | Default, works on most ISPs |
| 2 | `-5 --set-ttl 5` + DNS | The Turkey default; try it if 1 fails |
| 3 | `-9 --frag-by-sni --fake-gen 5 --fake-resend 2` + DNS | Stricter DPI |
| 4 | `-5 --set-ttl 3 -q`, no DNS redirect | You already use DoH or a custom DNS |
| 5 | `-1 -q` + DNS | Old routers or VMs where fake packets break things |
| 6 | `-9 --frag-by-sni` + DNS + `--blacklist` | Only touches listed sites; other traffic is left alone |

### Voice profiles

| # | What it covers | Cost |
|---|---|---|
| V1 | Discord voice and STUN-based calls (WhatsApp, Telegram, many game voice SDKs) | Very light: the driver only picks up matching packets |
| V2 | Everything in V1, plus Vivox (Valorant, League of Legends, many others), any UDP voice on ports 12000-65535, and WireGuard VPN handshakes | Fake packets go out only at the start of each flow. Valorant's game traffic (ports 7000-8000) isn't touched. |

If V2 adds lag or breaks another game, go back to V1.

### Troubleshooting

- **Websites still blocked:** run `ipconfig /flushdns`, restart the browser, and turn off QUIC at `chrome://flags/#enable-quic` (in Firefox: `about:config` → `network.http.http3.enable`).
- **Voice still silent:** restart the game or Discord *after* starting voice bypass, because existing voice sessions don't reconnect by themselves. In Discord, try a different voice region. If neither V1 nor V2 helps, your ISP is probably blocking the voice server's IP, and only a VPN will fix that.
- **"VALSYNC Nile couldn't start" / antivirus deletes `WinDivert64.sys` or `winws.exe`:** these are false positives on the packet driver. Add `VALSYNC-Nile.exe` and `C:\ProgramData\ValSync-Nile` as exclusions, then press Connect again.
- **Some sites break:** use website profile 6 so only the listed domains get the bypass. Click **Edit list** in the app to edit `egypt-blacklist.txt`, then disconnect and reconnect to reload the list (or edit it in the source folder for the batch scripts).
- **Something else is wrong:** open **Logs** in the app (`C:\ProgramData\ValSync-Nile\valsync.log`, written by the GUI) and check the last lines. Keep the log when filing a [bug report](https://github.com/AbdullahElTiby/ValSync-Nile/issues/new?template=bug-report.md).
- **Uninstall:** open VALSYNC Nile and click **Uninstall** (or run `service_remove.cmd` as administrator).

## Egyptian ISP compatibility

VALSYNC Nile targets the four main Egyptian ISPs: **WE (TE Data)**, **Vodafone**, **Orange**, and **Etisalat/e&**. DPI behavior differs by provider, governorate, and connection type, so no single mode works for everyone. Start with **Automatic** — it tests the website modes and keeps the first one that works.

If you prefer to choose manually, try website mode **1**, then **2**, then **3**; for voice, try **Light** first and move to **Full** only if game voice is still blocked (restart your game or Discord after each change). Modes **4** and **5** are fallbacks for DoH/custom DNS and old routers, mode **6** limits the bypass to the blacklist, and **Off — voice only** leaves websites untouched.

What works in your area may differ from someone else's. Share your results using the [ISP compatibility report template](https://github.com/AbdullahElTiby/ValSync-Nile/issues/new?template=isp-report.md) so people on the same ISP can start from a known-good setup.

---

## بالعربي

أداة جاهزة لتخطي الحجب على شبكات WE وفودافون وأورنج واتصالات في مصر. بتفتح المواقع المحجوبة، وبتشغّل الفويس شات في الألعاب (فالورانت، ديسكورد، مكالمات واتساب وتليجرام).

1. نزّل **`VALSYNC-Nile.exe`** من [آخر إصدار](https://github.com/AbdullahElTiby/ValSync-Nile/releases/latest).
2. افتحه واضغط **Yes** على رسالة صلاحيات المسؤول. لو ظهرت رسالة "Windows protected your PC" اضغط **More info ← Run anyway**.
3. اضغط **اتصال**. الوضع التلقائي بيجرّب كل الأوضاع على مواقع محجوبة في مصر ويختار اللي بيفتحها (ممكن ياخد دقيقة أول مرة، وتقدر توقف البحث في أي وقت). لو النت مقطوع هيقولك بدل ما يستنى.
4. اختار مستوى **صوت الألعاب**: **كامل** لفالورانت، و**خفيف** لديسكورد ومكالمات واتساب وتليجرام. وبعدين اقفل اللعبة أو ديسكورد وافتحهم تاني مرة واحدة. لو عايز الفويس بس، اختار **إيقاف — صوت فقط** تحت **المواقع** وسيب المواقع من غير تخطي.
5. اقفل النافذة. **البرنامج هيفضل شغال من غيرها**، ولو "التشغيل تلقائياً مع الويندوز" متفعّل هيشتغل لوحده بعد كل ريستارت، وبيرجع يشتغل لوحده لو الخدمة وقعت.
6. لإزالته: افتح البرنامج واضغط **إزالة**.

جوه البرنامج: رابط **تعديل القائمة** تحت الوضع 6 بيفتح `egypt-blacklist.txt` تعدّل منه الدومينات (وبعد الحفظ اعمل قطع اتصال ثم اتصال تاني عشان القائمة الجديدة تتفعّل)؛ رابط **السجل** بيفتح `C:\ProgramData\ValSync-Nile\valsync.log`؛ واضغط على رقم الإصدار تحت عشان تشوف لو فيه تحديث جديد في GitHub.

### التأكد من الملف اللي نزّلته

كل إصدار فيه ملف `SHA256SUMS.txt`. في PowerShell، من الفولدر اللي فيه الـ EXE، شغّل:

```powershell
(Get-FileHash .\VALSYNC-Nile.exe -Algorithm SHA256).Hash
```

النتيجة لازم تطابق السطر بتاع `VALSYNC-Nile.exe` في `SHA256SUMS.txt` من [آخر إصدار](https://github.com/AbdullahElTiby/ValSync-Nile/releases/latest). لو مش متطابقة، امسح الملف ونزّله تاني.

### توافق مزودي الإنترنت في مصر

الأداة معمولة لـ **WE (TE Data)** و**فودافون** و**أورنج** و**اتصالات/e&**. سلوك الـ DPI بيختلف حسب المزود والمحافظة ونوع الخط، فمفيش وضع واحد يمشي مع الكل. ابدأ بـ **تلقائي** لأنه بيجرّب أوضاع المواقع ويختار اللي شغال.

لو عايز تختار بنفسك، جرّب وضع المواقع **1** وبعدين **2** وبعدين **3**؛ وللصوت جرّب **خفيف** الأول و**كامل** بس لو فويس الألعاب لسه مش شغال (اقفل اللعبة أو ديسكورد وافتحهم تاني بعد كل تغيير). الأوضاع **4** و**5** بدائل للـ DoH/الـ DNS المخصص والراوترات القديمة، والوضع **6** بيقتصر على قائمة الحجب، و**إيقاف — صوت فقط** بيسيب المواقع زي ما هي.

النتيجة بتختلف من منطقة للتانية، فشارك تجربتك من خلال [قالب تقرير توافق مزود الإنترنت](https://github.com/AbdullahElTiby/ValSync-Nile/issues/new?template=isp-report.md) عشان غيرك على نفس المزود يبدأ من إعدادات معروفة شغالة.

الأداة دي **مش VPN**. مش بتخفي الـ IP بتاعك، والمواقع أو سيرفرات الصوت المحجوبة بالـ IP مش هتشتغل بيها.

## Credits & license

- **VALSYNC Nile** (setup GUI, batch scripts, profiles, docs): MIT. See [`LICENSE`](LICENSE).
- GoodbyeDPI by [ValdikSS](https://github.com/ValdikSS/GoodbyeDPI), Apache-2.0. Binaries (including its bundled WinDivert 1.4 driver in `x86/` and `x86_64/`) are unmodified from the official 0.2.2 release.
- zapret by [bol-van](https://github.com/bol-van/zapret), MIT. `winws.exe`, `cygwin1.dll` (LGPLv3+ with the Cygwin linking exception, see `voice/licenses/LICENSE-cygwin.txt`) and `voice\WinDivert*` are unmodified from the official v72.13 release. Their SHA-256 hashes match the release's `sha256sum.txt`, and `voice\WinDivert64.sys` matches the official WinDivert 2.2.2 release. Cygwin source code is available from [cygwin.com](https://cygwin.com/).
- WinDivert (1.4 and 2.2.2) by basil00, LGPLv3. See `licenses/LICENSE-windivert.txt`.
- Fonts: Big Shoulders Display and Barlow Condensed, SIL Open Font License 1.1 (`gui/assets/OFL.txt`). The VALSYNC logo is a VALSYNC brand asset.
- The preset approach is inspired by [cagritaskn/GoodbyeDPI-Turkey](https://github.com/cagritaskn/GoodbyeDPI-Turkey).
