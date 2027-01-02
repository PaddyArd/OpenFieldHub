# Change register

What changed for the people who use, run or develop OpenFieldHub. The newest version is first.

Version numbers have three parts. The first rises when the program is rebuilt or old data needs to be taken over by hand, the second for new functions, and the third for corrections. [Contributing](CONTRIBUTING.md#change-register) says how to add an entry.

## Not released yet

## 3.2.0, 2 January 2027

### Before you update

- **There is no way back without a copy.** The library is changed at the first start, on the server and in each app, and version 3.1 and earlier cannot open it after that. Back up the server first. The Update button makes a backup by itself. Each library also keeps its database from before as `library-before-upgrade.db`, but not what you add later.
- **Exports and the mirror can hold other files than before.** Where a device has an edited file, they now take the vendor's latest version and not the edited one. If you need the edited file in an engineering tool, tick it when you export. Projects keep the files they have.
- Update the server before the apps, and then all apps soon after. Apps of version 3.0 and 3.1 keep syncing, but still show the last edit as the current file and do not know the community versions.
- Servers of version 2.x are updated by hand, as for 3.0.0. The server guide has the steps under *Update by hand*.
- The Windows setup is not signed for Windows, so SmartScreen warns when you start it. Choose **More info**, then **Run anyway**.

### Added

- **Edited files have a version number of their own.** It stands beside the vendor's and says which version of the vendor's file was edited, for example "Community v1.0 from V2.3". The next edits are v1.1, v1.2 and so on. Choose **Major change** when you save to go to v2.0. Edits of another version of the vendor's file, newer or older, start at v1.0 again. Files that were edited before get their numbers with the update. `contents.csv` in an export has the new columns **Community version** and **Edited from** at the end.
- **Choose the version when you export a device or add it to a project.** A list with tick boxes shows every vendor version with its community variants, and you can take several. The latest version of the vendor is ticked at first. An export with several versions of a file puts them in folders named after the version, under `other versions`.
- **Export basket.** Choose **Add to basket** while you look around in the Library, for whole devices or single versions, and export everything together under **Basket** in the menu. It is on the web page, also for visitors, and in the app. On a phone, **Compare** moved to **More** to make room for it.
- **Demo server.** With `SERVER_MODE=demo`, anyone can try the web page without an account, with devices that are made up. Two of them show several vendor versions with community versions underneath. Each visitor changes a copy of their own, which nobody else sees and which is deleted after two hours. A copy can only grow so far, and a server that runs low on memory stays open for looking around. A demo takes no uploads. `docker-compose.demo.yml` runs one beside your real server, and the server guide has the steps under *Run a demo*.

### Changed

- **The current file is the vendor's latest version.** An edited file used to take its place, and now stands below it as a community variant. The highest version counts and not the one that was added last, so an old file that you add later changes nothing. Exports and the mirror therefore have the vendor's file where they had an edited one before. Projects keep the files they have, and **Update all** in a project leaves community variants alone. They only change with **Update** beside the file itself. Apps of earlier versions go on with the old rule, so update them too.
- **The page of a device is grouped by the vendor's version**, with the community variants below each. Edits of different versions are no conflict any more. Two edits of the same version, made without knowing of each other, still are.
- **Restore** is only for edited files. It makes an earlier edit the latest community variant of its version.
- **Edited here** in the filter finds every device that has an edited file, not only those where it is the current one.
- A copy from a catalogue has the latest community variant too, beside the vendor's file.
- The program's repository is now `TheLooneyLab/OpenFieldHub` on GitHub. Servers of version 3.0 and later find new versions there without a change, because GitHub leads them on from the old address.

### Fixed

- **After an update, browsers load the new web page at once.** A service in front of the server, such as Cloudflare, can tell browsers to keep the old one for hours. After the update to 3.1.0, the page for signing up could then lack the field "Who are you?" and refuse every account. Ctrl+F5 helps until the server has this version.
- If the server does not answer when someone chooses their name, the page says so and no longer shows a form that cannot work.

## 3.1.0, 30 December 2026

### Before you update

- Update the server before the apps. Nothing new is turned on by the update, and apps of version 3.0 keep syncing.
- Change `SERVER_MODE` to `private-catalogue` or `SIGN_UP` to `approval` only after the update. Version 3.0.0 does not start with them.
- Servers of version 2.x are updated by hand, as for 3.0.0. The server guide has the steps under *Update by hand*.
- The Windows setup is not signed for Windows, so SmartScreen warns when you start it. Choose **More info**, then **Run anyway**.

### Added

- **Catalogues as a source.** A workspace and the app can search a catalogue on another server and copy device files from it, with pictures and manuals. The new entry **Catalogues** in the menu does this. In a workspace, an administrator chooses the catalogues.
- A copied file keeps a note of its address and checksum. A file that is Internal Verified in the catalogue is Unverified after it was copied, with a note.
- `CATALOGUE_NETWORKS` allows a workspace to reach a catalogue in your own network. Without it, the server only connects to addresses on the internet. After an update with the Update button, fetch the new `docker-compose.yml` before you use it.
- **You can approve people who sign up.** With `SIGN_UP=approval`, a new account waits under **Users** until an administrator approves or declines it. Until then nobody can sign in with it. People say who they are when they sign up, and those who used an email address get a mail when they are approved.
- **Private catalogue.** With `SERVER_MODE=private-catalogue`, only people with an account can look at a catalogue, download from it and send files to it. Set it to `catalogue` to open it to everyone later. The accounts stay as they are. A workspace that becomes a private catalogue keeps its projects unseen, and the apps do not sync with it. Both come back when it is a workspace again.
- `PRIVACY_URL` puts a link to your privacy notice on the pages for signing up and signing in. After an update with the Update button, fetch the new `docker-compose.yml` before you use it.

### Changed

- Email addresses of people who never finished signing up, sign-ins that have run out and old addresses of sign-ins are now deleted within about an hour. Before, they stayed until someone else signed up or in.
- Nightly snapshots no longer hold sign-ups that are not finished or not approved.
- **Links have their own section on the page of a device**, for the vendor's page, manuals on the web and downloads. Links that were under **Manuals and documents** are now there, and nothing has to be moved by hand.
- The filter **Has a manual** is now called **Has a manual or link**, because it always counted both.
- **The library list shows every source of a device.** If the current files of a device come from different sources, each source has its own tag, in the web page and in the app. Before, only the least trusted one was there.

## 3.0.0, 30 December 2026

### Before you update

- **Servers of version 2.x are updated by hand this time**, because the program moved to another repository. The server guide has the steps under *Update by hand*. Back up first: version 2.x cannot open the library afterwards.
- The Windows setup is not signed for Windows, so SmartScreen warns when you start it. Choose **More info**, then **Run anyway**.
- **The Device File Repository is now called OpenFieldHub.** Install the new version over the old one. The library, the sign-in, the users, the backups and the certificate stay as they are. On Windows, a pin on the taskbar has to be made again.
- On Debian and Ubuntu the packages are now called `openfieldhub` and `openfieldhub-readers`. They replace the old ones, and the old command goes on working. If you use the readers, install both packages in the same step.
- Update the server before the apps. An app of this version does not sync with an older server. Apps of version 2.3 to 2.5 keep syncing with the new server, but do not show where files come from.
- Nothing is taken for granted about the files that you already have: they start as **Unverified**, and edited ones as **Community Draft**. The first start checks the signatures of GSDX and FDI packages that are in the library.
- **The server now looks for new versions without a GitHub token**, and downloads the apps from GitHub to offer them. If it should not connect to GitHub, set `UPDATE_CHECK=off` in `.env`. The token of version 2.5 and before is no longer needed: remove `UPDATE_TOKEN` from `.env` and delete the token on GitHub.

### Added

- **A new look** for the web page and the app, in the colours of the new logo, in dark and light. Each file format has a tag with a sign of its network, so you can tell formats apart without the colour.
- **Everything fits the screen**, from a phone or a small window up to a 4K monitor. The menu gets narrow by itself, tables drop or join columns, and very wide windows get larger text. The app also follows the display scale of Windows.
- **Firmware check in projects.** Enter the firmware that is in a device, and the project shows whether the file is meant for it: it fits, it does not fit, or nobody can tell. Only a range such as V2.1 to V3.4 can rule a firmware out, which you enter with **Fits** on the page of the device. The versions and the exported packages of a project hold the installed firmware too.
- **Two kinds of server.** `SERVER_MODE=catalogue` in `.env` makes a server a catalogue: everyone who can reach it can search, view, compare and download without signing in, only administrators change anything, and there are no projects. Without the setting a server is a workspace, as before. The server guide describes it under *Workspace or catalogue*.
- A workspace that becomes a catalogue keeps its projects, their versions and deleted projects unseen, and has all of them again when it is changed back.
- **Limits for a catalogue that is open to the internet.** One address can only make so many requests, zips and comparisons a minute, one download has a largest size, and only a few passwords are checked at once. Signing in to a catalogue needs HTTPS. The server guide describes it under *Open a catalogue to the internet*.
- The server can be under a path of a domain, such as `example.com/repo`, if a reverse proxy takes the path away. The server guide has the lines for Caddy.
- `TRUSTED_PROXY` names the reverse proxies in front of the server, so that limits and the log use the address of the person and not the one of the proxy.
- **People can make their own accounts**, if you turn it on: with an email address that they confirm, or with Google, Microsoft or GitHub. It is off by default. The server guide describes it under *Let people sign up*.
- People who signed up with an email address can choose a new password themselves when they forget it.
- **People can send device files and suggestions to a catalogue.** An administrator approves or declines them on the new page **Submissions**. Until then nobody else sees them. The server guide describes it under *Files that people send*.
- **Ratings in a catalogue.** Everyone with an account can give a file 1 to 5 stars. Everyone sees the average and the number of ratings. A rating does not change where a file comes from.
- **Source of every device file**, as a tag with an icon and a name: **Internal Verified**, **Vendor Signed**, **Vendor, Unsigned**, **Community Draft**, **Unverified** and **Signature Broken**. It counts for one exact file, so an edited file never takes over the state of the one before. The user guide explains them under *Where a file comes from*.
- Everyone who signs in can say where a file comes from, for one file or for all ticked devices. **Only administrators** can set, change or remove Internal Verified, on the web page and in the app.
- **Releases are signed.** The program now contains the public key of its publisher, so servers and apps from this version on refuse an update that is not signed with it.
- **Signatures of GSDX and FDI packages are checked.** An administrator confirms a signer once. From then on, unchanged packages of that signer are Vendor Signed. A package that was changed after signing is Signature Broken, and nobody can overrule that.
- **What a file fits**, apart from its source: the bus revision and the firmware. What the file says itself is shown, and you can add the rest. That is marked as typed in.
- A filter for the source, and a warning in projects that use files nobody has confirmed. The lists in downloaded zips have the source, the signature, the bus revision and the firmware.
- The audit trail records who said where a file comes from or what it fits, and which signers are trusted.
- A licence. The program is under the Apache License 2.0, and its files name TheLooneyLab as the maker.
- The apps and the server image contain the licence texts of the parts made by others, in the folder `licences`.

### Changed

- **Browse** in the menu is now called **Library**.
- New installs of the app keep the library in a folder called `OpenFieldHub`. An existing folder stays in use under its old name.
- The server sends files from the disk instead of reading them into memory first, so that many large downloads at once do not use up its memory.
- The tag **Vendor file** is gone, because nobody had checked that. An older release of a file is now marked **Older release**.
- New versions come from the public repository `PaddyArd/OpenFieldHub`. Servers that still have the old address in their settings find it as well.

### Fixed

- Wrong passwords from one IPv6 network count together. Before, someone with IPv6 could change the address after every few tries.
- A GSDX file was described as signed without a check. It is now called a GSDX container.
- The IO-Link revision is read from IODD files that are added from now on.
- Visitors no longer see an **Edit** button on the page of a file, which led nowhere.
- When the server looked for a new version twice within moments, it could for an instant offer the apps with an incomplete signature, and an app would have refused the update.
- The server follows a redirect from GitHub without losing its token, so it goes on finding new versions if the repository is ever renamed or moved to another owner. It now keeps the token within GitHub's API, and sends it to no other address.

## 2.5.0, 29 December 2026

### Before you update

- Update the server before the apps, as always. An app of this version does not sync with an older server. Apps of version 2.3 and 2.4 keep syncing with the new server, but do not show the new project fields and the versions of projects.
- If you still have a version 1 library to take over, do that with version 2.4 first. Later versions cannot read it.

### Added

- The audit trail records new device files and new public projects. Files that were added together, such as an import of several files or a zip, have one entry that opens to a list. A project that brings new files into the library has an entry of its own beside it.
- **Nightly snapshots** of the server's library, made while people keep working. Files are stored once for all snapshots, so they take little space. They are off until you set a folder on another disk. The server guide describes it under *Nightly snapshots*.
- A command that restores a snapshot. It checks the snapshot first, keeps the library from before, and leaves the users as they are unless you ask for those of the snapshot.
- The server guide has the steps for snapshots on a second disk, an NFS share and an SMB share on Debian. Snapshots go on by themselves once a disk or share that was away is connected again.
- The page **Backups** for administrators, with a red dot in the menu when snapshots fail or files are damaged.
- Projects have fields for the **Site**, the **Process / plant area** and the **PLC name / ID**. A project made from a Logix L5X file gets the name of its controller. They can be searched, and are part of the project package. If an app that does not know them changes a project, they stay as they are.
- **Versions of projects.** **Save version** keeps a project as it is, with a comment and the next minor or major number. Each version can be viewed, exported and restored. Nothing is saved as a version by itself.
- A limit for the versions that are kept. Administrators set it for shared projects under **Users**, 10 at first. Each user chooses it for their private projects, up to the number that the administrator allows. Older versions go to the recycle bin.
- Administrators can delete single versions. They go to the recycle bin and the audit trail.
- **Ask to delete** for shared projects. Administrators see a notice on the web page and in the app, and delete the project or refuse with an answer.

### Changed

- **Only administrators delete a project that is or was shared.** Everyone else asks for it, also the owner. Owners still delete private projects that were never shared.
- A deleted file that someone brings back by adding it again is in the entry for the added files, and no longer has one of its own.
- The server guide warns against copying the volume while the server runs. After restoring such a copy, the apps do not notice that they have missed something.
- **Customer or site** is now only **Customer**. What was written there stays in that field, so move the site to its own field where you want it.

### Fixed

- Notes with a very large number of `|` signs took seconds and gigabytes of memory to show.

### Removed

- The program of version 1.
- The import of a version 1 library. A server that still has `IMPORT_V1_DIR` in `docker-compose.yml` starts normally and ignores it. What was imported before stays in the library.

## 2.4.0, 29 December 2026

### Before you update

- **Deleted devices and revisions are now removed for good after 30 days.** Before, they were kept forever. For what is in the library as deleted now, the 30 days start with the update, and only administrators can restore it. To keep it longer, set another time under **Recycle bin** after the update.
- **Every user can now delete** device files, pictures and manuals, not only administrators. It goes to the recycle bin and is recorded.
- Update the server before the apps, as always. Apps of version 2.3 keep syncing, but do not have the recycle bin.

### Added

- Looking around without signing in: people can search, view, compare and download device files, pictures and manuals on the web page, but do not see projects, notes or the names of people. It is off until an administrator turns it on under **Users**.
- **Recycle bin** in the web page and the apps. Users restore what they deleted, administrators what anyone deleted. Administrators set how long that is possible, 30 days by default.
- **Audit trail** in the web page, for administrators. It records what was deleted, restored and removed for good, by whom and from where, and changes to users and settings.
- The notes of a device are written in Markdown, with headings, lists, tables and links. The editor in the web page and the app has a preview, and can take in the text of a `.md` file.
- A limit of 64 KB for the notes of a device. The server and the sync keep it too. Longer notes from before stay as they are until someone changes them.

### Changed

- A deletion made in an app counts for the person who is signed in there, whatever the app says.
- An app that is connected to a server for the first time cannot delete files there that it had deleted from its own library before.
- Notes are below the files of the device, where they have more room. Existing notes stay, but characters that mean something in Markdown, such as `#` or `*`, now format the text.
- If two people change the same notes in the web page, the second one is told, and no longer overwrites the first.
- If notes were changed in two places while offline and are too long to be joined, the ones that arrive later become a document of the device.

### Fixed

- Shortening or clearing notes while offline had no effect if something else about the device had changed on the server, or brought the old text back beside the new one.

## 2.3.0, 29 December 2026

### Before you update

- Update by hand one more time, as the server guide describes. The Update button and its settings only come with this version.
- To use the button, set `UPDATE_TOKEN` and `COMPOSE_PROFILES` in `.env`. Without them the server works as before.
- The server now also uses port 18443, for HTTPS. If that port is taken, set `HTTPS_PORT` in `.env`.
- The files behind deleted projects, pictures and manuals are removed from the server for good after 30 days. For what was deleted before this update, the 30 days start with the update. Deleted devices and revisions are kept. If you still need one, take a backup first.
- The server uses at most 2 GB of memory, and refuses uploads when less than 1 GB of disk space would be left. `MEMORY_LIMIT` and `MIN_FREE_MB` in `.env` change that.

### Added

- **Updates** in the web page, for administrators. It tells when a new version is out and installs it when an administrator chooses **Update**, never by itself. The server is backed up first, and the old version comes back with its library if the new one does not start.
- An optional update helper beside the server, which does that work. It is off until you turn it on, because it controls Docker.
- **Get the app** in the web page, with the installers that match the server.
- A notice in the apps when the server has a newer app, with a download. If the app is too old to sync, the notice stays, and the work done in the app is kept and sent after the update.
- Releases on GitHub with the server and the apps, made as a draft for each version tag.
- HTTPS on the server, with a certificate that it makes itself. HTTP stays on, so nothing has to change at once.
- A **Connection** page for administrators: load a certificate from a certificate authority, make a new self-signed one, and turn HTTP off.
- The apps connect to an `https` address. They show a certificate that the computer does not trust and ask once whether it is right. If it changes later, they stop syncing and send nothing until someone confirms the new one.
- The command `allow-http`, for an administrator who cannot get in over HTTPS.

- A log of sign-ins, refused sign-ins and changes to users.
- Signed releases. Once the program contains the key of its publisher, servers and apps refuse a release that is not signed with it.

### Changed

- A new server sends browsers from HTTP to HTTPS. Servers from before do not, until an administrator turns it on under **Connection**.
- An address without `http` or `https` means `https` in the apps. They ask before they connect without encryption.
- Installers are only downloaded over HTTPS. The apps also take them over HTTP if the release is signed.
- Only administrators can bring back a deleted device or revision by adding its file again.
- Everyone signs in again after 30 days in a browser and after a year in an app, also if it is used every day.
- Adding a user with the name of a removed one asks whether it is the same person before the old projects open to them.
- The apps open only web addresses, and tell Windows that opened files come from elsewhere.
- Docker checks that the server can read its library, not only that its port is open.
- The server's container runs without any special rights of the system.

### Fixed

- A security problem with the rights of users. Managing users is now refused in every case to anyone who is not an administrator. It affects every version from 2.0, so look at **Users** after the update and check that you know every administrator.
- Large sign-ins, zip files that unpack to a lot, and very long file names no longer exhaust the server.
- Syncing follows the same rights as the web page, and one damaged record no longer stops the others.
- Files of a private project are only given to people who can open it.
- Wrong passwords of one person no longer keep out others at the same address who have signed in there before.
- Web links are written to exported shortcuts without anything that does not belong in them.
- Adding an older deleted revision again says that the newer one stays current.

## 2.2.0, 29 December 2026

### Added

- **From PLC file** under **Projects** makes a project from a PLC project. It lists the devices, ticks the device files that match, and says what is missing. It reads Logix L5X exports, TIA Portal archives, zipped SIMATIC Manager archives, and Mitsubishi and Omron PROFIBUS configurations. Device files inside a TIA Portal archive can join the library. The PLC file itself is not kept.
- A mirror in the apps, off by default: copies of the files that are kept offline, under their own names, in a folder that you choose for each file type, for manuals and for pictures.
- A project overview, a contributing guide, a list of third-party software and this change register.
- A check on pull requests that a change to the program has an entry here.

### Changed

- The README is rewritten.

## 2.1.0, 29 December 2026

### Before you update

- Update the server before the apps. A 2.1 app does not sync with a 2.0 server.
- Make a backup first. The database is upgraded at the first start, and version 2.0 cannot open it afterwards. A copy of the old database is kept as `library-before-upgrade.db`.

### Added

- Manuals and other documents on a device, as files or web links.
- Saving a device file offers its pictures and manuals with it, in one zip.
- Readers for PDF, Markdown and text in the web page and in the apps.
- The readers are optional in the apps: a component of the Windows setup, also under **Modify**, and a package of their own for Debian and Ubuntu. A setting chooses between them and the system's programs.
- A choice of what is kept offline: a device, a project, a selection, a search result, all device files or everything.
- Filters for devices with a manual and for devices kept offline.

### Changed

- On connecting, an app downloads the details of the library and no longer every file. Other files are fetched when they are opened. An updated app keeps what it already had.
- The apps no longer hold a full copy of the library unless they are set to keep everything. Do not count on them as a backup.
- In the API, `DELETE /pictures/{id}` is replaced by `DELETE /attachments/{id}`.

## 2.0.0, 29 December 2026

A complete rebuild in .NET 10. Used for testing and followed by 2.1.0 on the same day.

### Added

- Apps for Windows and Linux that work offline and sync with the server.
- Revisions with notes for every change. Languages and variants of a file sit under one device.
- Handling of conflicts: when two people change the same file, both versions are kept until someone chooses.
- Projects that keep the exact files of a job, with sharing on the server and export as a package.
- An editor, a comparison of any two files, and export of one device, a selection or a search result.
- More file types: XDD, EtherCAT ESI, IO-Link IODD, CC-Link CSP+ and PROFINET GSDX.
- Filters by vendor, device type, file type, network, language and state.
- The PROFIBUS link builder, which does the work of Siemens' `GSDTool.jar`.
- Pictures on a device.
- Dark and light colours in the web page and the apps.
- Blocking of users, a command that resets a forgotten administrator password, and a limit on wrong passwords.
- Server, user and developer guides in Markdown and Word.

### Changed

- The default port is 18080. It was 8080, which Windows often reserves.
- The library is kept in a Docker volume. It was the folder `data`.
- `SECRET_KEY` and `SESSION_COOKIE_SECURE` are no longer used.

### Taken over from version 1

- `IMPORT_V1_DIR` copies the files, notes and history of version 1 once. Users have to be added again.
- The program of version 1 is in `legacy/v1`.

## 1.0.0, 28 December 2026

First release, a web application in Python with Flask.

### Added

- Upload, search and download of GSD, GSDML, EDS, EDD, FDI and DTM files, with details read from the file where possible.
- Marking of modified files, with a link to the original and notes.
- A viewer for text files.
- Sign-in, with an administrator who adds users and deletes files.
- Docker packaging.
