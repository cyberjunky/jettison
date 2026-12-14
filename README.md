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

Setup asks for administrator rights, downloads the version for your computer (x64 or ARM64), checks its signature and installs it in Program Files. Nothing else needs to be installed.

- **Update:** use *Settings → Updates → Check for updates*, or open Setup again. With *Check for updates every day* (off by default) Jettison tells you about a new version on *Home*. It never installs anything by itself.
- **Remove:** use *Settings → Apps* in Windows. Your settings and backups stay, unless you choose to delete them too.
- **Scripts:** `JettisonSetup.exe /quiet` installs or updates without a window, and `/uninstall /quiet` removes.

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
| **Leftovers** | Folders in Program Files and AppData without an installed program | Never |
| | Empty folders | No |
| | Broken shortcuts | Yes |
| **Registry** | Uninstall, startup, App Paths, compatibility, MuiCache, context menu and *Open with* entries of programs that are gone | Yes |
| | Shared files, installer folders, firewall rules | No |
| | COM components | Never |

Cleaning the registry is tidying up. It does not make Windows faster. Entries are removed right away, but Windows and File Explorer can keep using what they already loaded, such as context menu commands and firewall rules, until you restart.

## How it stays safe

- **Age.** Temporary files must be 7 days old and logs 30 days (you can change this).
- **In use or changed?** Then it stays. Caches of a running program are skipped.
- **Links are never followed.** Right before a file is removed, its real location is checked again, so a folder that was swapped for a junction cannot lead to another file.
- **Protected places.** Windows itself, your documents, pictures, downloads, desktop and OneDrive are refused, whatever a rule says. Add your own folders under *Settings → Never clean*.
- **Registry.** An entry is only reported when Windows is certain that the file is gone. Network paths, disconnected drives and folders without access do not count as gone. The check is repeated right before removal.
- **Backup first.** What should be backed up but cannot be, for example because the disk is full, is not removed.

**Leftovers are a best guess.** Jettison compares folders with installed programs, Store apps, services, scheduled tasks, shortcuts, `PATH` and running programs. A portable program that you never installed can still look like a leftover. Check each one; game saves and crypto wallets often live in these folders.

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
.\publish.ps1                 # artifacts\publish\win-x64, with everything included
```

### Making a release

Once, before the first release: `.\new-certificate.ps1 -ExportTo <file outside the repository>.pfx -GitHub` makes the signing certificate, writes its thumbprint to `Directory.Build.props` (commit this) and stores the certificate as GitHub secrets. Keep the exported file safe: installed copies only accept updates signed with it.

For each release: set `<Version>` in `Directory.Build.props`, add a section to `CHANGELOG.md`, and push a tag such as `v0.1.0`. The [release workflow](.github/workflows/release.yml) does the rest. `package.ps1` makes the same files on your own computer.

The tests run on a made-up PC in a temporary folder and a registry key of their own. To try the app the same way, start a Debug build with `Jettison.exe --demo <folder>`.

| | |
|---|---|
| `src/Jettison.Core` | Scanning, cleaning, backup. To add something to clean, add a rule to [FileRules.cs](src/Jettison.Core/Scanning/FileRules.cs). |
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
