# OpenFieldHub

[![Build](https://github.com/TheLooneyLab/OpenFieldHub/actions/workflows/build.yml/badge.svg)](https://github.com/TheLooneyLab/OpenFieldHub/actions/workflows/build.yml)

One library for the device files of an automation team: GSD, GSDML, EDS and more, with their versions, manuals, pictures and notes. A server with a web page holds the shared library. Apps for Windows and Linux sync with it and work without a network on site.

![The app with a device selected](docs/images/app-browse.png)

## What it does

| | |
| --- | --- |
| **Reads device files** | Vendor, model, ident number, network and more come from the file itself. |
| **Keeps every version** | Files are grouped by the vendor's version, and edited ones stand below it with a community version of their own. The vendor's latest is the default, and you can export or add to a project any other. Languages such as `.gse` and `.gsg` sit under one device. |
| **Finds them again** | Search, and filter by vendor, device type, file type, network, language and state. |
| **Holds manuals** | Attach manuals, notes and pictures to a device. PDF, Markdown and text open in the web page and the app. |
| **Works offline** | The app knows the whole library and keeps the files you choose on your computer. It can also copy them to ordinary folders for your engineering tools. |
| **Builds projects** | A project keeps the exact files used on a job. Make one from a Logix, TIA Portal, SIMATIC Manager, Mitsubishi or Omron file. Share it on the server or export it as a package. |
| **Edits and compares** | Change a file in the built-in editor, and compare any two revisions line by line. |
| **Combines GSD files** | The PROFIBUS link builder makes the file for a Siemens DP/PA-Link or Y-Link, as Siemens' GSD tool does. |

**File types read:** PROFIBUS GSD, PROFINET GSDML, EtherNet/IP, DeviceNet, ControlNet and CANopen EDS, CANopen and POWERLINK XDD, EtherCAT ESI, IO-Link IODD, CC-Link CSP+, HART and PA EDD, and FDI packages. Others, such as DTM, can be stored with details entered by hand.

## Get started

### Server

You need Docker on a computer that stays on.

1. Copy `.env.example` to `.env` and set `ADMIN_PASSWORD` to at least 10 characters.
2. Run `docker compose up -d --build`.
3. Open `https://<server>:18443`, accept the self-signed certificate, sign in as `admin`, and add the other users under **Users**.

The server also answers over plain HTTP until you turn that off, so keep it on a private network. The [server guide](docs/server-guide.md) covers backups, updates and HTTPS.

### App

1. Open the [latest release](https://github.com/TheLooneyLab/OpenFieldHub/releases/latest).
2. Download and install the file for your system:

   | System | File |
   | --- | --- |
   | Windows | `...-windows-x64-setup.exe`, or the portable zip to run it without installing |
   | Debian and Ubuntu | `openfieldhub_..._amd64.deb`, and `openfieldhub-readers_..._amd64.deb` to read manuals in the app |
   | Other Linux systems | `...-linux-x64.tar.gz` |

3. Open **Settings** and enter the same address as for the web page, with your user name and password.

A server with access to GitHub offers these files itself under **Get the app**. Update the server before the apps. The app also works on its own, without a server.

## Documentation

| Document | What it covers | |
| --- | --- | --- |
| [User guide](docs/user-guide.md) | Daily work with the web page and the app | [Word](docs/word/user-guide.docx) |
| [Server guide](docs/server-guide.md) | Installing, users, backup, updates, security | [Word](docs/word/server-guide.docx) |
| [Project overview](docs/project-overview.md) | Purpose, scope, decisions, status and known limits | [Word](docs/word/project-overview.docx) |
| [Developer guide](docs/developer-guide.md) | How it is built, the API, tests and releases | [Word](docs/word/developer-guide.docx) |
| [Change register](CHANGELOG.md) | What changed in each version | |
| [Contributing](CONTRIBUTING.md) | How to make a change | |
| [Security](SECURITY.md) | How to report a security problem in private | |
| [Third-party software](docs/third-party.md) | Parts made by others, and their licences | |

## Develop

With the .NET 10 SDK:

```
dotnet test
dotnet run --project src/DeviceRepo.Desktop -- --data ./data/app
```

| Folder | Contents |
| --- | --- |
| `src/DeviceRepo.Core` | File formats, storage, sync, projects and the link builder, shared by the server and the app |
| `src/DeviceRepo.Server` | API and web page |
| `src/DeviceRepo.Updater` | Optional helper that updates the server |
| `src/DeviceRepo.Desktop` | App for Windows and Linux |
| `tests` | Automated tests |
| `packaging` | Installers |
| `docs` | Guides |

## Licence

Copyright 2026 TheLooneyLab, under the [Apache License 2.0](LICENSE). The parts made by others keep their [own licences](docs/third-party.md).
