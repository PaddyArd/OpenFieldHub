---
title: Developer guide
subtitle: OpenFieldHub 3.2
---

This guide explains how the software is built, so that you can change it. It assumes that you know C# and have read the [user guide](user-guide.md).

# Overview

The server and the app share one library, `DeviceRepo.Core`. Both hold a `Repository`: a SQLite database and a folder of files. The database is complete in both. The folder is complete on the server, while the app holds only the contents that are kept offline or were opened. Sync exchanges the differences over HTTP.

| Project | Contents |
|:-----------------------------|:------------------------------------------------------------|
| `src/DeviceRepo.Core` | File formats, storage, sync, projects, comparison and the PROFIBUS link builder. No user interface and no web server. |
| `src/DeviceRepo.Server` | ASP.NET Core API, accounts, and the web page in `wwwroot`. |
| `src/DeviceRepo.Updater` | The optional helper that updates the server's container. |
| `src/DeviceRepo.Desktop` | App for Windows and Linux, made with Avalonia. |
| `tests/DeviceRepo.Tests` | Tests of the core and of the server in memory. |
| `tests/DeviceRepo.Desktop.Tests` | Opens the app's window without a screen, and syncs apps with a real server process. |
| `packaging` | Installers. |

The web page is plain JavaScript modules without a build step or packages. The app builds its views in C# code. Its colours are in `App.axaml`, and those of the web page in `app.css`. Keep the two the same.

# Set up

You need the .NET 10 SDK. An editor such as Visual Studio, Rider or VS Code opens `DeviceRepo.slnx`.

Start the app with a library of its own, so that it does not touch your real one:

```
dotnet run --project src/DeviceRepo.Desktop -- --data ./data/app
```

Start the server at `http://localhost:8080` in a Linux shell:

```
ADMIN_USERNAME=admin ADMIN_PASSWORD=change-this-1 dotnet run --project src/DeviceRepo.Server
```

Or in PowerShell:

```
$env:ADMIN_USERNAME = "admin"; $env:ADMIN_PASSWORD = "change-this-1"
dotnet run --project src/DeviceRepo.Server
```

If Windows reserves port 8080, set `URLS` to other addresses, such as `http://localhost:18080;https://localhost:18443`. The server also listens for HTTPS on port 8443, unless `URLS` is set and has no `https` address.

Changes to files in `wwwroot` need a rebuild of the server project, because the build copies them.

| Variable | Used by | Meaning |
|:-------------------------|:------------|:--------------------------------------------------|
| `DATA_DIR` | Server | Folder for the library and accounts, `data` by default. |
| `ADMIN_USERNAME`, `ADMIN_PASSWORD` | Server | The first administrator. |
| `URLS`, or `HTTP_PORTS` and `HTTPS_PORTS` | Server | Where to listen, ports 8080 and 8443 by default. |
| `PUBLIC_HTTPS_PORT` | Server | The HTTPS port that people use, if Docker maps it to another. Only for the address on the Connection page. |
| `MAX_UPLOAD_MB` | Server | Largest request, 512 by default. |
| `UPDATE_CHECK` | Server | `off` stops looking for releases. |
| `UPDATE_REPOSITORY`, `UPDATE_TOKEN`, `UPDATE_API` | Server | Where releases come from. For forks, private forks and tests. The former addresses `PaddyArd/GSDRepo` and `PaddyArd/OpenFieldHub` stand for the one of today, because servers that are updated with the button keep their settings. |
| `DOWNLOADS_DIR`, `BACKUPS_DIR` | Server, helper | Folders for the exchange between the two, in `DATA_DIR` by default. |
| `SNAPSHOTS_DIR`, `SNAPSHOT_TIME`, `SNAPSHOT_KEEP` | Snapshots | Where they go, when, and how many. The folder is `snapshots` in `DATA_DIR` by default. |
| `SNAPSHOT_RETRY_MINUTES` | Snapshots | Time until a failed snapshot is tried again, 60 by default. For tests. |
| `SNAPSHOT_FOLDER` | Snapshots | What the administrator set as the folder outside the container. Only to notice a new place, and to warn when it is empty. |
| `MINIMUM_APP_PROTOCOL` | Server | Turns away older apps, to try out what people see. `6` stops every app of today. |
| `OPENFIELDHUB_DATA` | App | Data folder, the same as `--data`. `DEVICEREPO_DATA`, the name from before 3.0, works as well. |

## Names from before 3.0

The program was called Device File Repository up to version 2. Some names stay as they were, because an installed copy is found by them:

| Name | Where | What a new one would break |
| --- | --- | --- |
| `DeviceFileRepository` | Data folder of the app, if it exists already | The library and the sign-in |
| `DeviceFileRepository` | Uninstall key in the Windows registry | Updates over an earlier install |
| `device-file-repository` | Docker project, volumes and images | The library of the server, and the Update button |
| `device-file-repository.json` | Marker in snapshot folders | Existing snapshots |
| `devicerepo`, `X-DeviceRepo` | Sign-in cookie and headers | Sign-ins, and older apps |

The namespaces in the code are still `DeviceRepo.*`.

# Storage

