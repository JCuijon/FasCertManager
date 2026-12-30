# FAS Certificate Manager

A modern native desktop app (**WinUI 3 / .NET 10**) to view, export and delete the **user certificates** cached on
**Citrix Federated Authentication Service (FAS)** servers. It calls the official Citrix FAS administration libraries
directly (no PowerShell), with light/dark themes, a system tray mode and failover-aware deletion.

> **Disclaimer:** This is an independent tool and is not affiliated with or endorsed by Citrix. Deleting certificates
> affects live users. Always review the confirmation dialog before you delete. Use at your own risk.

> **AI Disclaimer:** This tool was build using Claude. It is a way for me to learn both how AI works and what is can do
> and learning to build an app (even though it is build using AI). This app is based on a PowerShell version that I build myself and was used as the source.

---

## Table of contents

- [Features](#features)
- [Requirements](#requirements)
- [Quick start](#quick-start)
- [Using the app](#using-the-app)
- [Failover handling](#failover-handling)
- [Settings and About](#settings-and-about)
- [Building from source](#building-from-source)
- [Creating an installer](#creating-an-installer)
- [Command-line parameters](#command-line-parameters)
- [Files and data stored on disk](#files-and-data-stored-on-disk)
- [Technical details](#technical-details)
- [Security considerations](#security-considerations)
- [Troubleshooting](#troubleshooting)
- [Limitations](#limitations)
- [Repository contents](#repository-contents)
- [License](#license)

---

## Features

**Certificates**
- Lists all user certificates cached on a FAS server.
- Columns: user (UPN), rule, certificate definition, security context, expiry date and serial number.
- Live search box that filters on every column.
- Click a column header to sort: first click ascending, second descending, third click turns sorting off. Empty values
  (for example a missing expiry date) always stay at the bottom.
- Multi-select (Ctrl / Shift) for the context menu actions.
- **Check boxes** in front of every row and a select-all box in the header. As soon as a box is ticked, a bar appears at
  the bottom of the list with the number of ticked certificates and the buttons **Export**, **Delete** and **X** (clear).
  Delete from the bar uses the same confirmation dialog as the context menu, including the typed confirmation for
  more than 5 certificates. Right-clicking a row never ticks a box and never shows the bar. Searching and refreshing
  untick everything; sorting keeps the ticks. Select-all ticks only the rows that are shown.
- Configurable maximum number of certificates to load (default **5000**).

**Refresh**
- Refresh button with a progress bar while the server is contacted.
- Work runs in the background helper process, so the window never freezes. A refresh can be cancelled.
- Status bar shows the result, the server and the time of the last refresh.

**Connect to other FAS servers**
- Connect dialog with an **editable drop-down**: pick a known server or type any name by hand.
- The list contains previously used servers and the servers FAS reports as configured.
- Optional alternate credentials (user name and password) per connection.
- The app always uses the real server name; `localhost`, `127.0.0.1` and `.` are replaced by the machine's FQDN.

**Context menu** (right-click, double-click or keyboard)
- **Show certificate** (double-click or Enter): all properties returned by FAS plus decoded X.509 details when the
  certificate body is available (subject, issuer, validity, serial, thumbprint, signature algorithm), with a copy button.
- **Export certificate**: opens a *Save as* dialog. Default format is **Base-64 encoded X.509 (.cer)**; DER binary
  (`.der`) is also available.
- **Delete** (or the Delete key): shows a confirmation dialog first.

**Delete**
- Styled confirmation dialog listing the user, rule, server and **failover server**; *Cancel* is the default button.
- Also deletes the certificate on the user's **failover server** (see [Failover handling](#failover-handling)).
- Bulk delete for several selected certificates, with a per-server result summary. When more than **5** certificates are
  selected, you must type the number of certificates in the dialog before the *Delete* button becomes available.
- Refuses to run when no filter values are available, because removing certificates without filters deletes
  **all** certificates.

**Administrator awareness**
- No blocking pop-up: a banner explains that the app should be started as administrator to see all certificates and
  offers a **Restart as administrator** button.

**History**
- A *History* page in Settings lists the operations you ran: Delete, Export, Refresh and Connect, with the user, details
  (for a delete: which servers it was removed from, including the failover server, or why it failed), server, status
  (Succeeded / Failed) and date ("3 min ago", then the date).
- Click a column header to sort (ascending, descending, off). Without a sort the newest operation is on top.
- *Failed only* shows just the operations that failed.
- The last 500 operations are kept. *Clear history* empties the list.
- No passwords and no certificates are stored in the history.

**System tray**
- Optional *Keep the app running after you close the app*: closing the window hides it to the tray.
- Tray menu: Open, Refresh, Settings, Exit.

**Look and feel**
- Native Windows 11 design (WinUI 3) with Mica backdrop and Segoe Fluent icons.
- Light, dark or **follow-the-system** theme, switchable at runtime, including the title bar and caption buttons.
- Settings pages (General, History and About) with a sidebar.
- Styled dialogs instead of the grey Windows message boxes.
- Errors appear as a short message in the status bar instead of pop-ups.

---

## Requirements

| Requirement | Details |
|---|---|
| Operating system | Windows 10 version 1809 (build 17763) or later, Windows 11, or Windows Server 2019 and later (x64) |
| .NET and Windows App SDK | Included. The app is published self-contained, nothing to install |
| .NET Framework | 4.7.2 or later (present on all supported Windows versions). Used by the helper process |
| Citrix FAS libraries | The FAS administration tools installed on the machine (`C:\Program Files\Citrix\Federated Authentication Service`), **or** the Citrix DLLs placed next to the app, see [Quick start](#quick-start) |
| Permissions | A FAS administrator account. Start the app elevated to see all certificates |
| Network | Access to the FAS server(s) you connect to (TCP 80 by default, Kerberos; use the server FQDN) |

---

## Quick start

1. Download the installer (`FasCertManager-Setup-<version>.exe`) from the **Releases** page and run it, or download the zip,
   extract it and run `FasCertManager.exe`.
2. The app looks for the Citrix DLLs in this order:
   1. the path passed with `--fas-module`;
   2. the FAS install folder, `C:\Program Files\Citrix\Federated Authentication Service`;
   3. its own folder, a `FasModule` folder next to it, or the parent folder.
3. On a **management machine** without FAS installed, copy `Citrix.Authentication.*.dll` from a FAS server into a
   `FasModule` folder next to `FasCertManager.exe`.

```powershell
# Connect to a specific server on start
.\FasCertManager.exe --server fas01.contoso.local

# Use the Citrix DLLs from a custom folder
.\FasCertManager.exe --fas-module "D:\Citrix\FasDll"
```

The Citrix DLLs are **not** part of this repository or its releases because they belong to Citrix.

---

## Using the app

| Action | How |
|---|---|
| Load / reload certificates | **Refresh** button |
| Connect to another server | **Connect** button, then pick or type a server name |
| Filter the list | Type in the search box |
| Show details | Double-click a row, press Enter, or right-click > *Show certificate* |
| Export | Right-click > *Export certificate...* (works for several rows, one save dialog per certificate) |
| Delete | Right-click > *Delete*, or press Delete. Confirm in the dialog |
| Several at once | Tick the check boxes, then use *Export* or *Delete* in the bar at the bottom |
| Open settings | Gear icon next to *Refresh*, or *Settings* in the tray menu |
| Restart elevated | *Restart as administrator* in the banner |

Right-clicking a row selects it first, so the menu always acts on the row under the cursor.

### Export formats

| Choice | Result |
|---|---|
| Base-64 encoded X.509 (.cer) *(default)* | Text file between `-----BEGIN CERTIFICATE-----` and `-----END CERTIFICATE-----` (64 characters per line), identical to the "Base-64 encoded X.509" option of the Windows export wizard |
| DER encoded binary X.509 (.der) | Raw binary certificate |

If FAS does not return the certificate body for an entry, the app exports the entry's properties as a text file instead
and tells you.

Only the **public** certificate is exported. Private keys stay in FAS.

---

## Failover handling

Every user can have a primary and a **failover** FAS server, each holding its own cached copy of the certificate.
When you delete a certificate, the app removes it on both:

1. Looks up the failover server(s):
   - from a `Failover*` property on the certificate object, if FAS returns one; otherwise
   - with the same algorithm as `Get-FasServerForUser`: the server list is taken from FAS, and the primary and failover
     server are picked from a SHA-512 hash of the user's UPN.
2. Excludes the server you are connected to (if you are connected to the failover, the primary is used instead).
3. Shows the result in the confirmation dialog (*Failover server: ...*). If the lookup fails, the reason is shown.
4. Removes the certificate on the connected server first, then on each failover server, using the same filters (user,
   rule, certificate definition and security context).
5. Reports the outcome per server. A failure on one server (for example an offline failover) does not stop the others.

Your account needs administrative rights on the failover server as well.

---

## Settings and About

Open the settings with the **gear icon** next to *Refresh*. Use *Back* in the sidebar to return to the certificates.

**General**
- *Signed in as*: current account and whether the app is elevated.
- *Theme*: **System**, **Light** or **Dark**. *System* follows the Windows "app mode" setting and switches live.
  The choice is stored in `settings.json`.
- *Server history*: shows how many servers are remembered and lets you clear the list.
- *Desktop shortcut*: creates `FAS Certificate Manager.lnk` on the desktop.
- *Updates*: **Check for updates** button and a switch to check when the app starts. A small box appears in the lower
  right corner when a newer release exists.
- *Keep running after you close the app*: closing the window hides it to the system tray.

**History**
- Sortable table of the last 500 operations with a *Failed only* filter and a *Clear history* button, see [Features](#features).

**About**
- Version, Citrix FAS API version and where it was loaded from, connected server, account, theme and settings folder,
  with a *Copy details* button.

---

## Building from source

Requirements: Windows, the **.NET 10 SDK** (or newer) and the Citrix DLLs (FAS install folder, or a folder you point to).
Visual Studio is not required.

```powershell
.\tools\Build.ps1                              # compiles against C:\Program Files\Citrix\Federated Authentication Service
.\tools\Build.ps1 -FasSource D:\FasDll         # compile against DLLs in another folder
.\tools\Build.ps1 -FasSource D:\FasDll -Bundle # also copy the DLLs to dist\FasModule (private use only)
```

The result is in `dist\`: `FasCertManager.exe` plus `dist\Helper\FasCertManager.Helper.exe`.

**Version number:** `YYYY.MMDD.build`, for example `2026.1217.1` is the first build of 17 December 2026 (the second
build that day is `2026.1217.2`). Set `<Version>` in `src\FasCertManager.App\FasCertManager.App.csproj`. The app
reads it at runtime for the About page and the update check. Tag the GitHub release `v2026.1217.1` to match.

**Update check:** set `UpdateRepo` (`owner/repo`) in `src\FasCertManager.Core\AppInfo.cs`, and tag releases as
`v1.2.3`.

**Tests:** `tests\Tests` runs the shared logic against a fake helper, and `tests\CitrixStub` is a shape-only stub used
to compile-check the helper without the Citrix DLLs.

---

## Creating an installer

`installer\FasCertManager.iss` is an [Inno Setup](https://jrsoftware.org/isinfo.php) script. It copies `dist\`, adds a Start menu
entry (and an optional desktop shortcut), asks Windows to close a running copy (including one in the tray) before it
upgrades, and registers an uninstaller. Settings and history in `%APPDATA%\FasCertManager` are kept on uninstall.

```powershell
winget install JRSoftware.InnoSetup
.\tools\Build.ps1 -Installer
```

The result is `installer-out\FasCertManager-Setup-<version>.exe`, with the version read from `FasCertManager.App.csproj`.
A copy named `FasCertManager-Setup.exe` is made as well, so this link always points to the newest release:
`https://github.com/OWNER/REPO/releases/latest/download/FasCertManager-Setup.exe`

The Citrix DLLs are **not** put in the installer, even if `dist\FasModule` exists. Only `-Installer -Bundle` includes them,
for private use inside your own organisation. Unsigned installers show a SmartScreen warning; sign the exe to avoid it.

---

## Command-line parameters

| Parameter | Description |
|---|---|
| `--server <name>` | FAS server to connect to on start. Defaults to the first server FAS reports, otherwise the local machine's FQDN. `localhost` is never used |
| `--fas-module <folder>` | Folder with the Citrix DLLs. Searched before the FAS install folder |

---

## Files and data stored on disk

The app stores two small JSON files for the current user. Nothing is written to the repository, the app folder or the
registry, and **no passwords or certificates are ever stored**.

| File | Location | Content |
|---|---|---|
| `settings.json` | `%APPDATA%\FasCertManager\settings.json` | `theme` (`system`, `light`, `dark`), `checkUpdatesOnStart`, `keepRunningAfterClose`, the last window position and size (`window`) and the certificate table sort order (`sort`) |
| `servers.json` | `%APPDATA%\FasCertManager\servers.json` | JSON array of the last 20 successfully connected server names, most recent first |
| `history.json` | `%APPDATA%\FasCertManager\history.json` | The last 500 operations (time, operation, user, details, server, success). No passwords or certificates |
| `error.log` | `%APPDATA%\FasCertManager\error.log` | Only written when the app hits an unhandled error |

`%APPDATA%` normally expands to `C:\Users\<user>\AppData\Roaming`.

Example `settings.json`:

```json
{
  "theme": "dark",
  "checkUpdatesOnStart": true,
  "keepRunningAfterClose": false,
  "window": { "x": 120, "y": 60, "width": 1300, "height": 800, "maximized": false },
  "sort": { "column": "Expiry", "ascending": true }
}
```

Example `servers.json`:

```json
[
  "fas01.contoso.local",
  "fas02.contoso.local"
]
```

- A server is added to `servers.json` only after a successful load.
- *Settings > Server history > Clear* deletes the list. *Settings > History > Clear history* deletes `history.json`.
- Deleting either file simply resets that setting to its default. The window position is checked when the app starts, so a
  monitor that is no longer connected never leaves the window off-screen.
- Exported certificates are written only where you choose in the save dialog.
- Alternate credentials typed in the Connect dialog are kept in memory for the session only.

---

## Technical details

**Architecture**

```
FasCertManager.exe                 WinUI 3 app (.NET 10, Windows App SDK 2.x, self-contained, x64)
   |  JSON lines over stdin/stdout
Helper\FasCertManager.Helper.exe   hidden helper (.NET Framework 4.7.2, x64)
   |  calls the Citrix libraries directly (Citrix.Authentication.*.dll)
   |  WCF / Kerberos
Citrix FAS server
```

- The Citrix FAS libraries target .NET Framework 4.7.2 and use WCF with Kerberos message security, which modern .NET
  cannot load. The helper is a small out-of-process host that loads them, and the app talks to it over a pipe. No
  PowerShell is started and none of the Citrix DLLs are copied, modified or replaced.
- The helper is started hidden when needed, is restarted after a cancel or a crash, and is closed when the app exits.
- The solution has four parts: `Shared` (JSON and protocol, used by both sides), `FasCertManager.Core` (settings, export,
  update check, controller), `FasCertManager.Helper` (the only code that touches Citrix types) and `FasCertManager.App`
  (UI and tray icon).

**Citrix API calls**

| Call | Purpose |
|---|---|
| `UserCredentialServiceAdmin.GetAdmin` / `CreateFasAdminClient` | Connect to a FAS server (optionally with alternate credentials) |
| `ListUserCertificates` | List cached user certificates, including the certificate body |
| `RemoveUserCertificates` (and the `2` variants with a security context) | Delete certificates, filtered by user, rule, certificate definition and security context |
| `FederatedAuthenticationServer.List` | Discover configured FAS servers for the Connect drop-down |

**Delete safety**
- Deletion uses filters, because the API has no certificate-ID parameter. If several certificates share the same user,
  rule, definition and security context, they are all removed.
- The app, the helper and the delete routine each abort when no filter value is available.

**Theming**
- The app theme is applied to the window content, dialogs, title bar and the minimize / maximize / close buttons.
- *System* follows the Windows app mode.

---

## Security considerations

- Run the tool only from trusted locations and with a FAS administrator account.
- Deleting a certificate removes the certificate and its private key from FAS immediately. It does **not** revoke the
  certificate at the certification authority, and users with an active virtual smart card session may be affected. A
  new certificate can be issued the next time the user logs on.
- Passwords entered for alternate credentials are handed to the Citrix libraries and live in process memory until the app
  closes. They are never written to disk. Prefer running under an account that already has FAS access.
- Do not commit the Citrix DLLs to a public repository or attach them to a public release. `.gitignore` already
  excludes `FasModule/` and `Citrix.*.dll`.
- Review the source before use in production, and test in a lab first.

---

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| "Citrix FAS module not found" | Install the FAS administration tools, or copy `Citrix.Authentication.*.dll` into a `FasModule` folder next to the app, or start with `--fas-module <folder>` |
| "Access denied" | The account has no rights on that FAS server. Start the app as administrator, or use *Connect > Use alternate credentials* with an authorized account |
| "Cannot reach the FAS server" | Check the server name (use the FQDN), DNS and firewall (TCP 80 by default) |
| Connect drop-down is empty | FAS did not report any servers, for example because the machine is not in the FAS domain. Type the server name by hand. The dialog shows the reason |
| Failover shows "none found" | The user has no failover server assigned, or the lookup failed. The dialog shows the reason. Compare with `Get-FasServerForUser -UserPrincipalNames <upn>` |
| Fewer certificates than expected | Raise the maximum under *Connect*, and start the app as administrator |
| App closes and does not show again | "Keep running after close" is on. Use the tray icon, or *Exit* in the tray menu to quit |
| Unexpected crash | See `%APPDATA%\FasCertManager\error.log` |
| Installer or exe flagged by SmartScreen | Typical for unsigned builds. Sign the binaries with a code-signing certificate |

---

## Limitations

- Windows 10 1809 or later, x64.
- Manages **user certificates** only, not FAS rules, authorization certificates or certificate definitions.
- The certificate body (and therefore export in certificate format and X.509 details) depends on what your FAS version
  returns when listing certificates.
- Failover discovery relies on the FAS server list or a failover property on the certificate object.
- "Pin to taskbar / start" is not offered because Windows does not allow apps to pin themselves.
- The app has not been tested against every FAS version; test in a lab before production use.

---

## Repository contents

| Path | Description |
|---|---|
| `src\FasCertManager.App` | WinUI 3 application (UI, tray icon, icons in `Assets\`) |
| `src\FasCertManager.Core` | Settings, export, update check and controller logic |
| `src\FasCertManager.Helper` | .NET Framework helper that calls the Citrix libraries |
| `src\Shared` | JSON reader/writer and protocol shared by the app and the helper |
| `tests\` | Unit checks, a fake helper and a Citrix API stub |
| `tools\Build.ps1` | Builds the helper and the app into `dist\` (and the installer with `-Installer`) |
| `installer\FasCertManager.iss` | Inno Setup script for the installer |
| `src\FasCertManager.App\Assets\FasCertManager.ico` | Multi-size application icon (16 to 256 px) |
| `src\FasCertManager.App\Assets\FasCertManager-icon.png` | 1024 px version of the icon |
| `README.md` | This file |
| `LICENSE` | MIT license text |

---

## License

This project is licensed under the **MIT License**. See the [LICENSE](LICENSE) file in the root of the repository for
the full text.

The Citrix FAS libraries and the Citrix names are the property of their respective owners and are not covered by this
license.
