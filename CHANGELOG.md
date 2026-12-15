# Changelog

All notable changes to Jettison are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [0.2.0] - 2026-12-15

- Docker: stopped containers, untagged and unused images, the build cache and unused volumes. Nothing is selected for you.
- Jettison is now a Windows package (MSIX), as Parachute and Conduit are. Setup replaces version 0.1.0 and keeps your settings and backups. Windows installs it for your account only, and removes it in *Settings → Apps*; the `/uninstall` option of Setup is gone.
- When files stay because they are in use, the list says so, also after a new scan.
- *Drives* on *Home* leaves out Google Drive and other drive letters that are not a disk of this PC. A file that is missing on one of those no longer makes a registry entry count as dead.
- A back button next to the heading of a category, also with Alt+Left.

## [0.1.0] - 2026-12-14

First version.

- Scan for temporary files, caches, old logs, crash dumps, leftovers of removed programs, broken shortcuts and dead registry entries.
- Backup before cleaning, and restore of a whole backup or a single item.
- Works with normal rights; restarts as administrator for system files.
- Setup installs, updates and removes Jettison.
- A small card asks for a donation, first after 14 days. *Don't show again* ends it.
- *Settings → Updates*: *Check for updates* shows what is new and starts Setup. With *Check for updates every day* (off by default) a message on *Home* tells you about a new version. Nothing is installed without asking.