`Repository` is the only class that touches the database. It is split into partial files by subject, such as `Repository.Import.cs` and `Repository.Sync.cs`. A flag in the constructor tells it whether it is the server's.

```
library/
  library.db     SQLite in WAL mode
  blobs/         File contents, named by their SHA-256
accounts.db      Server only: users and sign-ins
```

| Table | One row is |
|:----------------|:----------------------------------------------------------------|
| `devices` | A device with vendor, model, ident number and notes. |
| `revisions` | One stored file. Never changed later, only added or marked deleted. Only the server may give an edit another community number when it arrives. |
| `pictures` | An attachment of a device: a picture or a document, by `kind`, as a file or a link. The class is `Attachment`. **Links** on the page of a device shows the documents that have a `url`. They stay documents, so that older apps sync them. |
| `marks` | What is said about one exact file of a device: its source, bus revision, firmware, or the result of the signature check. |
| `projects` | A project with its owner and access. |
| `project_items` | A file in a project, held by checksum, with the firmware that is installed in the device. |
| `project_versions` | A saved version of a project: its number, comment and details. |
| `project_version_files` | A file in a version, held by checksum. |
| `offline` | A device or project to keep in this app, and whether its pictures and documents come too. Never synced. |
| `recycled` | Server only: who deleted a record and when, and whether it was removed for good. |
| `deletion_requests` | Server only: who asked for a shared project to be deleted, and what was decided. |
| `shared_once` | Projects that were shared at some time. The server fills it, and an app learns it from `WasShared`. |
| `audit` | Server only: the audit trail. Only added to. |
| `audit_files` | Server only: the device files that an entry of the audit trail stands for. |
| `meta` | Settings and counters, such as the sync position. |

Rules to keep:

- **Record IDs come from the content.** `Identity` makes the ID of a device from its format, vendor and ident number, and the ID of an imported revision from its device and checksum. Two people who add the same file offline make the same record. A change to `Identity` splits existing devices in two.
- **Revisions form lines.** A line is one variant and language of a device. `ParentId` links a revision to the one it was made from.
- **The current file is the vendor's latest.** `BuildLines` orders a line by `CompareVendorVersions` in `Repository.Community.cs`: first the numbers in the version, then the date in the file, then the time it was added. Nobody has to choose, and every copy of the library finds the same file. An edit is the current file only if the line has no file of the vendor.
- **A conflict is two ends among the edits of one version of the vendor's file**, as `SourceVersion` has it. `EndIds` has the latest edit of each version, and `HeadIds` what there is to choose from. Files of the vendor are never in conflict. Resolving one adds a revision whose `MergedIds` names the others, and so does an edit by someone who was told of the others: the editor sends them as `seen`. An app from before community numbers has the older rules, and shows the last edit as the current file.
- **A community number stands for one content of a line and one version of the vendor's file.** `CommunityBase` holds that version, as `SourceVersion` of the vendor's file had it. `Repository.Community.cs` finds it through `ParentId`, and gives an edit the next number of that version, never one that a deleted edit had. Restoring and resolving copy both with the contents, because the parent of a restored revision is the edit it replaced. The server may change the number of a revision that it receives, so an app takes over what the server sends.
- **Deleting only sets a flag**, so that the deletion can be synced. Call `Track` wherever the flag may change: it fills `recycled` and `audit`. After `RecycleDays` the server sets `purged` and removes contents that nothing else uses. The record stays as deleted for good, because an app may still have to hear of it. The app removes contents as described under Offline files.
- **Files that are added together have one entry** in the audit trail. `Repository.Audit.cs` keeps the batch in memory while its requests arrive. The sender names it in the header `X-DeviceRepo-Batch`: the web page for an import in several uploads, and the app for a sync. For an app that sends no name, requests less than 10 minutes apart are one batch. Whoever logs something about a project in `ApplyPush` adds it to `LoggedProjects`, so that it is not logged twice.
- **The server says who deleted something**, from the sign-in and never from the record. `Repository.Recycle.cs` decides who may restore it.
- **Project items are pinned by checksum**, so a project keeps working when a revision is deleted.
- **A version never changes**, except that the server may give it another number and that it can be deleted. A number is never given twice. `Repository.Versions.cs` has the rules, also for how many are kept. An app with a server leaves the trimming to it.
- **A mark belongs to a checksum and not to a revision**, so an edited file has none, and a restored one has its marks again. `Repository.Trust.cs` works out the state from the marks. `signed` and `broken` are never stored as a state, because they follow from the signature. A mark does not keep a file from being cleaned up.
- **Every new place that holds a checksum** must be known to the queries in `Repository.Contents.cs`. Otherwise the daily cleaning deletes the file, or a person who may see it is refused.

## Change the database

The schema is in `Repository.cs`, with its version in `SchemaVersion`. When you change the schema, raise `SchemaVersion` and add a step to `Upgrade`, which first copies the old database to `library-before-upgrade.db`. An older program refuses to open a newer database.

