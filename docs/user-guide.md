---
title: User guide
subtitle: OpenFieldHub 3.1
---

OpenFieldHub keeps the description files of industrial devices, such as GSD, GSDML and EDS, with their versions, manuals, pictures and notes. There are two ways to use it:

- **The web page** works on the server's library. Open the server's address in a browser and sign in. If your administrator allows it, you can also **Look around without signing in**: search, read, compare and download, but without projects and notes.
- **The app** for Windows and Linux always has the details of the whole library, and you choose which files it keeps on your computer. It works without a network and syncs with the server when there is one.

Both have the same functions and nearly the same pages. Where they differ, this guide says so.

# Install the app

**Windows:** run the file that ends in `setup.exe`. It installs for your own account and needs no administrator. The installer is not signed, so Windows shows a SmartScreen warning: choose **More info**, then **Run anyway**. To run the app without installing it, unpack the portable zip and start `OpenFieldHub.exe`.

The setup asks whether to install the **Built-in readers** for PDF, Markdown and text. Without them, manuals open in the programs that Windows uses. To change this later, open **Installed apps** in the Windows settings and choose **Modify** beside OpenFieldHub.

**Debian and Ubuntu:** run this in the folder with the file.

```
sudo apt install ./openfieldhub_3.1.0_amd64.deb
```

The built-in readers are a package of their own. Install it too if you want to read manuals in the app, and remove it with `sudo apt remove openfieldhub-readers`.

```
sudo apt install ./openfieldhub-readers_3.1.0_amd64.deb
```

**Other Linux systems:** unpack the `.tar.gz` and start `OpenFieldHub`. The readers are in the folder `readers`, here and in the portable zip. Delete that folder to do without them.

## Update the app

When the server has a newer app, a notice appears at the top of the window after connecting. **Download** saves the right file for your computer in your downloads folder. Close the app and install the file over the old version. You need nothing from GitHub.

- If the update is optional, you can choose **Later**, which asks again at the next start, or **Skip this version**.
- If your app is too old to sync with the server, the notice stays. You can go on working, and your changes are sent after the update.
- If the notice says that the server has no installer, ask your administrator.

You can also install the newer version yourself over the old one, for example from **Get the app** on the web page. After an update from 2.0 the app syncs only when the server has 2.1 or later. Until then it keeps your changes. Uninstalling removes the app and keeps your library.

# Connect the app to the server

The app works on its own from the start. To share a library, connect it:

1. Open **Settings**.
2. Enter the server's address, for example `https://server:18443`, your user name and your password.
3. Choose which files the app keeps on your computer. **Only what I choose** suits most people, and you can change it later.
4. Choose **Connect and sync**.
5. If the app asks **Is this your server?**, compare the fingerprint with the one from your administrator, and choose **Trust this certificate** only if they are the same. The app asks once.

What is already in the app is sent to the server, and the details of the server's library are copied to your computer: vendors, models, revisions, notes and the names of manuals. The files themselves stay on the server until you open them or keep them offline.

![Settings before connecting](images/app-settings.png)

From then on the app syncs by itself a few seconds after a change and every five minutes. The bar at the bottom shows the state, and **Sync now** syncs at once. Without a network the bar says **Working offline**. Keep working: your changes are sent when the server can be reached again.

If the bar says **Not syncing** because the certificate has changed, nothing was sent. Ask the administrator whether it was replaced, then choose **Check certificate**. If it was not replaced, do not confirm it: another computer may be posing as the server.

To move from an `http` to an `https` address, choose **Disconnect** and connect again with the new address. Your library stays.

An address without `http` or `https` in front means `https`. Over `http` the app asks first, because your password and the files cross the network without encryption, and **Settings** keeps a warning.

**Disconnect** under Settings stops the sync. The details and the files that are on your computer stay there.

# Choose what is kept offline

Without the server you can open only the files that are on your computer. Everything else is marked **On the server**. The app fetches such a file when you open it.

To have files with you on site, choose **Keep offline** on a device or a project, for the devices you ticked, or for a whole search result. Then choose whether the pictures and the manuals come too. The app keeps those files up to date with every sync. Filter on **Kept offline** to see what you chose.

![Choosing what to keep offline](images/app-offline.png)

