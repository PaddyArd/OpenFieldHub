---
title: Server guide
subtitle: OpenFieldHub 3.2
---

This guide is for the person who installs and looks after the server. The [user guide](user-guide.md) covers daily work with the web page and the apps.

The server keeps the shared library and serves the web page. It runs in a Docker container and keeps the library in a Docker volume. An optional second container installs updates.

# Install the server

You need a computer that stays on, with Docker Engine on Linux or Docker Desktop on Windows, and a copy of this repository.

1. In the repository folder, copy `.env.example` to `.env`.
2. In `.env`, set `ADMIN_PASSWORD` to a password of at least 10 characters.
3. Start the server:

   ```
   docker compose up -d --build
   ```

4. Open `https://<server>:18443` in a browser and sign in as `admin`. The browser warns once, because the server made its certificate itself. [HTTPS](#https) explains how to check it or replace it.
5. Add the other people under **Users**. There you can also let people look around [without signing in](#without-signing-in).

The first build downloads the .NET images and takes a few minutes. The server starts again by itself after a restart of the computer, as long as Docker starts too.

If the page does not open from another computer, allow ports 18443 and 18080 through the server's firewall.

# Settings

Settings are in `.env`. Run `docker compose up -d` after a change.

| Setting | Default | Meaning |
|:-----------------|:----------|:------------------------------------------------|
| `ADMIN_USERNAME` | `admin` | Name of the first administrator. |
| `ADMIN_PASSWORD` | none | Password of the first administrator. Only used while there are no users. Changing it later has no effect. |
| `SERVER_MODE` | `workspace` | `workspace`, `catalogue`, `private-catalogue` or `demo`. See [Workspace or catalogue](#workspace-or-catalogue) and [Run a demo](#run-a-demo). |
| `DEMO_MINUTES` | `120` | Demo only: after how many minutes a visitor's changes are deleted. At most 1440. |
| `PORT` | `18080` | Port for HTTP on the server computer. |
| `HTTPS_PORT` | `18443` | Port for HTTPS on the server computer. |
| `MAX_UPLOAD_MB` | `512` | Largest upload in one go. A single file can be 64 MB at most. |
| `MIN_FREE_MB` | `1024` | Uploads are refused when less disk space than this would be left. |
| `MEMORY_LIMIT` | `2g` | Most memory that the server may use. |
| `UPDATE_CHECK` | `on` | `off` stops the server from looking for new versions on GitHub and offering the apps. See [Update](#update). |
| `TRUSTED_PROXY` | none | Addresses or networks of the reverse proxies in front of the server, separated by commas. See [Open a catalogue to the internet](#open-a-catalogue-to-the-internet). |
| `CATALOGUE_NETWORKS` | none | Workspace only: addresses or networks of catalogues in your own network, separated by commas. See [Copy from a catalogue](#copy-from-a-catalogue). |
| `VISITOR_REQUESTS` | `300` | Catalogue only: requests that one address can make in a minute. |
| `VISITOR_DOWNLOADS` | `10` | Catalogue only: zips and comparisons that one address can ask for in a minute. |
| `VISITOR_EXPORT_DEVICES` | `500` | Catalogue only: most devices in one zip. |
| `VISITOR_EXPORT_MB` | `500` | Catalogue only: most MB in one zip. |
| `SIGN_UP` | `off` | `approval` lets people make their own accounts, which an administrator approves. `on` does the same without approval. See [Let people sign up](#let-people-sign-up), also for the settings of mails and other services. |
| `COMPOSE_PROFILES` | none | `updater` turns on the helper for the Update button, `snapshots` the nightly snapshots, and `updater,snapshots` both. |
| `BACKUPS_KEEP` | `3` | Number of backups from updates that are kept. |
| `SNAPSHOT_FOLDER` | none | Folder on another disk for the [nightly snapshots](#nightly-snapshots). |
| `SNAPSHOT_TIME` | `02:00` | When snapshots are made. |
| `SNAPSHOT_KEEP` | `14,8,12` | Snapshots that are kept: of the last days, weeks and months. |
| `TZ` | `UTC` | Time zone for `SNAPSHOT_TIME`, such as `Europe/London`. |

Windows often reserves ports around 8080 for Hyper-V. If Docker reports "access forbidden by its access permissions", choose another `PORT` or `HTTPS_PORT`. This command lists the reserved ranges:

```
netsh interface ipv4 show excludedportrange protocol=tcp
```

# Workspace or catalogue

A server is one of two kinds. It is the same program, and `SERVER_MODE` in `.env` says which one it is.

| | Workspace | Catalogue |
|:----------------------------------------|:-----------------------|:--------------------|
| Search, view, compare and download device files, pictures and manuals | Users, and visitors [if turned on](#without-signing-in) | Everyone, always |
| Add, edit, delete and restore them | Users | Administrators |
| Say where a file comes from and what it fits | Users. Internal Verified only administrators | Administrators |
| [Send files and suggestions, and rate files](#files-that-people-send) | Nobody | Users |
| Notes, and who added or changed something | Users | Administrators |
| [Copy files from other catalogues](#copy-from-a-catalogue) | Users | Nobody |
| Projects, the PROFIBUS link builder and the apps | Users | Nobody |
| Users, settings, audit trail and updates | Administrators | Administrators |

A workspace is for a team that works together. A catalogue is for giving device files to many people. Someone who signs in to a catalogue without being an administrator sees the same as everyone else, and can also send files and rate them. To have both, run two servers, each with its own library.

**A private catalogue** is a catalogue that only people with an account can look at. Set `SERVER_MODE=private-catalogue`. Users search, view, compare, download, send files and rate them, and only administrators change the library. Without signing in, nobody sees any device file. To open it to everyone later, set `SERVER_MODE=catalogue` and run `docker compose up -d`. The accounts and what people sent stay as they are. Other servers and the apps cannot copy files from a private catalogue, because they do not sign in to one.

Everyone who can reach a catalogue that is not private can download everything in it. Vendors often do not allow others to pass on their manuals and files, so check that first. A link to the vendor's page, under **Links** on the page of the device, is the safer way to offer a manual.

To change the kind of a server, make a [backup](#back-up-and-restore), set `SERVER_MODE` and run `docker compose up -d`. After an update with the Update button, fetch the new version of the repository first, because an older `docker-compose.yml` does not pass the setting on. The audit trail records the change.

**When a workspace becomes a catalogue:**

- Its device files, with pictures and manuals, are open to everyone who can reach the server, **at once and without a question**, unless it is a private catalogue. Projects and notes are not.
- Nothing is deleted. Projects and their versions stay in the library, but nobody can open them, also not administrators. Deleted projects do not run out in the recycle bin.
- Connected apps keep working offline with everything they have. A sync says that the server is a catalogue, and changes wait in the app.

**When it becomes a workspace again**, all projects are back, and the apps send what has waited. Projects in the recycle bin have their full time again. Looking without signing in is on or off as it was before.

## Copy from a catalogue

People in a workspace can search catalogues on other servers and copy device files from them. An administrator chooses which ones:

1. Open **Catalogues** and choose **Add a catalogue**.
2. Enter its address, such as `https://example.com/repo`. It has to start with `https://` and have a certificate that is trusted.

Everyone who can sign in can then search it and copy the files of a device: the latest version of the vendor and its latest community variant, with or without its pictures and manuals. Neither server needs an account at the other. The catalogue sees the address of your server and what is searched for, but nothing from your library.

- The server checks each file as if someone had added it by hand, with its checksum and its signature.
- The notes of the file say where it was copied from, when, what its source was there, and its checksum.
- **Vendor, Unsigned** and **Community Draft** are taken over. A file that is **Internal Verified** in the catalogue is Unverified here, with a note, because your own administrators have not checked it.
- A copy does not follow later changes in the catalogue. Copy again to get a newer file. It becomes a new revision.

**The server only connects to addresses on the internet**, so that nobody can use it to reach other machines in your network. For a catalogue in your own network, set `CATALOGUE_NETWORKS` to its address, such as `192.168.1.20`.

The server connects directly and does not use an HTTP proxy for this.

## Open a catalogue to the internet

A catalogue has limits that a workspace does not have. They count for everyone except administrators:

- One address can make 300 requests, and ask for 10 zips or comparisons, in a minute. Twice as many are possible for a short time. After that the server asks to wait. The settings `VISITOR_REQUESTS` and `VISITOR_DOWNLOADS` change this.
- One zip can have up to 500 devices and 500 MB. Files over 8 MB are not shown and files over 2 MB not compared, only downloaded.
- Nobody can sign in without HTTPS, except on the server computer itself.
- Only a few people at a time can sign in from an address that the server does not know yet.

Before you open the port:

1. Check that you may pass on every file in it.
2. Use a certificate that browsers trust: [load one](#load-a-certificate-from-a-certificate-authority), or put a reverse proxy in front of the server that gets its own.
3. Give administrators long passwords that they use nowhere else. Their accounts are the only ones that can change something.
4. Forward only the HTTPS port, and [turn HTTP off](#turn-off-http) unless a reverse proxy uses it.
5. Turn on [nightly snapshots](#nightly-snapshots), and update the server soon after each new version.
6. Leave the Update button's helper off on this computer if you can, because it controls Docker.

**With a reverse proxy**, set `TRUSTED_PROXY` to its address as the server sees it. Without that, all visitors share the limits of one address, and nobody can sign in if the proxy talks to the server over HTTP. Name only addresses that nobody but the proxy can use. The proxy has to send `X-Forwarded-For` and `X-Forwarded-Proto`, and the server's own ports must not be reachable around it.

With Caddy on the same computer, the server sees the address of Docker's network, such as `172.18.0.1`. `docker network inspect device-file-repository_default` shows it as `Gateway`.

If a service such as Cloudflare is in front of the proxy, the proxy has to be told, or it takes that service for the visitor. In Caddy, list the [addresses of Cloudflare](https://www.cloudflare.com/ips/) under `trusted_proxies` in the global options, and let only those reach ports 80 and 443. Then pass on the address that Caddy worked out, so that `TRUSTED_PROXY` needs only Caddy:

```
{
	servers {
		trusted_proxies static <addresses of Cloudflare>
		client_ip_headers Cf-Connecting-Ip
	}
}

files.example.com {
	reverse_proxy 127.0.0.1:18080 {
		header_up X-Forwarded-For {client_ip}
	}
}
```

**Docker Desktop** hides the addresses of the visitors, so they would all share one limit. Run a public catalogue on Linux.

## Run a demo

A demo lets anyone try the web page without an account. Its vendor and devices are made up, and each file says so. It never holds your own device files.

- **Everyone looks at the same library until they change something.** Then they get a copy of their own, which only their browser can open. Nobody sees what others write.
- A copy is deleted after two hours, or a few minutes after the visitor chooses **Start again**. A restart of the server deletes all of them.
- **Visitors can** edit, compare, download, delete and restore device files, write notes, and make projects and versions.
- **Visitors cannot** upload files, pictures or manuals, add links, share projects, sign in, or connect the app. There is no administrator either.
- One copy takes up to 200 changes of 64 KB each, and grows by at most about 6 MB. There are at most 200 copies at a time, and 20 for one address. After that, new visitors can only look around. If the memory for the data runs low, nobody can change anything until older copies are deleted. `VISITOR_REQUESTS` and `VISITOR_DOWNLOADS` count for everyone.

Run it beside your real server with its own file, which needs no `.env`:

```
docker compose -f docker-compose.demo.yml up -d --build
```

It keeps everything in memory, so nothing that visitors write reaches the disk or a backup. It listens on port 18090 of the server computer only, for a reverse proxy. Give it an address of its own, such as `demo.example.com`, so that browsers keep it apart from your real server. With Caddy:

```
demo.example.com {
	reverse_proxy 127.0.0.1:18090 {
		header_up X-Forwarded-For {client_ip}
	}
}
```

These settings can be in front of the command or in `.env`:

| Setting | Default | Meaning |
|:-----------------|:----------|:------------------------------------------------|
| `DEMO_PORT` | `18090` | Port on the server computer. |
| `DEMO_MINUTES` | `120` | After how many minutes a visitor's changes are deleted. |
| `DEMO_PRIVACY_URL` | none | Address of your privacy notice, which the page then links to. |
| `DEMO_TRUSTED_PROXY` | `172.31.250.1` | Address of the reverse proxy as the demo sees it. The default is right for one on the same computer. |

Say in your privacy notice that a demo sets one cookie, `__Secure-devicerepo-demo`, when someone changes something, and that it holds the copy and the visitor's IP address until the copy is deleted.

A demo does not start in a folder that has a real library. To update it, fetch the new version of the repository and run the command again. The Update button does not update it.

## Files that people send

Everyone with an account in a catalogue can send device files under **Submit files**, or suggest something in words, with a link if they have one. Nothing of it is in the library until an administrator approves it.

Administrators find what waits under **Submissions**. A red dot in the menu shows that there is something. For each file, the page shows what the server read from it, whether its signature is intact, and where the person says it comes from.

1. Choose **Download** and look at the file. It comes from a stranger, so check it before you open it in another program.
2. Check that you may pass it on.
3. Choose **Approve** or **Decline**. You can write an answer, which the person sees on their page.

An approved file joins the device it belongs to, or makes a new one. It has the source that the person chose: Vendor, Unsigned, Community Draft or Unverified. **Approving does not make a file Internal Verified.** Set that yourself on the page of the device. A declined file is deleted at once and cannot be restored.

One file can have up to 32 MB. One person can have 20 submissions waiting, and 500 can wait in all. Zip files, manuals and pictures are refused. Answers are kept for a year. If you remove a user, their submissions and ratings go too, but the files that were approved stay.

**Ratings** are 1 to 5 stars for one exact file, one from each person. Everyone sees the average and the number of ratings, but not who gave them. A new revision starts without any. Many stars do not mean that a file is genuine or right for a machine.

These limits help against single misbehaving visitors. They do not stop a flood from many computers at once. For that, use a provider or a proxy service that filters the traffic.

## Put the server under a path

A reverse proxy can have the server under a path of a domain, so that something else is at its root. The proxy has to take the path away before it passes a request on, and send people from `/repo` to `/repo/`. The server needs no setting for it. In Caddy, inside the site:

```
redir /repo /repo/
handle_path /repo/* {
	reverse_proxy 127.0.0.1:18080
}
```

The apps connect with the whole address, such as `https://files.example.com/repo`. Browsers treat everything on one domain as one site, so put only pages beside the server that you trust as much as the server itself.

# HTTPS

The server answers over HTTPS from the first start, and over HTTP as well until you turn that off. A server that was first installed with version 2.3 or later sends browsers from the HTTP address to the HTTPS one. On an older server they stay on HTTP until you choose **Send browsers to HTTPS** under **Connection**. Check first that the HTTPS address opens from another computer, because a firewall may block its port. The apps are never sent on: they use the address that was entered.

Installers are only given to browsers over HTTPS. Administrators manage both under **Connection**. Open that page over HTTPS: over HTTP it shows the settings but changes nothing.

![The Connection page](images/web-connection.png)

## The self-signed certificate

The server makes its own certificate at the first start, valid for ten years. The connection is encrypted, but nothing proves yet that it leads to your server and not to someone in between. That is why browsers show a warning, and why the apps show the certificate's fingerprint and ask.

Give people the **SHA-256 fingerprint** from the Connection page in another way than over this connection, for example on paper or by phone. The server also writes it to its log at each start:

```
docker compose logs server
```

To stop the browser warnings without a certificate authority:

1. Choose **Make a new one** and enter the names and addresses that people use for the server.
2. Choose **Download certificate**.
3. Install that file on the computers as a trusted root certificate, by hand or with a group policy.

An app that has confirmed the earlier certificate stops at a new one and asks again, so do this before you connect the apps.

## Load a certificate from a certificate authority

This can be a public authority or the one of your company. The certificate has to list the server's name under "Subject Alternative Name".

1. Under **Connection**, choose **Load a certificate**.
2. Choose one `.pfx` or `.p12` file, or select the certificate, its private key and any intermediate certificates together as `.pem`, `.crt`, `.cer` or `.key` files.
3. Enter the password if the file or the key has one, and choose **Load**.

The server checks the certificate and tries it before it replaces the old one. It is used at once, without a restart. Browsers and apps that trust the authority connect without a question. The certificate has to be renewed by hand: the page and the log warn 30 days before it expires.

**Go back to self-signed** returns to the server's own certificate, the same one as before.

## Turn off HTTP

1. Move every app to the `https` address: in the app, choose **Settings**, **Disconnect**, then connect again. The library on the computer stays and nothing is sent twice.
2. Open the Connection page over HTTPS and choose **Turn off HTTP**.

The HTTP port closes at once. An app that still uses the `http` address works offline until it is moved.

If you cannot get in over HTTPS any more, turn HTTP on again in the repository folder:

```
docker compose run --rm server allow-http
docker compose restart
```

# Users

This is for a workspace. [Workspace or catalogue](#workspace-or-catalogue) says what is different in a catalogue.

There are three levels: people who look around without signing in, users, and administrators. Users and administrators sign in with their own name, which is recorded with everything they add or delete.

![The Users page](images/web-users.png)

| | Without signing in | User | Administrator |
|:----------------------------------------|:-----------|:-----|:------|
| Search, view, compare and download device files, pictures and manuals | If turned on | Yes | Yes |
| Use the apps and the PROFIBUS link builder | No | Yes | Yes |
| Read and write notes | No | Yes | Yes |
| Add, edit and delete device files, pictures and manuals | No | Yes | Yes |
| Say where a file comes from and what it fits | No | Yes | Yes |
| Set, change or remove **Internal Verified**, and trust signers | No | No | Yes |
| Make projects and share their own | No | Yes | Yes |
| Delete their own private projects, and ask for shared ones to be deleted | No | Yes | Yes |
| Restore what they deleted themselves | No | Yes | Yes |
| Delete any project, and versions of projects | No | No | Yes |
| Restore what anyone deleted, and see the audit trail | No | No | Yes |
| Open private projects of others | No | No | Yes |
| Manage users, settings, the certificate and HTTP | No | No | Yes |
| Update the server | No | No | Yes |

The server checks these limits for every request, also for those from the apps.

- **Block** stops someone from signing in and signs them out everywhere. **Unblock** reverses it.
- **Set password** gives someone a new password and signs them out everywhere.
- **Remove** deletes the account. The person's files and projects stay, and administrators can open the projects. If you later add a user of the same name, the page asks whether it is the same person. If not, the projects become yours.
- The last administrator cannot be removed, blocked or made an ordinary user.

People change their own password on their account page. That page also lists the computers they are signed in on, and can sign each one out. A browser stays signed in for 14 days after its last use, and an app for 180 days. After 30 days in a browser and a year in an app, everyone signs in again, however often they use it.

After 10 wrong passwords for one name from one address, the server refuses that name from there for up to 15 minutes. After 40 wrong passwords from one address, it refuses everyone there who has not signed in from it before.

## Let people sign up

People can make their own accounts, with an email address that they confirm or with their account at Google, Microsoft or GitHub. This is off until you set `SIGN_UP`:

| `SIGN_UP` | What happens |
|:-----------------|:------------------------------------------------------|
| `off` | Only administrators add users. |
| `approval` | A new account waits until an administrator approves it. |
| `on` | People can sign in as soon as they have made their account. |

- In a **catalogue**, someone who signs up sees the same as a visitor. They can [send files and rate them](#files-that-people-send), but not change the library.
- In a **private catalogue** the same is true, but nobody sees anything without an account. Use `approval` here, or everyone who finds the page can let themselves in.
- In a **workspace**, everyone who signs up can see all device files, notes and shared projects at once, and can change and delete device files. With `approval`, that starts when you approve them. Use `on` only if everyone who can reach the server may do that.

Nobody who signs up is an administrator. New accounts are in the audit trail, and **Users** shows how each person signed up. **Block** also counts for the other services. The name of a removed user cannot be chosen again.

**Approve people.** With `SIGN_UP=approval`, people also say who they are, in up to 200 characters. Administrators see a red dot beside **Users** and choose **Approve** or **Decline** there. Until then nobody can sign in with the account, and it is not in the list of users. What people say about themselves is not checked, so ask them in another way if you are not sure.

- Someone who signed up by email gets a mail when they are approved. With another service, they sign in again to see whether they are.
- Someone who is declined is not told, and can sign up again.
- Up to 100 people can wait. After that, nobody can sign up until you have decided on some.
- If you change `SIGN_UP` later, those who wait still need a decision.

Set `PUBLIC_URL` to the address that people open, such as `https://files.example.com` or `https://files.example.com/repo`. It has to start with `https`. Then set up one or more of the ways below in `.env` and run `docker compose up -d`. If something is missing, the server does not start, and its log says what.

**By email.** You need a mail account that can send over SMTP with STARTTLS, usually on port 587. Port 465 does not work. Many providers of servers block mails that a server sends by itself, so use the account of a mail service.

| Setting | Meaning |
|:-----------------|:------------------------------------------------|
| `SMTP_HOST` | Mail server, such as `smtp.example.com`. |
| `SMTP_PORT` | `587` if you leave it out. |
| `SMTP_USERNAME`, `SMTP_PASSWORD` | The mail account. |
| `MAIL_FROM` | Sender of the mails. The mail service has to allow it. |

With these settings, people who signed up by email can also ask for a new password. This works even if `SIGN_UP` is off. An account that an administrator made has no email address, so its password is still set under **Users**.

**With another service.** Register the server there as a web application, with the address in the second column as the redirect or callback address. Put the ID and the secret that you get into `.env`.

| Service | Redirect address, after `PUBLIC_URL` | Where to register | Settings |
|:----------|:-------------------------|:-------------------------|:--------------------|
| Google | `/api/auth/with/google/return` | [Google Cloud console](https://console.cloud.google.com/), as an OAuth client of the type web application | `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` |
| Microsoft | `/api/auth/with/microsoft/return` | [Microsoft Entra admin center](https://entra.microsoft.com/), under App registrations, platform Web | `MICROSOFT_CLIENT_ID`, `MICROSOFT_CLIENT_SECRET` |
| GitHub | `/api/auth/with/github/return` | [GitHub developer settings](https://github.com/settings/developers), as an OAuth app | `GITHUB_CLIENT_ID`, `GITHUB_CLIENT_SECRET` |

- `MICROSOFT_TENANT` is `common`, for every Microsoft account. Set it to the ID of your organisation to let in only its people. The registration has to allow the same accounts.
- Secrets from Microsoft run out. Note the date, or signing in with it stops.
- The server asks these services only for the number of the account. It does not get a password, and does not keep a name or an email address.
- Such an account has no password here, so it works on the web page but not in the apps. It is not connected with an account of the same person that already exists.

**Against misuse**, one address can ask for 10 mails an hour, one mailbox gets up to 3 an hour, and the server sends up to 200. **Personal data.** If you store email addresses of people, the rules for personal data count for you, such as saying what you keep them for. Set `PRIVACY_URL` to the address of your privacy notice, and the pages for signing up and signing in link to it. This is what the server keeps about people who sign up:

| Who | What | How long |
|:-----------------|:------------------------------|:------------------------------|
| Asked for a mail, but did not finish | Email address | 24 hours |
| Came from another service, but did not finish | Number of the account there | 30 minutes |
| Waits for approval | User name, email address or number of the account at the other service, password as a hash, who they are, and when they signed up | Until you decide, at most 30 days |
| Declined | Nothing. The audit trail says that someone was declined, without a name. | |
| Approved | The same as while they waited, but not who they are | Until you remove the user. The user name stays in the audit trail and on what the person did. |

What has run out is deleted within about an hour. Only administrators see who waits. The log also has the network address of everyone who signs up, without their name if they have to wait. [Nightly snapshots](#nightly-snapshots) leave out everyone who has not finished or still waits, so after a restore with `--with-users` they have to sign up again. The backups of the Update button are whole copies and still hold them until they are replaced.

## Versions of projects

Users save versions of their projects. Under **Users**, choose **Change** beside **Versions of projects** to set how many are kept:

| Setting | At first | Meaning |
|:-----------------|:------|:------------------------------------------------------|
| Shared projects | 10 | How many versions are kept of every project that is shared with everyone. |
| Private projects | 10 | The highest number that a user can choose for their own private projects. |

Both can be from 1 to 1000. Versions over the limit go to the recycle bin, where the owner of the project and administrators can restore them. After a lower number that happens within a day. A restored version does not count as one too many.

Administrators can delete any single version on the page of the project. It goes to the recycle bin and the audit trail, as with a file.

## Requests to delete a project

Only administrators delete a project that is shared, or was shared at some time. Every other user asks for it, also the owner. Making the project private first does not change that. A red dot beside **Requests** on the web page and a notice at the top of the app tell administrators. Choose **Delete project** or **Refuse**, with an answer if you like. The user sees the result. A deleted project goes to the recycle bin.

## Without signing in

This is off at first, and always on in a [catalogue](#workspace-or-catalogue). To turn it on, open **Users** and choose **Turn on** beside **Without signing in**. Everyone who can reach the server can then search and download the whole library, so do not turn it on for a server that is open to the internet unless you want that. Vendors often do not allow others to pass on their manuals and files.

Visitors see where a file comes from and what it fits, but not who said so or why. They do not see projects, notes, deleted files, or who added or changed something. That includes the notes of revisions, notes that became a document because they were too long, and the list in a downloaded zip. **Turn off** works at once.

## Signers of packages

GSDX and FDI packages can be signed. The server checks the signature when a package arrives, whatever an app says about it. A good signature alone only proves that someone signed the package, so it becomes **Vendor Signed** once an administrator trusts the signer:

1. Open the device. Below the file it says who signed it, who issued the certificate and until when it is valid.
2. Choose **Trust this signer**.
3. Compare the fingerprint with one that you got from the vendor in another way, then choose **Trust**.

This counts for every package that was signed with this certificate, also for later ones. Vendors get a new certificate every few years, and that needs to be trusted again. **Stop trusting this signer** reverses it.

- The server does not ask the issuer whether a certificate was withdrawn, because it does not connect to the internet for that. It does not check who issued the certificate either. If you hear that a vendor's key was stolen, stop trusting the signer.
- A package with files in it that the signature does not cover is not Vendor Signed. The text below the file names one of them.
- A signature of a kind that the server does not know, such as one with an ECDSA key, does not count, but is not called broken.

## Who signed in

The log tells who signed in and from where, which sign-ins were refused, and who added, removed or changed a user:

```
docker compose logs server
```

Docker keeps the last 50 MB and starts a new log when the container is replaced, as it is at an update. Save the log first if you need it for longer.

## Deleted files

Whatever is deleted on the web page or in an app goes to the **Recycle bin**: devices, revisions, pictures, manuals, projects and versions of projects. Users see and restore what they deleted themselves, and administrators what anyone deleted.

After 30 days it is removed for good, and its files are deleted from the disk. An administrator can choose from 1 to 3650 days with **Change the time** in the recycle bin. The new time also counts for what is in there already. After a shorter time, older things are removed within a day.

A file that was removed for good can be added again like a new one. Until then, only the person who deleted it or an administrator can bring it back by adding it again.

Things that were deleted before the recycle bin existed are in it too, without a name. Only administrators can restore them, and their time starts with the update.

## Audit trail

Under **Audit trail**, administrators see who added, deleted or restored what and when, from the web page or from which computer, and what was removed for good.

Added files have one entry for each batch. Click it to see the files:

| What someone does | Entries |
|:-----------------------------------------|:-------------------------------------------------|
| Adds one file, several files or a zip | One, with the number of files. Files that were already in the library do not count. |
| Syncs an app | One for all new files that this sync sends, also if they were added on different days. The time is that of the sync. |
| Edits a file, or adds a revision | One |
| Makes a public project, or makes a private one public | One for the project |
| Makes or changes a project and brings new device files with it, for example from a PLC project | One for the project, also if it is private, and one for the files |

Pictures and manuals are not recorded when they are added, only when they are deleted. Files that were added before this function existed are not in the trail.

The trail also lists who said where a file comes from or what it fits, which signers are trusted, saved versions of shared projects, requests to delete a project and how they were decided, and changes to users and to the settings. What people save in private projects is not listed. Nobody can change it on the web page. It is part of the library's database, so it is in the backups and is not cleared. A restore puts it back too, and adds an entry that says so.

## A forgotten administrator password

Another administrator can set a new one under **Users**. If there is no other administrator, run this in the repository folder:

```
docker compose run --rm server reset-password admin
```

It prints a new password, ends the person's sign-ins and lifts a block. Sign in with it and change it on the account page.

# Back up and restore

The volume `device-file-repository_library` holds the library, the pictures, the manuals, the projects and the users. The apps do not replace a backup. They hold the details of the library, but only the files that each person keeps offline.

There are two ways: snapshots that are made every night while people keep working, and a copy by hand of the whole volume.

## Nightly snapshots

Each snapshot has its own copy of the databases. The device files, pictures and manuals are stored once for all snapshots, so a new snapshot takes little more space than what was added since the last one. The first takes as much as the library.

To turn them on:

1. Choose a folder on **another disk** than the one Docker uses. A snapshot on the same disk is lost with it.
2. In `.env`, set `SNAPSHOT_FOLDER` to that folder, such as `E:/DeviceFileSnapshots` on Windows or `/mnt/backup/device-files` on Linux. Set `COMPOSE_PROFILES` to `snapshots`, or to `updater,snapshots` if you also use the Update button.
3. On Linux, give the folder to the user that the server runs as. [A second disk on Debian](#a-second-disk-on-debian) has all steps, and [another part](#an-nfs-or-smb-share-on-debian) those for a network share.

   ```
   sudo chown 1654 /mnt/backup/device-files
   ```

4. Start it, and make the first snapshot at once to see that it works:

   ```
   docker compose up -d --build
   docker compose run --rm snapshots snapshot
   ```

After that, a snapshot is made every day at `SNAPSHOT_TIME`. If that fails, it is tried again every hour. Administrators see under **Backups** how old the last one is and what went wrong. A red dot in the menu shows that two nights were missed or that files are damaged.

All snapshots of the last two days are kept, and after that the newest of each day, week and month: by default for the last 14 days, 8 weeks and 12 months that have one. Once a month, every file in the folder is checked against its checksum.

**Protect the folder.** It holds the whole library with private projects, and the password hashes of the users. It does not hold the certificate or `.env`, so keep a copy of `.env` in a safe place, and of a certificate that you loaded yourself.

If the folder is suddenly empty, no snapshot is made, because the disk or network share is probably not connected. If you emptied it on purpose, run `docker compose run --rm snapshots snapshot --new-folder`.

After an update with the Update button, run `docker compose up -d` once, so that the snapshots use the new version too. If the new version changed the database, no snapshot is made until then, and **Backups** says so.

### A second disk on Debian

These steps are for Debian and systems made from it, such as Ubuntu. They use `/mnt/backup` as the place where the disk or share appears. Run them as root or with `sudo`.

1. Find the disk with `lsblk -f`. If it is new and **empty**, make a file system on it. This deletes everything on the partition, so check the name twice:

   ```
   mkfs.ext4 /dev/sdb1
   ```

2. Read its UUID with `blkid /dev/sdb1`, and add this line to `/etc/fstab`:

   ```
   UUID=<uuid> /mnt/backup ext4 defaults,nofail,x-systemd.before=docker.service 0 2
   ```

3. Connect it, check that it is there, and make a folder for the snapshots:

   ```
   mkdir -p /mnt/backup
   systemctl daemon-reload
   mount /mnt/backup
   findmnt /mnt/backup
   install -d -o 1654 -g 1654 -m 700 /mnt/backup/device-files
   ```

4. In `.env`, set `SNAPSHOT_FOLDER=/mnt/backup/device-files`, and go on with step 4 under [Nightly snapshots](#nightly-snapshots).

With `nofail`, the computer also starts when the disk is missing. `x-systemd.before` makes Docker wait until the disk was tried.

### An NFS or SMB share on Debian

A network share is on another computer, so it also survives the loss of the whole server. Steps 3 and 4 are the same as for a disk. These parts are different:

**NFS**

- Install the programs with `apt install nfs-common`.
- The line for `/etc/fstab`:

  ```
  nas:/export/backup /mnt/backup nfs4 _netdev,nofail,hard,x-systemd.before=docker.service,x-systemd.mount-timeout=30s 0 0
  ```

- On the NAS, let user 1654 write to the share. Many turn root into nobody (`root_squash`), and then `install` in step 3 fails. In that case let the NAS treat every access as user 1654. In `/etc/exports` that is `all_squash,anonuid=1654,anongid=1654`. Then leave out `-o` and `-g` in step 3.

**SMB (Windows share)**

- Install the programs with `apt install cifs-utils`.
- Put the account in the file `/root/backup-share`, and protect it with `chmod 600 /root/backup-share`. Use an account that can reach only this share.

  ```
  username=<name>
  password=<password>
  ```

- The line for `/etc/fstab`:

  ```
  //nas/backup /mnt/backup cifs _netdev,nofail,credentials=/root/backup-share,uid=1654,gid=1654,file_mode=0600,dir_mode=0700,x-systemd.before=docker.service,x-systemd.mount-timeout=30s 0 0
  ```

- In step 3, use `mkdir /mnt/backup/device-files` in place of `install`. The share gives everything to user 1654 by itself.

### When the disk or share is not connected

- **The server keeps working.** Only the snapshots stop.
- **Nothing is written to the disk of the server.** The snapshots know their folder by a file in it and refuse any other. **Backups** says that the folder is empty or cannot be written, and shows the red dot after two nights.
- **It goes on by itself.** Connect the disk or share again with `mount /mnt/backup`. The next hourly try finds it. To try at once, run:

  ```
  docker compose up -d --force-recreate snapshots
  docker compose run --rm snapshots snapshot
  ```

This protection starts with the first snapshot. Before that one, check with `findmnt /mnt/backup` that the disk or share is connected.

A share that stops answering during a snapshot makes that snapshot wait until the share is back. The server does not wait for it.

### A share on Docker Desktop

On Windows, mapped network drives often do not work in Docker Desktop. Docker can connect the share itself. Set `SNAPSHOT_FOLDER=snapshots`, and put this in a new file `docker-compose.override.yml`:

```
volumes:
  snapshots:
    driver_opts:
      type: cifs
      device: "//nas/backup/device-files"
      o: "addr=nas,username=<name>,password=<password>,uid=1654,gid=1654,file_mode=0600,dir_mode=0700"
```

This has not been tried on Windows. Make a snapshot by hand and restore it once on another computer before you rely on it.

## Restore a snapshot

For something that was deleted in the last weeks, look in the [recycle bin](#deleted-files) first. A restore puts the **whole library** back.

1. See which snapshots there are. Their names are times in UTC.

   ```
   docker compose run --rm snapshots restore
   ```

2. Stop the server, restore one of them or `latest`, and start the server again:

   ```
   docker compose stop server
   docker compose run --rm snapshots restore 2026-12-30_020000
   docker compose start server
   ```

3. When everything is as it should be, remove the library from before the restore, which was kept until now:

   ```
   docker compose run --rm snapshots delete-old-library
   ```

The snapshot is checked first. If a file in it is missing or damaged, nothing is changed. Add `--incomplete` to restore it without those files.

Users, passwords and the certificate stay as they are now. If the users cannot be read any more, they come from the snapshot, and everyone signs in again. Add `--with-users` to take them from the snapshot in any case. Then check the list under **Users**, because someone who was removed since the snapshot is in it again.

**On a new computer**, install the server as described above, with the same `SNAPSHOT_FOLDER`, and stop it. Then restore with `--with-users`. The new server has another certificate, so the apps ask people to confirm it, unless you load your own again.

[After a restore](#after-a-restore) says what the apps do.

## A copy by hand

To copy the whole volume, stop the server for a moment so that the copy is complete. **Do not leave that out**: a copy of a running server can be damaged, and the apps do not notice when it is restored. The commands work in PowerShell and in a Linux shell:

```
docker compose stop
docker run --rm -v device-file-repository_library:/data -v "${PWD}:/backup" ubuntu tar czf /backup/library.tar.gz -C /data .
docker compose start
```

Keep `library.tar.gz` on another computer. It contains password hashes and the private key of the certificate, so treat it as confidential.

To restore onto a server with an **empty** volume, such as a new computer:

```
docker compose create
docker run --rm -v device-file-repository_library:/data -v "${PWD}:/backup" ubuntu tar xzpf /backup/library.tar.gz -C /data
docker compose start
```

## After a restore

This is the same for a snapshot and a copy by hand. Connected apps notice the restore at their next sync and send what they have, so work that is newer than the backup returns from them, as long as one app still has the file. The app of the person who added a file normally does. An app that has only the details reports that the contents did not arrive, until another app has sent them. Shared projects return from the app of their owner or an administrator. Files that come back this way are recorded under the name of the person whose app sent them. Changes that were made on the web page and had not reached any app are lost. That includes deletions, so look through what was deleted since the backup and delete it again.

A restore is therefore not a way to undo an edit. If an app has synced the edit, it sends it again.

# Update

An administrator can update the server from the web page, under **Updates**. Nothing is ever installed without someone choosing **Update** there.

## Looking for new versions

The server asks GitHub twice a day for the newest version, and downloads the apps that match it. GitHub sees the server's internet address, but nothing about the library or the people who use it. To stop this, set `UPDATE_CHECK=off` in `.env` and run `docker compose up -d`. You then update by hand, and people get the apps from the [releases on GitHub](https://github.com/TheLooneyLab/OpenFieldHub/releases).

Up to version 2.5 this needed a GitHub token. It is no longer used for anything, so remove `UPDATE_TOKEN` from `.env` and delete the token on GitHub.

## Set up the Update button

1. In `.env` on the server, set `COMPOSE_PROFILES` to `updater`.
2. Run `docker compose up -d --build`.

Without the helper, the server looks for new versions and offers the apps, but there is no button.

> **What the update helper may do.** To replace the server's container, the helper needs control of Docker, and that means full control of the computer. It is therefore a container of its own, apart from the web server. It has no network and reads only one kind of request, which names a version and a downloaded file. It gives the new container the settings and rights of the old one, never those of an administrator of the system. Leave it off if you do not want this, and update by hand.

## Update with the button

1. Open **Updates**. A green dot in the menu shows that a new version is out. The server looks twice a day, and **Look for updates** does it at once.
2. Read what is new. The page also says if the apps have to be updated before they can sync again.
3. Choose **Update** and confirm.

The server downloads the new version while people keep working. Then it stops, the helper makes a backup, and the new version starts. This takes a minute or two, and longer for a large library. The apps keep working offline meanwhile.

If the new version does not start, or is not ready within 10 minutes, the helper brings back the old version with the library from the backup. The page says what happened. `docker compose logs updater` has the details.

The update needs free space for the download, for a copy of the library and for the new image. It stops before changing anything if there is too little.

A version that changes how the server is set up cannot be installed with the button. The page says so, and you update by hand.

## Backups from updates

They are in the volume `device-file-repository_backups` and have the same form as a backup made by hand. Like that one, they hold password hashes and the private key of the certificate, so treat them as confidential. They are on the same disk as the library, so they do not replace a backup on another computer. This lists them, and copies one to the current folder:

```
docker compose exec updater ls -l /backups
docker compose cp updater:/backups/<name>.tar.gz .
```

To go back to the version before the last update after all, with the library from that time:

```
docker compose stop
docker run --rm -v device-file-repository_library:/data -v device-file-repository_backups:/backups ubuntu sh -c "find /data -mindepth 1 -delete && tar xzpf /backups/<name>.tar.gz -C /data"
docker tag device-file-repository:previous device-file-repository
docker compose up -d
```

Choose the newest backup that is named after the version you are leaving. What was changed on the web page since the update is lost. The apps send their changes again.

## Update by hand

1. Make a backup.
2. Fetch the new version of the repository.
3. Run `docker compose up -d --build`. This also updates the helper.

**From version 2.x to 3.0** the Update button cannot be used, because the program moved to another repository. Update by hand once:

1. Make a backup.
2. Get version 3.0 from `https://github.com/TheLooneyLab/OpenFieldHub` into a new folder, and copy `.env` from the old folder into it.
3. Run `docker compose up -d --build` in the new folder. It takes over the containers and volumes of the old one, so do not run `docker compose down -v`.

After that the button works for later versions.

After an update with the button, the copy of the repository on the server is older than what runs. Fetch the new version before you use `--build` again, or you go back to the old program. `docker compose up -d` without `--build` is always safe, except during an update.

## Update the apps

Unless `UPDATE_CHECK` is `off`, the server offers the installers that match it, for Windows and Linux. Everyone who can sign in finds them under **Get the app**. An app tells its user when the server has a newer one, with a button that downloads it. If an app is too old to sync, it says so, keeps working on its own, and sends its changes after the update.

**Update the server before the apps**, because an app does not sync with a server that is too old for it.

## Older versions

Versions 2.1, 2.5, 3.0 and 3.2 change the database the first time they start, and save the old one as `library-before-upgrade.db` in the folder `library` of the volume. Earlier versions refuse to open the changed library, so keep the backup until you are sure that you will not go back.

Apps of version 2.0 cannot handle manuals. Update them soon after the server.

# PROFIBUS link templates

The PROFIBUS link builder needs template files from Siemens' GSD tool, which cannot be supplied with this software. One person opens **PROFIBUS link**, chooses **Add templates** and picks `gsd-tool.zip`. The other users have them at once, and the apps after their next sync.

# Security

- The server only installs releases that are signed, once the program contains the key of its publisher. The developer guide describes how to make one.
- Over HTTP, passwords and files cross the network unencrypted. Use the `https` address, and [turn HTTP off](#turn-off-http) once everyone has moved.
- The private key is in the folder `https` of the volume. Only the server's own user can read it.
- A catalogue can be [opened to the internet](#open-a-catalogue-to-the-internet). To reach a workspace from elsewhere, use a VPN, or put a reverse proxy in front of it. The proxy has to allow uploads as large as `MAX_UPLOAD_MB`.
- The container of the server runs without root rights. It connects only to GitHub, unless `UPDATE_CHECK` is `off`, and to the mail server and the services that you set up for [signing up](#let-people-sign-up). Pictures that are linked from the web are fetched by the browser.
- [Without signing in](#without-signing-in), people get nothing unless an administrator turns it on. Then they can only read, and only a few of them at a time can compare files or download a zip.
- Anyone who can sign in can upload and delete documents. Deleted ones can be restored from the recycle bin. The web page shows PDF files in the browser's own viewer, and Markdown and text without running anything in them. Other types are only offered as a download.
- The server cannot reach the nightly snapshots, so someone who breaks into it cannot delete them. The container that makes them has no network.
- The update helper controls Docker and is off by default. [Update](#update) describes what it can do.
- `.env` holds the first administrator's password and the secrets for mails and other services. It is left out of Git. Do not send it on.

# Solve problems

| What you see | What to do |
|:------------------------------------|:------------------------------------------------------|
| `Copy .env.example to .env and set ADMIN_PASSWORD` | `.env` is missing or has no password. |
| The container keeps restarting | Run `docker compose logs server`. The last lines give the reason, such as a password that is too short. |
| The port is refused on Windows | Choose another `PORT`, as described under Settings. |
| An app says that the server does not answer | Open the address in a browser on the same computer. If that fails too, check the address, the firewall and `docker compose ps`. |
| An app says that the certificate is not the one you confirmed | If you replaced it, give people the new fingerprint, and let them choose **Check certificate** in the app. If you did not, find out what answers at that address before anyone confirms it. |
| Nobody gets in over HTTPS | Run `allow-http`, as described under Turn off HTTP. |
| **Backups** says that the server may not write to the snapshot folder | If it worked before, the disk or share is probably [not connected](#when-the-disk-or-share-is-not-connected). Otherwise, on Linux, run the `chown` command under [Nightly snapshots](#nightly-snapshots). On a network share, check the rights of its account. |
| **Backups** says that the snapshot folder is empty | Connect it again, as described under [When the disk or share is not connected](#when-the-disk-or-share-is-not-connected). |
| "Too many wrong passwords" | Wait 15 minutes. |
| A user cannot restore something | Someone else deleted it, or it was deleted before the recycle bin existed. An administrator can restore it. |
| "The server is running out of disk space" on an upload | Make room on the disk of the server, or lower `MIN_FREE_MB`. |
| **Updates** says that a release is not signed | Its publisher forgot to sign it, or it does not come from them. Ask before you go on. |
| An upload is refused as too large | Raise `MAX_UPLOAD_MB`, or upload in parts. |
| **Updates** says that the token is not accepted | It has expired or was removed. Remove `UPDATE_TOKEN` from `.env`, because it is not needed. |
| **Updates** says that GitHub cannot be reached | Allow the server to reach `api.github.com` and the addresses that GitHub sends it on to, under `githubusercontent.com`. Or set `UPDATE_CHECK` to `off`. |
| **Updates** says that there is no release | Nothing is published yet. |
| The server does not return after an update | Run `docker compose logs updater`. `docker compose restart updater` makes it finish or go back. |
| An app says that it is too old | Download the new one with the button in the app, or under **Get the app**. |
| An app says that the server is too old | Update the server. The app keeps its changes until then. |

Useful commands:

```
docker compose ps
docker compose logs -f server
docker compose restart
```

`docker compose down` removes the container and keeps the library. **`docker compose down -v` also deletes the library, the backups from updates, and snapshots without a `SNAPSHOT_FOLDER`.**