| Schema | Program | Change |
|:-------|:--------|:--------------------------------------------------------|
| 1 | 2.0 | First version. |
| 2 | 2.1 | Documents, file sizes and the table `offline`. An upgraded app keeps every device and project it already had offline. |
| 3 | 2.5 | Site, plant area and PLC of a project. |
| 4 | 2.5 | Versions of projects. |
| 5 | 3.0 | Source and compatibility of files, and the column `trust` of `devices` for the list and the filter. Checks the signatures of packages that are there. |
| 6 | 3.0 | The installed firmware of the files in projects and their versions. Null means that an older program saved the entry and knew nothing about it. |
| 7 | 3.2 | Community versions of edited files. Files that were edited before get their numbers, and the current file of every line is worked out again. |

The tables `recycled`, `audit`, `audit_files`, `deletion_requests` and `shared_once` came later without a new number, because older programs do not mind them. The server makes them when they are missing.

# Sync

`SyncClient` in the app starts every sync. The server never calls an app.

`SyncClient` accepts a certificate that the system trusts, and otherwise only the one whose fingerprint it was given. Anything else raises `UntrustedCertificateException` during the TLS handshake, before a password or a token is sent. Send every request to the server through this class, so that the check applies.

1. **Info.** The app asks for the server's library ID, its own rights and the server's current run.
2. **Push.** The app sends records whose `dirty` count is above zero, 300 at a time. Before that it asks which file contents are missing and uploads those.
3. **Pull.** The app asks for everything after its cursor, the highest `seq` it has seen.
4. **Download.** The app fetches the contents that are to be kept offline and are not there yet.

`SyncClient.Protocol` is the version of the exchange. Raise it when an older server or app would lose data. An app refuses to sync with a server whose number is lower.

`SyncClient.MinimumProtocol` is the oldest app that the server lets sync. Raise it only when an older app would lose something, because it stops everyone until they have the new app. Apps send their number in the header `X-DeviceRepo-Protocol`. Those before 2.3 send none and count as 2. A refused app gets status 426 with a text for the person.

An older app leaves out the fields that it does not know. The server must not take that for a cleared field, so such a field is null in the app as long as nothing is known, and empty once someone cleared it. `Project.WithUnsaidFrom` puts the server's value in the place of null.

To add another field to a project, go through the places that name `Area` or `area`: the records in `ProjectModels.cs`, the table and `Upgrade` in `Repository.cs`, `Repository.Projects.cs`, the form and the page in `Dialogs.cs` and `ProjectViews.cs`, and `projects.js`. Then raise `SyncClient.Protocol`, because an older server would drop the field.

On the server every write gets the next number from one counter, stored in `seq`. In the app every write raises `dirty`. An upload clears `dirty` only if the record did not change in the meantime, so an edit during a sync is not lost.

| Case | What happens |
|:-----------------------------------------|:-------------------------------------------------|
| Two edits of the same version of a file | Both are kept, and the line is in conflict. |
| Edits of different versions of the vendor's file | Both are kept, each below its version. The vendor's latest file stays current. |
| Two people edited a file under the same community number | The one that arrives later gets the next free number. What was restored from it goes along. |
| An app or server from before community numbers sends none | The server gives one. An app keeps its own. |
| Device details changed in both places | The newer change wins. Both texts of the notes are kept if both sides changed them. |
| Joined notes over 64 KB | The server keeps its own, and stores the others as a document. |
| Two people saved a version under the same number | Both stay. The one that arrives later gets the next free number. |
| A version is sent that the server already has | Nothing changes. An app cannot change or delete it. |
| The source or compatibility of a file changed in both places | The later change wins. |
| Someone who is no administrator sets, changes or removes `verified` | The server refuses it, says why, and sends its mark back. |
| An administrator's app sends a `verified` that someone else set | Refused too. Only the person who checked the file can vouch for it. |
| An app sends the result of a signature check | Refused. The server checks for itself, and the app takes over its result. |
| Project files added or removed in both places | Both changes apply. |
| The same project file moved to two revisions | Both stay in the project, and `ChoiceGroup` marks them for a choice. |
| A record is deleted | Everyone who can change it may do this. It goes to the recycle bin of the server. |
| A deletion of a record that the app never had from the server | The server ignores it and sends its copy. Otherwise a private library that is connected would delete the files of everyone. |
| Someone who is no administrator deletes a project that is or was shared | The server refuses it, says why, and sends its copy back. An app of today does not offer it. |
| A deletion is undone | Only by the person who deleted it or an administrator, and for devices and projects only from an app that knows of the deletion. |
| A change that the person may not make | The server refuses it and sends back its own copy. |
| A project that is not shared with the person | It is sent as deleted, without any details. |
| Another person signs in on the same computer | Projects of others are dropped and everything is fetched again. |
| Another server | Everything in the app counts as unsent. |
| A server restored from a backup | Everything in the app is offered again. |

To tell who changed the notes, an app remembers the fingerprint of the notes that an unsent change started from, under `notes_base:` in `meta`, and sends it as `NotesBase`. If it matches the server's notes, nobody else changed them.

A restored server is recognised by its runs. The server stores a new run ID each time it starts, and the app remembers the run of its last sync. A restored server does not know later runs, which tells the app that its cursor is no longer valid. A copy of a running server would hold the run that goes on, so `Snapshots` removes all runs from its copies.