To take the choice back, choose **Kept offline** and then **Leave on the server, and fetch when opened**.

**Keep offline** under **Settings** sets the rule for the whole library:

| Setting | What is on your computer |
|:-----------------------|:-------------------------------------------------------|
| Only what I choose | What you marked, and what you added yourself. This is the default. |
| All device files | Every device file. Pictures and manuals stay on the server, except those you chose before. |
| Everything | Every device file, picture and manual. |

Settings also shows how much space the library uses. **Remove them** deletes files that were only fetched to look at. Changes that have not reached the server are never deleted.

If you used version 2.0, everything that was on your computer stays there and is kept up to date. Only devices that arrive later follow the new rule.

# Mirror offline files to folders

The app stores its files under coded names, so other programs cannot use them directly. The mirror puts copies with their real names in folders of your choice. It is off until you turn it on, and the library itself stays as it is.

1. Open **Settings** and find **Mirror to folders**.
2. Tick **Copy the files that are kept offline to folders of my choice**.
3. Choose a folder for each file type that you want copied, for **Manuals and documents** and for **Pictures**. Several types can share a folder. A type without a folder is not copied.
4. Choose whether device files and pictures go all in one folder or in a folder for each vendor and device. Manuals always get a folder for each device.

The mirror holds the [current file](#which-file-is-the-current-one) of each variant and language that is kept offline. It is updated a few seconds after a change and after each sync, or with **Update now**. Older versions and community variants are not copied, nor are files that belong only to a project. Use **Export** for those. If different files have the same name, the second goes into a folder named `2`, and so on.

| What happens | What the mirror does |
|:-----------------------------------|:------------------------------------------------------|
| A newer vendor version comes into the library | Its copy is replaced. |
| A device is deleted or no longer kept offline | Its copies are removed. |
| You change a copy | It is left as it is, even if the library has a newer revision, and **Settings** lists it. Move or rename it to get the library's version. |
| You delete a copy | It is written again. |
| Another file with the same name is already there | That file is left as it is, and **Settings** lists it. |
| The folder cannot be reached | Nothing is changed there until it is back. |
| You turn the mirror off, or choose another folder | The copies in the old folder stay and are no longer updated. |

Changes that you make in these folders do not reach the library. To save one there, use **Add revision** on the device. Give each computer folders of its own, because two mirrors in one folder do not know of each other.

# Find a device

![The library with a device selected](images/app-browse.png)

- **Search** looks in vendor, model, ident number, order number and file name.
- The **tabs** show one file type at a time.
- **Filters** narrow the list by file type, vendor, device type, network, language, source and state. The numbers show how many devices are left. Click a chosen filter above the list to remove it.
- Click a column heading to sort.
- Click a device to see its details beside the list. Double-click it in the app, or click its name on the web page, to open it.

# Add files

1. Open **Add files**.
2. Drop files or zip files on the page, or choose them. The app also takes whole folders. For the web page, zip a folder first.
3. Fill in revision notes if they apply to all the files, for example where the files came from.
4. Choose **Add to library**.

Vendor, model, ident number, network and more are read from each file. The result tells you what happened to each one:

| Result | Meaning |
|:----------------|:----------------------------------------------------------------|
| New device | The device was not in the library yet. |
| New version | Another language or variant of a device that is there. |
| New revision | A newer or older release of a file that is there. |
| Already there | Exactly this file is in the library. Nothing changed. |
| Picture | The picture was attached to the device whose file names it. |
| Document | The document was attached to the device that came with it. This needs exactly one device in the zip, or among the files you chose. |
| Skipped | It is not clear which device this picture or document belongs to. Add it on the device's page. |
| Failed | The file could not be stored. The reason is beside it. |

These file types are recognised: PROFIBUS GSD in all languages, PROFINET GSDML and GSDX, EtherNet/IP and CANopen EDS, CANopen and POWERLINK XDD, EtherCAT ESI, IO-Link IODD, CC-Link CSP+, HART and PROFIBUS PA EDD, compiled DD, FDI packages and DTM. Some of them, such as compiled DD and DTM, cannot be read. They are stored, and you enter the details yourself.

## Copy from a catalogue

A catalogue is a server that shares device files with everyone. The app can search one and copy files from it. This has nothing to do with the server that the app syncs with, and you need no account.

1. Open **Catalogues** in the menu, choose **Add a catalogue** and enter its address, such as `https://example.com/repo`.
2. Search for a vendor, a model, an ident number or a file name.
3. Choose **Copy** beside the device. Pictures and manuals come along if you leave the tick.

The files are then in your library like any others, and go to your server with the next sync. The notes of each file say where it was copied from. A file that is Internal Verified in the catalogue is Unverified here until someone has checked it. Choose **Copy again** later to get a newer file.

On the web page of a workspace, **Catalogues** does the same with the catalogues that an administrator has chosen.

# Work with a device

![A device with its files, pictures and details](images/web-device.png)

A device has one section for each variant and language. The languages of a GSD file, such as `.gse` and `.gsg`, are together under the one device. Each section is grouped by the version of the vendor's file, with the latest version first. Below the vendor's own file are the files that were edited from it, as **Community variants**, also with the latest first.

## Which file is the current one

The vendor's own file of the latest version is marked **Current**. An export, the mirror and **Add to project** take this file unless you choose another one. An edited file never takes its place by itself.

- The latest version is the highest one, not the one that was added last: V2.10 is later than V2.9, and an old V1.2 that you add after V2.4 goes below it.
- GSDML files go by the date in the file, because the version there is that of the GSDML language.
- If the versions are the same, the date in the file decides, and then the time it was added. A file that states no version comes after all that do.
- If the vendor's file is not in the library and there are only edited ones, the latest edit is the current file.

## Choose a version

Beside every file, the vendor's or a community variant, are **Save as** or **Download**, and **Add to project**. The buttons **Add to project** and **Export** at the top of the page show the versions as a list with tick boxes: the vendor's versions, with the community variants below each. The current file is ticked at first. Tick one or several others, or tick a version to take everything below it. A box with a line or square in it means that only some of the files below it are ticked.

## What you can do with a file

| To do this | Choose |
|:---------------------------------------|:---------------------------------------------|
| Read a file | **View**. In the app, Ctrl+F searches in it. |
| Change a file | **Edit** |
| Add a newer file | **Add revision**, then say what changed |
| Get one file | **Save as** in the app, **Download** on the web page. If the device has pictures or manuals, you can tick the ones to get with it, as one zip. |
| Say where a file comes from | **Source**. See [Where a file comes from](#where-a-file-comes-from). |
| Add the bus revision or the firmware that a file fits | **Fits**. See [What a file fits](#what-a-file-fits). |
| Go back to an earlier edit | **Restore** beside it. It becomes the latest community variant of its version, and nothing is lost. The vendor's files never change, so they need no restoring. |
| See what changed | Tick two revisions, then **Compare selected** |
| Correct vendor, model or device type | **Edit details**. The file itself does not change. |
| Write down experience with the device | **Write notes** or **Edit notes** under the files. See [Notes](#notes). |
| Add a picture | Drop it on **Pictures**, or use the buttons there to choose a file or link one on the web |
| Add a manual | Drop it on **Manuals and documents**, or use the button there to choose a file |
| Add a web page | Choose **Add a link** under **Links**. See [Links](#links). |

## Where a file comes from

Each file has a tag for its source, always with an icon and a name:

| Tag | Meaning | Who sets it |
|:-----------------|:---------------------------------------------|:-----------------------|
| **Internal Verified** | An administrator checked this exact file and released it for use. | Administrators |
| **Vendor Signed** | The package has a signature that covers all of it, nothing was changed since, and an administrator trusts the signer. | The program |
| **Vendor, Unsigned** | Someone says that it came from the vendor. Nothing proves it. | Every user |
| **Community Draft** | Changed or written by someone other than the vendor, and not checked. | Every user. Edited files start with it. |
| **Unverified** | Nobody has said where it comes from. | New files start with it. |
| **Signature Broken** | The package was changed after it was signed, or its signature cannot be read. Do not use it. Get it from the vendor again. | The program |

Choose **Source** beside a revision to set it, with a note such as the web address or what was checked. To set it for the current files of several devices, tick them in the Library and choose **Source** there.

- The tag counts for exactly these contents. An edited file starts again as a Community Draft, and restoring an earlier edit brings its tag back.
- Only administrators can change or remove Internal Verified. In the app this is checked at the next sync. If the server refuses a change, the app takes it back and says so.
- In an app without a server you are your own administrator. When you connect it, each person's tags go to the server with the rights that this person has there.
- A device with several current files shows one tag for each different source in the list, the least trusted first. Files with the same source share a tag.

Only GSDX and FDI packages can carry a signature that the program checks. For most GSD, GSDML, EDS, ESI and IODD files, **Vendor, Unsigned** is therefore the best that is possible without a check of your own. The checksum in a GSDML or IODD file is not a signature, because anyone can work it out again after a change.

## What a file fits

The bus revision and the firmware have tags of their own, because a file from a safe source can still be the wrong one for a device. What the file says itself is shown as it is. Choose **Fits** to add what is missing, such as a range of firmware. That is marked as **typed in**, so nobody takes it for something the vendor wrote. In a project it is compared with the firmware that is installed, see [Check the installed firmware](#check-the-installed-firmware).

## Delete and restore

The bin symbol beside a device, a revision, a picture or a manual deletes it, for everyone who uses the server. The server records who did it.

What you deleted is in the **Recycle bin** in the menu, also a project. Older versions of your projects that went over the limit are there too. Choose **Restore** to get it back. You see your own deletions, and administrators see and restore everyone's. The page says how long that is possible, normally 30 days. After that it is removed for good.

In the app, the recycle bin is on the server, so it needs a connection. The app first sends what you deleted offline. In an app without a server, set the **Deleted** filter, select the device and choose **Put back**.

If you add a file again that someone else deleted, it stays deleted until that person or an administrator restores it, or until it is removed for good.

## Notes

![Writing notes on the web page](images/web-notes.png)

Everyone who can sign in can read and change the notes of a device. They are written in Markdown:

| Type this | To get |
|:---------------------------|:---------------------------|
| `# Setup` or `## Setup` | A heading |
| `**important**` | Bold text |
| `- item` or `1. step` | A list |
| `[manual](https://example.com)` | A link |
| `` `S1` `` | Text as on a device or in a program |
| `> Do not hot plug` | A quote or a warning |

**Preview** shows the result before you save. **Open a file** adds the text of a Markdown file. Pictures and scripts in notes are not loaded, so add pictures under **Pictures**.

Notes can have up to 64 KB, about twenty pages. Add longer texts as a document. Browse finds a device by the words in its notes.

If you and someone else change the same notes while you are offline, the next sync keeps both texts, one below the other. If they are too long together, yours become a document of the device, and the sync tells you.

## Manuals and documents

Attach the manual, the commissioning notes or a wiring drawing to the device it belongs to. A document can be any type of file up to 64 MB. The library finds a device by the title of its manual too, and the filter **Has a manual or link** lists the devices that have either.

Click a document to read it:

![Reading a manual in the app](images/app-reader.png)

| Type | On the web page | In the app |
|:-------------------|:---------------------------|:------------------------------------|
| PDF | The browser's own PDF viewer | Built-in reader with search, page number and zoom |
| Markdown and text | Built-in reader with search | Built-in reader with search |
| Other types | Download | The program that your system uses |

To always use your system's programs in the app, set **Open with** under **Settings** to **The programs that the system uses**. **Open outside** does so for one document.

A Markdown file is shown as text and tables only. Pictures and scripts inside it are not loaded, because anyone can upload a file.

## Links

**Links** on the page of a device holds addresses on the web: the vendor's page, a manual or a download. Choose **Add a link**, enter the address and give it a title. A link opens in the browser.

Use a link when the vendor does not allow others to pass on a manual. Nothing is copied from the page, so a link needs the internet and stops working if the vendor moves the page.

To change the title of a link, add the same address again with the new title. Search finds a device by the title of a link too.

## Edit a file

![Editing a file](images/app-edit.png)

Change the text, say what you changed, and choose **Save as new revision**. The vendor's file stays as it is and stays the current one. Yours is listed below it with a [community version](#community-versions). If there are later edits of the same version, the page says so, because their changes are only in your file if you started from them. If the changed file can no longer be read, it is saved and you get a warning.

The character set of the file is kept. A changed GSDML or IODD file may be refused by engineering tools that check the vendor's checksum.

## Community versions

An edited file has a version number of its own beside the vendor's, with the version of the vendor's file that it was made from, for example **Community v1.0 from V2.3**. The vendor's number is read from the file and only changes if you change it in the text.

- The first edit of a vendor's version is v1.0. Each later one raises the number after the point: v1.1, v1.2 and so on.
- For a larger change, choose **Major change** under **Community version** before you save. After v1.2 that gives v2.0. The choice is there from the second edit on.
- Each version of the vendor's file has a count of its own. The first edit of V2.4 is v1.0 again, and so is the first edit of an older V1.2. If you go on with an edit of V2.3, its count goes on too.
- Edits stand below the version that they were made from. The [current file](#which-file-is-the-current-one) stays the vendor's, so choose the community variant when you export it or add it to a project.
- If the vendor's file states no version, its date stands there instead. Two files of the vendor that state the same version share one count.
- A file that you add with **Add revision** is counted too if you tick **This file was changed by us**. It belongs to the vendor's version that it states, or to the current file if that version is not on the device.
- Each variant and language counts by itself, and the number of a deleted edit is not used again.
- **Restore** brings an earlier edit back with the number that it had, as the latest community variant of its version.
- If two people edit the same file offline, the server may give the edit that arrives later the next free number.

Files that were edited before version numbers came got theirs in the order of their dates.

# Compare files

![Comparing two files](images/app-compare.png)

Choose two files under **Compare**, or tick two revisions of a device. The older revision is on the left. The page first shows which details differ, then the lines. Long parts that are the same are folded away, and **Show equal lines** opens them.

**Ignore spacing** leaves out differences in spaces only.

# Export

Export devices in four ways:

- One device: **Export** on its page. Under **Versions**, tick the vendor versions and community variants that you want.
- Several: tick them in the Library, then **Export**.
- A whole search result: **Export result** in the Library.
- Devices from several searches: collect them in the [basket](#collect-devices-in-the-basket), then export them together.

You get a zip with one folder for each vendor and device, or with all files in one folder for engineering tools that import a folder. With several devices it has the latest vendor version of each file. Tick **Also older vendor versions and community variants** to get them all. You can include the pictures and the manuals too. If the zip has several versions of a file, one is in the folder of the device: the current one, or else the latest. The others are under `other versions`, in folders such as `V2.3, community v1.0`. The app first fetches the files that are not on your computer. `contents.csv` in the zip lists the files and opens in Excel. It has the source of each file and what it fits.

## Collect devices in the basket

![The export basket](images/web-basket.png)

1. Look around in the Library and choose **Add to basket**: for the devices that you ticked, on the page of a device, or beside one version of a file there. The menu shows how many devices are in the basket.
2. Open **Basket**. Each device gives its current files. Choose **Versions** to tick others, or the cross to take a device out.
3. Choose **Export**. You get one zip with everything.

The basket stays full after an export, until you choose **Empty the basket**. Each browser and each app has a basket of its own, and nobody else sees it. A device without chosen versions always gives the latest ones, also if a newer one arrives while it is in the basket. What is deleted from the library leaves the basket, and the page says so.

On the web page a basket holds up to 1000 devices. Visitors who look around without signing in have one too.

# Projects

A project keeps the exact files used on a job. When the library later gets a newer revision, the project keeps its own until you update it.

![A project](images/app-project.png)

1. Open **Projects** and choose **New project**. Besides the name you can fill in the project number, the customer, the site, the process or plant area, the name or ID of the PLC and a description. The search on the Projects page looks in all of them.
2. Select devices in the Library and choose **Add to project**. The latest vendor version of each variant is added, in the neutral language or else in English. With one device you can tick other versions, languages and community variants, also several.
3. Add files that belong only to this job, such as a combined link GSD, with **Add a project file**. They do not go into the library.

When there is a newer vendor version in the library, **What changed** compares it and **Update** takes it over. **Update all** does so for the whole project, except for community variants. Those only change when you choose **Update** beside the file itself. A file that you took as a community variant goes on with the next edit of the same version, or with a later version of the vendor if there is no such edit. Look at **What changed** first then, because the vendor's file does not have your changes.

A note at the top counts the files that are Unverified, a Community Draft or have a broken signature. Check them before you use them on a machine.

## Check the installed firmware

A device file is made for certain firmware. Enter the firmware that a device really has, and the project shows whether the file is meant for it.

1. Open the project. On the web page choose the pencil under **Installed firmware**, in the app **Firmware**.
2. Enter the firmware as the device or the engineering tool shows it, such as `V3.0`.

| Tag | Meaning |
|:-----------------|:------------------------------------------------------------|
| **fits** | The firmware is in the range that the file is for, or is the version that the file states. |
| **does not fit** | The firmware is outside the range. Use another revision of the file, or check the firmware. |
| **cannot tell** | Nothing is known about the file, or what is known cannot be compared. |

Most files state only one version and no range. Another firmware then shows **cannot tell**, because many files go on working with later firmware. To get a clear answer, open the device, choose **Fits** beside the revision and enter the range from the vendor's documentation. These forms are understood: `V2.1 to V3.4`, `V2.1 or later`, `up to V3.4`, `2.x`, `>= 2.0, < 3.0`, and lists such as `1.x, 3.0 to 3.2`. An upper limit of V3.4 includes V3.4.2.

The installed firmware is part of the versions of a project and of its packages. It stays when you update a file, and the new file is then checked against it.

## Versions of a project

A version keeps the details and the files of a project as they are at that moment. It is made only when you choose **Save version**, never by itself.

1. Open the project and choose **Save version**.
2. Leave **Minor update**, which makes 1.2 of 1.1, or choose **Major update**, which makes 2.0. The first version is always 1.0.
3. Write a comment if you like. It is shown in the list of versions.

The project says beside its name which version is the latest, and whether something has changed since. Under **Versions** on the same page:

| Button | What it does |
|:-----------------|:------------------------------------------------------------|
| View | Shows the details and files of that version. |
| Restore | Puts the project back to that version. By default the present state is first saved as a version. Who can use the project does not change. |
| Export | Saves a package of that version, like **Export** for the whole project. |
| Delete | Only for administrators, and in an app without a server. |

Everyone who can change a project can save and restore versions. Two people can save a version offline under the same number. Both are kept, and the one that reaches the server later gets the next number.

Only the latest versions are kept, normally 10. For your private projects, choose how many in the **Settings** of the app or on your account page. The administrator sets the highest number you can choose, and how many are kept of shared projects. Older versions go to the recycle bin of the server. A version that you restore from there stays, even if that makes one more. In an app without a server, versions over the limit cannot be brought back.

## Make a project from a PLC file

**From PLC file** reads the devices of a PLC project and finds their device files in the library. The PLC file is only read, not kept.

| Program | File | How devices are matched |
|:-----------------------|:-----------------------------|:---------------------------------------------|
| Studio 5000, RSLogix 5000 | `.L5X`, saved with **Save As** | EDS by vendor, product type, product code and revision |
| TIA Portal | `.zap` archive, such as `.zap21` | GSD and GSDML files inside the archive |
| SIMATIC Manager | `.zip` archive | GSD file name |
| Mitsubishi PROFIBUS configurator | `.dp2` | GSD file name, then ident number and model |
| Omron FDT configurator | `.cpr` | GSD file name |

1. Open **Projects**, choose **From PLC file** and pick the file.
2. Check the list. A tick means that one file fits for certain. Where several files fit, choose one. Where the library only has another revision or a similar model, nothing is ticked until you decide.
3. Fill in the details of the project and choose **Create project**. The PLC name / ID is filled in from a Logix file. The other files do not say it clearly, so enter it yourself. The note on each file names the devices that use it. The description lists what has no device file.

Files that come from a TIA Portal archive are added to the library when you create the project.

Some devices cannot be listed, because the PLC file does not name their device file: generic Ethernet modules, devices behind a DeviceNet or PROFIBUS gateway in Logix, PROFINET devices in SIMATIC Manager, and Siemens' own hardware. An AML export is not accepted, as it leaves out the devices of other vendors.

## Share a project

The owner chooses **Share**:

| Choice | Who can use it |
|:-----------------------------|:---------------------------------------------------|
| Private | Only you and administrators. New projects are private. |
| View only | Everyone with access to the server can open, copy and export it. |
| Everyone can change it | Everyone with access to the server can also edit it. |

A project made in the app reaches the others with the next sync. When two people change a project, both sets of changes are kept. If they moved the same file to different revisions, the project asks which one to keep.

For someone without access to the server, choose **Export**. The zip holds all the files and can be opened by anyone. Another OpenFieldHub can read it back with **Import package**, as a new project. The package does not contain the earlier versions.

## Delete a project

You delete your own private projects with the bin symbol. A project that is shared, or was shared at some time, is deleted only by an administrator, also if it is your own. Open it, choose **Ask to delete** and give a reason. An administrator decides, and the answer is shown under **Projects**. Until then you can take the request back. In the app this needs a connection to the server. If an older app deletes a shared project, the server refuses, says why, and the project comes back.

# When two people change the same file

If two people edit the same version of a file, for example while one is offline, both edits are kept and the device is marked **Conflict**. Nothing is overwritten. The vendor's file stays the current one all the time. Edits of different versions of the vendor's file are no conflict.

![A device with a conflict](images/app-conflict.png)

1. Set the filter **Has a conflict** in the Library and open the device.
2. Tick the two versions marked **Choose** and compare them.
3. Choose **Keep this one** at the right version. It becomes the latest community variant, and the other stays in the history.

If you need parts of both, keep one of them, edit it and add the missing part.

# PROFIBUS link

Behind a Siemens DP/PA-Link or Y-Link, a PROFIBUS master from another vendor sees all devices as one. The master then needs one GSD file that contains all of them. This page makes that file, as Siemens' GSD tool does.

![The PROFIBUS link builder](images/web-link.png)

The first time, choose **Add templates** and pick the `gsd-tool.zip` from Siemens. This is needed once for the whole library.

1. Choose the link module by its order number.
2. To add devices to a combined file you already have, choose it at **Extend an existing file**. Its module numbers stay the same.
3. Add the devices from the list. It shows only devices that fit the link.
4. Choose **Build GSD file** and read the messages.
5. Save the file, or save it in a project.

**Recognise the current C1_Read_Write_supp keyword** is off by default. The Siemens tool only knows an older name of this keyword and leaves out the alarm marker for most newer devices. Turn the option on if you want the marker for those devices too. Test the file in your engineering tool in either case.

# Appearance and keys

Choose dark or light colours under **Settings** in the app, or with **Light or dark** on the web page. **Collapse** makes the menu narrow.

| Key in the app | What it does |
|:---------------|:-------------------------------------------|
| Ctrl+F | Search in the Library, or in the open file |
| Enter | Open the selected device |
| Space | Tick the selected device |
| F5 | Refresh the page |
| Alt+Left | Go back |

# Where the app keeps its library

| System | Folder |
|:--------|:-----------------------------------------|
| Windows | `%LOCALAPPDATA%\OpenFieldHub` |
| Linux | `~/.local/share/OpenFieldHub` |

On a computer that had version 2 or older, the folder is still called `DeviceFileRepository`. The app keeps using it, so do not rename it.

**Settings** shows the folder and can open it. If you use the app without a server, back up this folder while the app is closed. To use another folder, start the app with `--data <folder>`.

# Solve problems

| What you see | What to do |
|:-----------------------------------|:------------------------------------------------------|
| "On the server" beside a file, and it does not open | The file is not on your computer and the server cannot be reached. Connect, or use **Keep offline** before you leave. |
| "Working offline" | The server cannot be reached, and the text says why. Keep working. Your changes are sent later. |
| The app says that it is too old to sync | Choose **Download** in the notice, close the app and install the file. Your changes are kept. |
| The app asks you to sign in again | Your sign-in was ended, is a year old, or your password changed. Sign in under **Settings**. |
| A device has no vendor or model | The file does not say. Use **Edit details**. |
| The app does not download its update over `http` | Connect with the `https` address, or get the installer in the browser from there. |
| A warning about the GSDML file name | The name does not follow the PROFINET rule, so engineering tools may refuse it. Get the file with its original name. |
| The app does not start | Look in `error.log` in the library folder above and send it to the person who looks after the server. |
