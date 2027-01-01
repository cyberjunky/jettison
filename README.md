[![Donate via PayPal](https://img.shields.io/badge/Donate-PayPal-blue.svg?style=for-the-badge&logo=paypal)](https://www.paypal.me/cyberjunkynl/)
[![Sponsor on GitHub](https://img.shields.io/badge/Sponsor-GitHub-red.svg?style=for-the-badge&logo=github)](https://github.com/sponsors/cyberjunky)

# Jettison

<img src="src/Jettison.App/Assets/AppIcon.png" width="96" align="right" alt="Jettison">

**Jettison** is a disk and registry cleaner for Windows 10 and 11. It finds temporary files, old logs, leftovers of removed programs and registry entries that point to nothing, shows you exactly what it found, and keeps a backup of what does not come back by itself.

- **Looks first.** A scan only reads. Nothing is removed until you choose *Clean* and confirm.
- **Backup and restore.** Put back a whole cleanup or a single item.
- **Only when you say so.** No background service, no scheduled cleaning, no telemetry. The internet is only used to look for updates.

![Home: what can be cleaned](docs/screenshots/home.png)

| Junk files | Leftovers |
|---|---|
| ![Junk files](docs/screenshots/files.png) | ![Leftovers](docs/screenshots/leftovers.png) |

| Registry | Backups |
|---|---|
| ![Registry](docs/screenshots/registry.png) | ![Backups](docs/screenshots/backups.png) |

## Install

Download **JettisonSetup.exe** from the [latest release](https://github.com/cyberjunky/jettison/releases/latest) and open it. If Windows shows *Windows protected your PC*, click **More info** and then **Run anyway**: Jettison is signed with its own certificate, which Windows does not know.

Setup asks for administrator rights, downloads the version for your computer (x64 or ARM64), checks its signature, trusts the certificate and installs the package. Nothing else needs to be installed. Run it from an account that is an administrator: Windows installs the app for the account that confirms the prompt.

- **Update:** use *Settings → Updates → Check for updates*, or open Setup again. With *Check for updates every day* (off by default) Jettison tells you about a new version on *Home*. It never installs anything by itself.
- **Remove:** use *Settings → Apps* in Windows. Your settings and backups stay in `%LocalAppData%\Jettison` and `%ProgramData%\Jettison`; delete those folders if you do not need them any more.
- **Scripts:** `JettisonSetup.exe /quiet` installs or updates without a window.

## What it cleans

| | Found | Selected for you |
|---|---|---|
| **Windows** | Temporary files, Windows Update downloads, Delivery Optimization, thumbnails, shader caches, temporary internet files | Yes |
| | Recycle Bin | No |
| **Logs and reports** | Error reports, crash dumps of programs, old Windows logs, old app logs | Yes |
| | Crash dumps of Windows | No |
| **Web browsers** | Caches of Edge, Chrome, Brave, Vivaldi, Opera, Chromium and Firefox. Never history, cookies or passwords. | Yes |
| **Apps** | Caches of desktop apps (Discord, Slack, Visual Studio Code and others), installers left by updaters, Steam, Epic Games, Adobe | Yes |
| **Developer tools** | Download and build caches of npm, NuGet, pip, Yarn, pnpm, Gradle, Cargo, Go and Visual Studio | No |
| **Docker** | Stopped containers, untagged and unused images, build cache | No |
| | Unused volumes | Never |
| | Unused space in Docker's disk file | No |
| **Leftovers** | Folders in Program Files and AppData without an installed program | Never |
| | Empty folders | No |
| | Broken shortcuts | Yes |
| **Registry** | Uninstall, startup, App Paths, compatibility, MuiCache, context menu and *Open with* entries of programs that are gone | Yes |
| | Shared files, installer folders, firewall rules | No |
| | COM components | Never |

Cleaning the registry is tidying up. It does not make Windows faster. Entries are removed right away, but Windows and File Explorer can keep using what they already loaded, such as context menu commands and firewall rules, until you restart.

## Large files and duplicates

Two pages apart from the cleanup, for your own files. Choose your files, a drive or a folder, and scan.

- **Large files** shows the 500 largest files, and the size of every folder. Open a folder to see what is in it.
- **Duplicates** finds files of 1 MB and more with exactly the same contents; names do not matter. Select copies yourself, or keep the oldest or newest of each. One copy always stays. Files that are only online (OneDrive) are not downloaded, and Windows, programs, hidden folders and `node_modules` are left out.

What you select goes to the Recycle Bin, so the space is free after you empty it. If a file does not fit in it, Windows asks before deleting it for good. Files of Windows and of programs, and everything under *Never clean*, cannot be selected. Nothing is ever selected for you.

## How it stays safe

- **Age.** Temporary files must be 7 days old and logs 30 days (you can change this).
- **In use or changed?** Then it stays. Caches of a running program are skipped.
- **Links are never followed.** Right before a file is removed, its real location is checked again, so a folder that was swapped for a junction cannot lead to another file.
- **Protected places.** Windows itself, your documents, pictures, downloads, desktop and OneDrive are refused, whatever a rule says. Add your own folders under *Settings → Never clean*.
- **Registry.** An entry is only reported when Windows is certain that the file is gone. Network paths, disconnected drives and folders without access do not count as gone. The check is repeated right before removal.
- **Backup first.** What should be backed up but cannot be, for example because the disk is full, is not removed.

**Leftovers are a best guess.** Jettison compares folders with installed programs, Store apps, services, scheduled tasks, shortcuts, `PATH` and running programs. A portable program that you never installed can still look like a leftover. Check each one; game saves and crypto wallets often live in these folders.

**Docker** is only looked at while it runs; Jettison does not start it. It asks the Docker Engine on your own PC and never forces anything, so what a container uses stays. Nothing of Docker can be backed up. Docker Desktop keeps everything in one disk file, which does not get smaller by itself. After cleaning in Docker, Jettison waits until Docker does not use that file, normally about 5 minutes after the last container stops, and then makes it smaller. It never stops or starts Docker. If you close Jettison first, it does this the next time it is open. This works with the WSL 2 engine.

## Windows tweaks

Five pages with switches for Windows itself. Nothing is switched on for you.

| | For example |
|---|---|
| **Privacy and ads** | No advertising ID, no tips and suggested apps, no ads in Settings and Edge, less diagnostic data, no activity history |
| **Copilot and AI** | Turn off Windows Copilot, Click to Do, and AI in Edge, Paint and Notepad |
| **Taskbar and Start** | Icons on the left, hide search and Task view, window names, *End task*, no web results in Start |
| **File Explorer** | File name extensions, hidden files, the full right-click menu, open on This PC, hide Home and Gallery |
| **System** | No wait for startup apps, full shutdown, no restart for updates while you are signed in, no game recording, no mouse acceleration |

![Windows tweaks](docs/screenshots/tweaks.png)

- **Clear.** Each switch says what it does and when you see it. Open a row for the exact registry values.
- **Undo.** Before a change, Jettison saves what you had in `%LocalAppData%\Jettison\tweaks.json`. Switching off puts exactly that back. What you changed yourself since then stays. If a tweak was already on before you used Jettison, Jettison asks first, and switching it off sets the default of Windows.
- **Administrator.** Switches with this label change the whole PC or a policy of Windows, and need *Restart as administrator*. With a policy, Windows or Edge can say that your organization manages the setting.
- **Left out.** What cannot be undone, such as removing apps and turning off Recall (Windows then deletes its snapshots), and what makes your PC less safe.

Undo the tweaks before you remove Jettison if you do not want to keep them.

## Backups

| Cleaned | Backups are in |
|---|---|
| Normally | `%LocalAppData%\Jettison\Backups` |
| As administrator | `%ProgramData%\Jettison\Backups`, writable by administrators only |

A backup is a folder with `.zip` and `.reg` files, so you can also open it without Jettison. Restoring gives files their original place and date, but not special permissions. Backups are deleted after 30 days by default.

Temporary files and caches are not backed up unless you choose *Back up everything*. The Recycle Bin cannot be backed up.

## Building from source

You need the [.NET 11 SDK](https://dot.net).

```powershell
dotnet build Jettison.slnx -p:Platform=x64
dotnet test --project tests/Jettison.Core.Tests -p:Platform=x64
.\publish.ps1                 # artifacts\publish\win-x64, with everything included; -Runtime all for x64 and ARM64
.\msix.ps1                    # signed package from that folder; add -Publish to run publish.ps1 first
.\msix.ps1 -Install           # also install it on this computer
```

### Making a release

Releases are signed with the certificate whose thumbprint is in `Directory.Build.props`. The release workflow reads it from the GitHub secrets `SIGNING_PFX` (the .pfx file as base64) and `SIGNING_PASSWORD`. Keep a copy of the .pfx file safe outside the repository: installed copies only accept updates signed with it.

For each release: set `<Version>` in `Directory.Build.props`, add a section to `CHANGELOG.md`, and push a tag such as `v0.1.0`. The [release workflow](.github/workflows/release.yml) does the rest. `.\msix.ps1 -Runtime all -Publish` makes the same files on your own computer, signed with a certificate of its own that it creates the first time.

The tests run on a made-up PC in a temporary folder and a registry key of their own. To try the app the same way, start a Debug build with `Jettison.exe --demo <folder>`.

| | |
|---|---|
| `src/Jettison.Core` | Scanning, cleaning, backup. To add something to clean, add a rule to [FileRules.cs](src/Jettison.Core/Scanning/FileRules.cs). Tweaks are in [TweakCatalog.cs](src/Jettison.Core/Tweaks/TweakCatalog.cs). |
| `src/Jettison.App` | The WinUI 3 app |
| `src/Jettison.Setup` | JettisonSetup.exe |

## Support the project

Jettison is free and open source. If it gave you back some disk space, please consider supporting its development:

[![Donate via PayPal](https://img.shields.io/badge/Donate-PayPal-blue.svg?style=for-the-badge&logo=paypal)](https://www.paypal.me/cyberjunkynl/)
[![Sponsor on GitHub](https://img.shields.io/badge/Sponsor-GitHub-red.svg?style=for-the-badge&logo=github)](https://github.com/sponsors/cyberjunky)

Jettison itself asks too, but rarely: a small card in the corner of the window, first 14 days after you start using it. *Maybe later* waits 30, 60 and then 90 days; *Don't show again* or a donation ends it.

## Credits

The rules and code are our own. [BleachBit](https://github.com/bleachbit/bleachbit) and [Winapp2](https://github.com/MoscaDotTo/Winapp2) helped to decide what is worth cleaning, and [Bulk Crap Uninstaller](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller) showed how to recognise leftovers.

## License

[MIT](LICENSE)
