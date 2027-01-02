---
title: Project overview
subtitle: OpenFieldHub 3.2
---

This document says what the project is for, what was decided and why, and where it stands. The [user guide](user-guide.md) and the [server guide](server-guide.md) explain how to use and run it, and the [developer guide](developer-guide.md) how it is built.

# Purpose

Engineers need the right device file to configure a network: the GSD of a drive, the GSDML of a remote I/O station, the EDS of a sensor. These files are spread over vendors' websites, old laptops and project folders. Several releases exist, some have been changed by hand, and the site often has no internet.

OpenFieldHub gives a team one library that says which file is which, keeps every version, and is there on site.

# Scope

| Included | Not included |
|:-----------------------------------------|:-----------------------------------------|
| Device description files and their versions | PLC project files and programs |
| Manuals, notes and pictures of a device | General document management |
| The set of device files used on a job | Configuring networks or devices |
| Combining GSD files for a PROFIBUS link | Other engineering tools |
| One team with one server | Several separate organisations on one server |

# Requirements

| Requirement | How it is met |
|:-------------------------------------|:------------------------------------------------|
| A server with a web page | A Docker container with the whole library |
| Native apps for Windows and Linux | Installed programs, without Docker or a separate runtime |
| Work without a network and sync later | The app has its own library and merges changes with the server |
| Choose what is offline | Details are always synced. Files are kept by choice or fetched when opened. |
| Edited files beside the vendor's | Grouped by the vendor's version, each with a community version of its own. The vendor's latest file is the default. |
| Language versions under one entry | `.gse`, `.gsg` and others are variants of one device |
| Common device file types | Ten file types are read, and others can be stored |
| Search and filter | By vendor, device type, file type, network, language and state |
| Projects | Made in the app or on the web page, shared, merged and exported |
| Levels of access | Looking around without signing in, users, and administrators. The first is off until an administrator turns it on. |
| Projects have versions | Saved on request with a comment, restored and exported, up to a number that administrators and users set |
| Deleted files can come back | A recycle bin with a time that administrators set, and an audit trail |
| Manuals tied to a device | Attached or linked, and offered with a download |
| Update the server from the web page | An administrator starts it. A backup comes first, and a failed update is taken back. |
| Backups without stopping the server | Nightly snapshots to another disk, off until an administrator sets a folder, and a command that restores one |
| Tell app users about a new version | A notice in the app, with a download from their own server |
| Built-in readers, optional in the apps | PDF, Markdown and text. A choice during installation and in the settings. |
| Replace Siemens' GSD tool | The PROFIBUS link builder |

# Decisions

**One core for the server and the app.** Both use the same code for reading files, storing them and merging changes, so they cannot disagree about what a file is.

**Files are never overwritten.** Each change adds a revision, and only what was deleted goes after a time. The wrong device file can stop a plant, so it must always be possible to go back and to see what changed.

**Everyone who signs in can delete, and nothing is lost at once.** Asking an administrator for each wrong file means that wrong files stay. A recycle bin and a record of who did it protect better than a ban.

**Both sides are kept in a conflict.** A program cannot judge which of two edits to a device file is right. It keeps both and asks.

**Projects hold exact files.** A newer release in the library does not change a finished job. Someone has to decide to update it.

**The app gets the details first.** A library with manuals becomes large. The details are small, so everyone can search everything, and only the files that are needed take up space.

**The readers can be left out.** A PDF reader handles files from outside in native code and takes about 8 MB. Those who prefer their own reader do without it.

**Siemens' tool was rebuilt, not included.** The link builder is new code whose output was compared with the original. Siemens' templates cannot be passed on, so each team adds them once from its own copy.

**The web page has no framework and no build step.** There is less to update, and it opens fast.

**Updates come as finished releases, and a person starts them.** The server does not build itself from the source, since that could break half way. The part that controls Docker is a separate, optional helper, so that a break-in on the web server does not reach the whole computer.

# Status

Version 3.2 is complete for the requirements above. The [change register](https://github.com/TheLooneyLab/OpenFieldHub/blob/main/CHANGELOG.md) lists what each version added.

## Known limits

| Limit | What it means |
|:------------------------------------|:------------------------------------------------|
| No real CSP+, FDI or DTM files were available | Reading CSP+ and FDI has not been tried on real files, so check the first ones. DTM files are only stored. |
| HTTP stays on until an administrator turns it off | Move everyone to the `https` address, then turn HTTP off under **Connection**. |
| The Windows setup is not signed | Windows shows a SmartScreen warning. A code signing certificate would remove it. |
| Changed GSDML and IODD files keep the vendor's checksum | Some engineering tools refuse them. |
| Only 64-bit Intel and AMD computers | There is no app for ARM computers or for macOS. |

## Ideas for later

Nothing here has been decided:

- Signing the Windows setup.