The server takes the author of a change from the sign-in, not from the record. It also limits times that lie in the future, so a wrong clock cannot win every merge.

# Offline files

`Repository.Offline.cs` decides which contents the app holds. The query `Wanted` lists them from the setting `offline_mode`, the table `offline` and the link templates, which are always there.

- A view that needs contents calls `AppState.FetchAsync` first. It downloads what is missing, or explains why it cannot. `Blobs.Read` alone fails for a file that is only on the server.
- What a person adds, edits or puts in a project of their own is marked to be kept, by `KeepOwn`.
- `GetUnneeded` never returns contents that the server may not have: records without a `seq`, records with unsent changes, and everything in an app without a server.
- Code that saves contents and then records them holds `Adding()`, so that a removal cannot come between the two.

# Mirror

`Mirror.cs` copies what is kept offline to ordinary folders, and `Repository.Mirror.cs` lists what belongs there. `AppState` runs it after changes and syncs. The choices are in `settings.json`, and are off by default.

`mirror.json` beside the library lists each copy with its checksum. Rules to keep:

- Only a file that is on the list and still has the listed contents is replaced or removed. The contents are read again before that, because size and time are only used to skip files that are up to date.
- The list is saved before the first file is written, with the old and the new checksum, so that a crash leaves no unknown files.
- The folder that a person chose is never created. If it is gone, it may be on a drive that is not connected.
- If the contents of a newer revision are not here yet, the earlier copy stays.
- Names go through `Clean`, because they come from other people's files.

Keep `GetMirrorItems` in step with the query `Wanted`.

# Reading documents

`Reader` in the core decides by the name and the content whether a document is shown as PDF, Markdown or text. Documents are uploaded by users, so treat them as hostile.

- **Notes** of a device go through the same parser. `DeviceNotes` holds their limit, which `UpdateDevice` and `ApplyPush` check.
- **Markdown** is parsed with Markdig into plain blocks by `MarkdownDocument`. HTML becomes text, and only `http`, `https` and `mailto` links are kept. The web page builds elements from the blocks and never sets HTML.
- **PDF on the web page** is shown by the browser in a frame. The server sends a file for viewing only if it really is a PDF. Everything else is a download.
- **PDF in the app** is drawn by PDFium, called from `PdfDocument.cs`. The library is in the folder `readers` beside the program. `PdfDocument.IsInstalled` looks for it, and without it documents open in the system's programs. The installers depend on this, so do not move it.

PDFium reads untrusted files in native code. Update the `bblanchon.PDFium` packages with each release.

# Server

`Program.cs` starts the server, `Security.cs` checks each request, `Access.cs` holds the levels and what visitors see, `ApiEndpoints.cs` serves the web page, `SyncEndpoints.cs` serves the apps, and `Https.cs` holds the certificate and opens and closes the ports.

- A sign-in gives a random token. Only its hash is stored. Browsers get it in the cookie `devicerepo`, and apps send it as `Authorization: Bearer`.
- Requests that change something with the cookie also need the header `X-DeviceRepo`. Other websites cannot send it.
- Passwords are stored with PBKDF2 and 600,000 rounds.
- Rights are read for each request, so a change to a user works at once.
- Each route carries its level: `ForAnyone`, `ForVisitors` or `ForAdministrators`. A route without one needs a sign-in. Add every new route to the table in `AccessTests.cs`, which fails otherwise and tries each level against each route.
- `SERVER_MODE` makes the server a workspace or a catalogue. In a catalogue, a route without a level is closed for everyone, unless `InCatalogue` says who may use it. `NotInCatalogue` closes one that has a level. The other routes keep theirs. `OnlyInCatalogue` closes a route in a workspace. The table in `AccessTests.cs` has a letter for each of the two modes.
- `Repository.Mode.cs` holds the mode. It is a setting of the container and not of the library, so that a restored snapshot cannot turn a catalogue into a workspace. The library only remembers the last mode, to notice a change. In a catalogue, the daily cleaning leaves everything alone that belongs to projects. Anything new that runs out by time and belongs to projects needs the same.
- A private catalogue is the mode `catalogue` with `IsOpenToAnyone` off. Ask `IsOpenToAnyone`, and not the mode, whether someone may look without signing in. It is a value of `SERVER_MODE` and not a setting of its own, so that an older server or `docker-compose.yml` refuses it instead of opening the catalogue.
- `Demo.cs` holds the demo. Everyone acts as the same user, without a sign-in, and `Demo.Begin` gives the request either the shared library or the visitor's own copy, as the `Repository` of its services. **Never write to the shared library in a request**, and do not keep a `Repository` from the constructor of a service that a demo uses, because that is always the shared one.
- In a demo, a route is closed unless `InDemo` marks it, and `DemoTests.cs` lists those that are open. A `POST` that changes nothing says `changes: false`, so that it makes no copy. Do not open one that takes files, or that shows something of one visitor to another.
- The devices of the demo are in `DemoFiles`, and `DemoLibrary.cs` adds them at each start. They have to stay made up, and say so.
- `IsVisitor` means that someone gets a visitor's view: without a sign-in, and in a catalogue everyone who is not an administrator.
- `Limits.cs` holds the limits of a catalogue. `CountRequest` runs for every request, `FewVisitorsAtOnce` also counts the expensive ones. A new route that costs much for a visitor needs `FewVisitorsAtOnce`, and `CheckSize` if it reads a whole file.
- In a catalogue, people who are not administrators can only send small requests. A route that has to take more says so with `Access.Accepts`.
- `Repository.Submissions.cs` holds what people send to a catalogue, and ratings. A file that waits is in the blob store but not in `revisions`, so no route gives it out except the one for administrators, and only as a download. Never add submissions to `CanRead` or `IsContentOpenToVisitors`. `SubmittedContents` keeps such files from being cleaned up and puts them in snapshots.
- `SubmissionLimits` lets the server read only one submitted file at a time, because a file can be made to be slow.
- Ratings belong to a device and a checksum, as marks do. They are in a table of their own and must not count for the trust state. Neither table is synced.
- `CatalogueClient` reads another server that is a catalogue, for the app and for a workspace. It limits the size of every answer, follows no redirects and checks every checksum. `Catalogues.cs` decides which addresses a server may reach, and connects to exactly the address that it checked. Never let the server fetch an address that a person can choose in any other way.
- Where a copied file came from is in the notes of its revision and in the note of its mark, so it syncs without a new schema.
- `SignUp.cs` holds the accounts that people make themselves, and `Providers.cs` the other services. Both begin a `Pending` entry and end in `Accounts.Join`. The link from a mail has its token behind the `#`, so it never reaches a log, and only a click on the page uses it, because mail scanners open links.
- With `SIGN_UP=approval`, `Accounts.Join` puts the sign-up into the table `waiting` and not into `users`. Signing in, sessions and rights only look at `users`, so nothing has to ask whether someone is approved. `Approve` moves the entry over. Keep it apart, and keep its data out of the log and the audit trail, because it has to be gone when someone is declined.
- `Accounts.RemoveExpired` runs every hour in `Cleaner`. Anything new about people that runs out by time belongs there.
- Never find an account by an email address that another service gives. Some services pass on addresses that nobody has checked.
- An answer must not tell whether an email address has an account. Mails go through `MailQueue`, so that the time does not tell it either.
- Use `Limits.Network` for anything that counts by address, and never read `X-Forwarded-For` yourself. The proxies in `TRUSTED_PROXY` have already been taken into account in `RemoteIpAddress`.
- Send files with `Results.File` and `Blobs.Find`, not with `Blobs.Read`, which holds all of it in memory.
- `Page.cs` gives out the scripts and styles at `v/<checksum>/`, which changes with each version. Cloudflare and others tell browsers to keep files for hours, whatever the server says, and an old script does not fit a new server. The names in `index.html` stay plain, and `Page.cs` puts the address in.
- A proxy can have the server under a path, so every address on the web page is relative: `api/devices`, never `/api/devices`. `PagePathTests` checks this.
- On the web page, `state.edits` says whether someone may change the library, and `state.projects` whether there are projects.
- Visitors get copies that `ForVisitor` in `Access.cs` makes. They list what is shown, so a new field stays hidden until someone adds it there. Notes that became a document have an ID that `Identity.IsNotes` recognises, and are left out for them.
- Errors come back as `{ "error": "..." }` with a text that can be shown. Throw `DeviceRepoException` for them. Other exceptions give a plain 500.

## API

All paths start with `/api`. Except for `/info` and `/auth`, they need a sign-in. If visitors are allowed, these do not: reading devices, facets, attachments, revisions and `/blobs`, `/compare`, and the exports of devices and revisions.

| Request | Purpose |
|:--------------------------------------------|:----------------------------------------------|
| `GET /auth/options` | Ways to sign in and sign up |
| `POST /auth/signup`, `/auth/join` | Asks for a mail, and makes the account. The answer has `waiting` if it needs approval. |
| `POST /auth/forgot`, `/auth/reset` | The same for a new password |
| `GET /auth/with/{service}` | Goes to Google, Microsoft or GitHub, and comes back at `/return` |
| `GET /info` | Version, library ID, `mode` and who is signed in |
| `POST /auth/login`, `/auth/logout` | Browser sign-in |
| `POST /auth/token` | App sign-in, returns a token |
| `POST /me/password` | Change your own password |
| `GET`, `PATCH /me/settings` | How many versions of your private projects are kept |
| `GET /me/computers`, `DELETE /me/computers/{id}` | Your sign-ins |
| `GET`, `POST /users` | List or add users, administrators only |
| `PATCH`, `DELETE /users/{name}` | Change or remove a user, administrators only |
| `GET /sign-ups`, `POST /sign-ups/{id}/approve`, `/sign-ups/{id}/decline` | People who wait for approval, administrators only |
| `GET /recycled`, `POST /recycled/{id}/restore` | What this person can restore, and restoring it |
| `GET /audit` | The audit trail, administrators only. Parameters: `before`, `limit` |
| `GET /audit/{number}/files` | The device files of an entry, administrators only |
| `GET`, `PATCH /settings` | Visitors, the time for the recycle bin and the versions to keep, administrators only |
| `GET /devices` | Search. Parameters: `text`, `format`, `vendor`, `network`, `category`, `language`, `trust`, `sort`, `offset`, `limit` |
| `GET /facets` | Counts for the filters, with the same parameters |
| `GET`, `PATCH`, `DELETE /devices/{id}` | One device. `notes` in the answer holds its notes as blocks. Send `notesFrom`, the notes you started from, to have a change refused if they are different by now. |
| `POST /notes/preview` | Notes as blocks, without saving them |
| `POST /devices/{id}/restore` | Undo a deletion |
| `POST /devices/{id}/pictures`, `/pictures/link` | Add a picture or a link |
| `POST /devices/{id}/documents`, `/documents/link` | Add documents or a link |
| `GET /attachments/{id}`, `/file`, `/text` | A picture or document: its details, the file, or its text for the reader |
| `DELETE /attachments/{id}` | Remove a picture or document |
| `POST /import` | Add files, as a form with `files` |
| `GET /revisions/{id}/text`, `/file` | The text or the original file |
| `POST /revisions/{id}/export` | Zip of one file with chosen pictures and documents |
| `POST /revisions/{id}/edit` | Save text as a new revision: `text`, `notes`, `major` for a major community number, and `seen` with the IDs of other edits that the person was told of |
| `POST /revisions/{id}/restore`, `/resolve` | Go back to a revision, or settle a conflict |
| `DELETE /revisions/{id}` | Delete a revision |
| `POST /trust` | Say where files come from: `revisionIds` or `deviceIds`, `state`, `note` |
| `POST /revisions/{id}/compatibility` | Add what a file fits: `bus`, `firmware`. Null leaves one alone, and an empty text clears it. |
| `GET /signers`, `POST`, `DELETE /signers/{fingerprint}` | Trusted signers of packages, administrators only |
| `GET /compare` | Compare `left` with `right` |
| `POST /export` | Zip of devices. `revisionIds` names exactly the files to take of a device. A device without any there gives its current files. |
| `POST /export/basket` | What the basket shows of these `deviceIds`. Leaves out what is gone. The basket itself is in the browser, or in the settings of the app. |
| `POST /export/supporting` | Number and size of the pictures and documents of devices |
| `GET`, `POST /projects` | List or make projects |
| `POST /projects/import` | Read a project package |
| `POST /projects/from-plc/read` | List the devices of a PLC project with their files. Stores nothing. |
| `POST /projects/from-plc` | Make a project from the files chosen from that list |
| `GET`, `PATCH`, `DELETE /projects/{id}` | One project |
| `POST /projects/{id}/add`, `/files`, `/remove`, `/update` | Change its files |
| `POST /projects/{id}/copy`, `/export` | Copy it, or get its package |
| `POST /projects/{id}/items/{item}/choose`, `/note`, `/firmware` | Settle a choice, set a note, or set the installed firmware |
| `GET /projects/{id}/items/{item}/file` | One file of a project |
| `GET`, `POST /projects/{id}/versions` | List the versions, or save one with `major` and `comment` |
| `GET`, `DELETE /projects/{id}/versions/{version}` | One version. Only administrators delete it. |
| `POST /projects/{id}/versions/{version}/restore`, `/export` | Go back to a version, or get its package |
| `POST /projects/{id}/deletion-request` | Ask for a shared project to be deleted |
| `GET /deletion-requests`, `DELETE /deletion-requests/{id}` | Open requests for administrators, your own for others. Take one back or mark it as read. |
| `POST /deletion-requests/{id}/decide` | Delete the project or refuse, administrators only |
| `GET /link`, `POST /link/templates`, `/link/build` | PROFIBUS link builder |
| `GET /snapshots` | How the nightly snapshots are going, administrators only |
| `GET /updates`, `POST /updates/check`, `/updates/start` | Versions and updates of the server, administrators only |
| `GET /apps`, `/apps/{name}` | The apps that match the server |
| `POST /sync/missing`, `/sync/push` | Sync: which contents are missing, and send changes |
| `GET /sync/changes?cursor=` | Sync: changes after a number |
| `GET`, `PUT /blobs/{sha256}` | File contents |

A script can use the API with a token:

```
curl -s http://server:18080/api/auth/token -H "Content-Type: application/json" \
  -d '{"userName":"pat","password":"...","computerName":"script"}'
curl -s "http://server:18080/api/devices?text=drive" -H "Authorization: Bearer <token>"
```

# Updates

| Part | Work |
|:-----------------------------|:------------------------------------------------------------|
| `Updates.cs` in the server | Looks for releases, downloads them, offers the apps, and writes a request. |
| `DeviceRepo.Updater` | Checks the image, makes the backup, replaces the container and goes back if needed. |
| `UpdateFiles.cs` in the core | The files that the two exchange. There is no network between them. |
| `UpdateNotice.cs` in the app | Tells about a newer app and downloads it. |

Rules to keep:

- **The helper trusts nothing from the server**, because whoever controls the helper controls the computer. `ServerImage` copies one image under names of its own, since an image file could replace other images. `ContainerCopy` takes the settings from the old container, and refuses one that runs as root.
- **The button never replaces the helper.** If it did, a server that was broken into could put its own program there. Raise `UpdateFiles.Protocol` when a release needs a newer helper or a change in `docker-compose.yml`. Servers then ask for an update by hand.
- **Every step can be broken off.** The helper writes `update-in-progress.json` before each step and puts things right at its next start. `UpdaterTests` breaks off at every call to Docker.
- **Ready means healthy.** The server renews a file in `/tmp` while it listens and can read its library, and `HEALTHCHECK` in the `Dockerfile` looks at its age. This does not depend on ports or certificates.

`packaging/test-update.sh` tries all of it with real containers and a made-up GitHub, and needs Docker.

# Snapshots

`Snapshots.cs` in the core makes, removes and restores the nightly snapshots. `SnapshotCommands.cs` in the server runs it as `snapshots`, `snapshot`, `restore` and `delete-old-library`. They run in a container of their own with the image of the server.

```
device-file-repository.json    Marks the folder and names its library
files/                         Contents of all snapshots, named by their SHA-256
2026-12-30_020000/             One snapshot, UTC
  library.db  accounts.db      Without runs and sign-ins
  files.txt                    The contents that it needs
  snapshot.json                Version, numbers and checksums, written last
```

To try it, start the server and then run this with the same `DATA_DIR`:

```
dotnet run --project src/DeviceRepo.Server -- snapshot
```

Rules to keep:

- **Databases first, contents after them.** The other way round, the newest contents are missing. `VACUUM INTO` gives a whole copy while the server writes. If the daily cleaning removed something in between, the snapshot starts again.
- **Exchange whole folders in a restore.** If only `library.db` is replaced, SQLite puts what is in an old `library.db-wal` into it, and the restore is undone without an error.
- **Never open the live library with `Repository` here**, because that could upgrade it while an older server runs.
- **Remove nothing when in doubt.** If the list of one snapshot cannot be read, no contents are deleted.
- **A failed snapshot is tried again in a new start of the container.** A disk that is connected on the host later is not visible in a container that already runs.
- The server holds `server.lock` while it runs, and a restore needs it. The state for the web page is in `snapshots.json` in the data folder.

`packaging/test-snapshots.sh` tries the steps of the server guide for a second disk, an NFS share and an SMB share with real containers. It needs Docker and root, and is for a computer that is only used for tests, such as the one of the workflow.

# File formats

`DeviceFileParser` decides what a file is, first by its content and then by its extension, and calls the reader for that format.

| Format | Reader |
|:-----------------------------------------|:-------------------------|
| PROFIBUS GSD | `GsdFormat` |
| EtherNet/IP and CANopen EDS, DCF | `EdsFormat` |
| GSDML, ESI, IODD, XDD, CSP+ | `XmlFormats` |
| HART and PA EDD | `EddFormat` |
| Zip packages, such as GSDX and FDI | `DeviceFileParser` |

A reader returns a `ParsedFile`. It must not fail on a bad file: it returns what it could read and calls `AddWarning`. `TextCodec` finds the character set, which matters because GSD files are often in a Windows code page. Always go through it, so that an edited file keeps its character set and line ends.

To add a format:

1. Add a code and a description to `FormatCodes`.
2. Write the reader and call it from `DeviceFileParser`.
3. Add the extension to `IsKnownDeviceFile`, so that folder and zip imports pick it up.
4. Add a made-up sample to `Samples.cs` and a test to `FormatTests.cs`. Do not commit files from vendors.

CSP+, FDI and DTM were developed without real sample files. CSP+ in particular is read by looking for common names, so check it when you get a real one.

## Signatures

`PackageSignature` checks GSDX and FDI packages by the Open Packaging Conventions (ISO/IEC 29500-2). It needs no network. It returns `Whole` only if every file in the package is covered, `Partial` if one is not or the method is not supported, and `Broken` if a checksum or the signature does not match. A signature by a registration authority (`ProofOfApproval`) is `Partial`, because it does not say who made the package.

Trust is given to one certificate, by its SHA-256 fingerprint in `trusted_signers` in `meta`, and not to its issuer, which gives certificates to many companies. Whether a certificate was withdrawn or has run out is not checked. The tests make their own signed packages in `SignedPackages.cs`. The check has also read signed Office files, which use the same standard, but no GSDX or FDI package of a vendor yet.

To add a state, change `TrustStates` in the core, `states` in `trust.js`, and the icon, the colour and the tip in `Ui.cs`.

# PLC projects

`PlcProjectReader` finds the devices in a PLC project, and `Repository.Plc.cs` matches them with the library. None of these formats has a public description, except L5X. They were worked out from one real file of each kind, so expect differences in other versions.

| File | Where the devices are |
|:-----------------------|:------------------------------------------------------------|
| Logix `.L5X` | XML, `Controller/Modules/Module`. Product type 0 is a generic module. |
| TIA Portal `.zap` | A zip. Device files are in `AdditionalFiles/GSD`. The names of the devices come from a text search in the packed parts of `System/PEData.plf`, which can hold names from earlier saves. |
| SIMATIC Manager `.zip` | dBASE table `hOmSave7/s7hslntx/HOBJECT1.DBF`. `CEXTTYPE` is the GSD file name, sometimes with another ending than the file has. |
| Mitsubishi `.dp2` | Access database (Jet 4), tables `prj_SlaveParam` and `gsd_Station`. `JetDatabase` reads it, because the Access driver is not on every computer. |
| Omron `.cpr` | XML with the objects of the configurator as hexadecimal text. They are searched and never loaded, as loading could run code. Data after the root element is from earlier saves. |

A match is certain when one file has the name from the project, or the same ident number and model. For EDS files it takes the vendor, product type, product code and revision. Anything else is left to the user. `PlcSamples.cs` in the tests makes a small file of each kind.

# PROFIBUS link builder

`LinkBuilder` does the work of Siemens' `GSDTool.jar`. It was written from the tool's help text and its output. Siemens' program and templates are not in the repository and must not be added to it.

The builder puts the modules of each device file behind the template and numbers them on. The result was compared with the original for all kinds of link. It differs on purpose in these points:

- An `Info_Text` that belongs to the device is not attached to its last module.
- Indented `Module` lines, a semicolon inside quotes and UTF-8 umlauts are handled.
- An ident number that is not valid is reported.
- `RecogniseCurrentC1Keyword` can turn on the keyword that the original ignores.

# Test

```
dotnet test
```

The app tests need no screen. On Linux they need the package `libfontconfig1`. These variables help when you change views:

| Variable | Meaning |
|:-------------------------|:------------------------------------------------------------|
| `DEVICEREPO_SHOTS` | Folder for pictures of every view, in dark and light and several sizes. |
| `DEVICEREPO_LIBRARY` | Folder with device files to show in place of the made-up ones. |
| `DEVICEREPO_PDF` | A PDF file to show in the reader in place of the made-up one. |
| `DEVICEREPO_LINKTOOL` | Path of `gsd-tool.zip`, to show the link page with all templates. |

The app tests fail when a button lies outside the window, so run them after a change to a view.

# Build the installers

`packaging/build.sh` runs on Linux, or in WSL on Windows, and needs the .NET 10 SDK, `zip`, `makensis` (package `nsis`) and `dpkg-deb`. It writes to `dist/`:

| File | For |
|:----------------------------------------------|:---------------------------------------|
| `...-windows-x64-setup.exe` | Windows, installs for one user |
| `...-windows-x64-portable.zip` | Windows, without installing |
| `openfieldhub_..._amd64.deb` | Debian and Ubuntu |
| `openfieldhub-readers_..._amd64.deb` | The built-in readers for Debian and Ubuntu |
| `...-linux-x64.tar.gz` | Other Linux systems |

The Windows setup takes `/S` to install without questions, and `/READERS=0` or `/READERS=1` with it. It remembers the choice for the next update. `Modify.exe` in the installation folder is a second, small installer that only adds or removes the readers. Windows starts it from **Installed apps**.

The .NET runtime is included in each. The Windows setup is not signed. To avoid the SmartScreen warning, sign `OpenFieldHub.exe` and the setup with a code signing certificate.

# Release

1. Raise `Version` in `Directory.Build.props`. In `CHANGELOG.md`, turn **Not released yet** into the section of that version, with the date, and start a new empty one. A check compares the two.
2. Open a pull request. The **Build** workflow runs the tests on Windows and Linux, starts the Docker image, and installs, modifies and removes the Windows setup.
3. Merge it and push a tag such as `v2.3.0`. The workflow then makes a **draft** release with the server image, the installers and `release.json`, which lists them with their checksums.
4. Sign the draft: download its `release.json`, run `packaging/sign-release.sh release.json <private key>`, and add `release.json.sig` to the draft.
5. Look at the draft under **Releases** on GitHub, and choose **Publish release**. From then on every server finds it, so this is the moment of the release.

## The key for releases

Make the key once, before the first release: `packaging/make-release-key.sh <file outside the repository>`. It asks for a password, writes the private key to that file and adds the public key to `src/DeviceRepo.Core/Updates/release-key.pem`. Commit that change. Keep a copy of the private key in a safe place, and never on GitHub.

From the version that contains a key, the server, the update helper and the apps refuse every release that is not signed with it. While `release-key.pem` is empty, nothing is checked and step 4 can be left out. Without the private key you cannot release for the installed servers any more, and they have to be updated by hand once.

To change the key, run the script again with another file. The program then accepts both. Sign the release that brings the new key with the old one, and remove the old public key afterwards.

The installers are not signed for Windows, which needs a certificate that is bought every year. Windows therefore warns when one is started.

Everyone who can see the repository can see its releases. Mark a release as a pre-release to keep servers from offering it.

# Documentation

The guides are the Markdown files in `docs`. After a change, run `docs/build-word.sh` to make the Word files again. It needs `pandoc` and Python with `python-docx`. Do not edit the Word files by hand.

`CHANGELOG.md` is the change register. `CONTRIBUTING.md` says when it needs an entry, and `packaging/check-register.sh origin/main HEAD` runs the same check as the pull request.
