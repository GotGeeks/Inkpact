<img src="web/public/icons/logo.svg" alt="The logo of Inkpact" width="72" height="72">

# Inkpact

**Your notes, on your own server: write together in real time, on your computer and your phone, also offline.**

[![Latest release](https://img.shields.io/github/v/release/GotGeeks/Inkpact)](https://github.com/GotGeeks/Inkpact/releases/latest)
[![The checks on main](https://github.com/GotGeeks/Inkpact/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/GotGeeks/Inkpact/actions/workflows/ci.yml)
[![Licence: AGPL-3.0](https://img.shields.io/github/license/GotGeeks/Inkpact)](LICENSE)
[![The website of Inkpact](https://img.shields.io/badge/website-gotgeeks.github.io%2FInkpact-4f46e5)](https://gotgeeks.github.io/Inkpact/)

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/desktop-page-light.webp">
  <img src="docs/screenshots/desktop-page.webp" alt="A page about a trip, with tags, a photo and a table, and the page list beside it" width="1280">
</picture>

**[Quick start](#quick-start)** · **[Features](#features)** · **[Screenshots](docs/screenshots/README.md)** · **[Guides](docs/README.md)** · **[Website](https://gotgeeks.github.io/Inkpact/)**

Inkpact is a notes app that you run yourself, for you alone or with others. Pages live in pages, as deep as you like, and everyone in a page sees the others type. It runs in Docker on your own hardware. It is free software with everything in it for everyone: there is no paid version.

> [!NOTE]
> Inkpact is in early releases (0.x). It works, but it can still change in ways that need care when updating; the release notes say so. [Make backups](docs/guides/backup.md), as you should anyway.

## Features

Each links to a guide with the details.

**Your notes**

- **[Pages and folders](docs/guides/pages.md)**: pages in folders, with icons, favorites, tags, links between them, and a trash.
- **[An editor that stays out of the way](docs/guides/editor.md)**: a slash menu, Markdown while you type, pictures, tables, checklists and code.
- **[Search](docs/guides/search.md)**: every word in every page, from half a word, and shortcuts for everything else.
- **[To-dos and reminders](docs/guides/todos.md)**: a due date on any page, one overview, and a notification or a mail on time.
- **[Version history](docs/guides/history.md)**: what changed, who did it, and a button to bring it back.

**With others, everywhere**

- **[Working together](docs/guides/sharing.md)**: type in the same page at the same time. Share a workspace, one page, or a link for someone without an account.
- **[On your phone and offline](docs/guides/offline.md)**: install it as an app and keep writing without a connection. It catches up by itself.

**Your data**

- **[Moving from Joplin](docs/guides/joplin.md)**: notebooks, notes, tags and files come along, and you can import again while you use both.
- **[Taking your notes out](docs/guides/export.md)**: all of them as Markdown files, whenever you want.

**Your server**

- **[Administration](docs/guides/administration.md)**: people, room on the disk, backups and a security log.
- **[Backups](docs/guides/backup.md)**: a daily copy of the database by itself, and one command for all of it.
- **Your homelab**: [single sign-on](docs/guides/single-sign-on.md) with Authentik, Authelia or Keycloak, [mail](docs/guides/mail.md), [Prometheus](docs/guides/monitoring.md) and [Unraid](docs/guides/unraid.md).

Next is a desktop app. The [roadmap](docs/architecture.md) has what comes after it.

## Screenshots

Two people in one page:

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/desktop-together-light.webp">
  <img src="docs/screenshots/desktop-together.webp" alt="Two people in one page: the other one's cursor has their name on it" width="1280">
</picture>

And on a phone:

| A page | To-dos | Search |
| --- | --- | --- |
| <img src="docs/screenshots/phone-page.webp" alt="A page about a trip on a phone" width="240"> | <img src="docs/screenshots/phone-todos.webp" alt="The overview of to-dos on a phone" width="240"> | <img src="docs/screenshots/phone-search.webp" alt="Searching on a phone, with the word marked in the text" width="240"> |

The [gallery](docs/screenshots/README.md) has every screen.

## Quick start

To look around first, [the demo](docs/guides/demo.md) has made-up notes, two people to sign in as, and keeps nothing:

```bash
curl -fLO https://raw.githubusercontent.com/GotGeeks/Inkpact/main/deploy/docker-compose.demo.yml
docker compose -f docker-compose.demo.yml up   # http://localhost:8080
```

For a server of your own:

You need Docker on a 64-bit machine, a Raspberry Pi 4 or 5 included.

```bash
mkdir inkpact && cd inkpact
curl -fLO https://raw.githubusercontent.com/GotGeeks/Inkpact/main/deploy/docker-compose.yml
curl -fL https://raw.githubusercontent.com/GotGeeks/Inkpact/main/deploy/.env.example -o .env

# A password for the database, and a code for creating the first account
sed -i "s|^POSTGRES_PASSWORD=.*|POSTGRES_PASSWORD=$(openssl rand -hex 24)|" .env
sed -i "s|^AUTH_SETUP_CODE=.*|AUTH_SETUP_CODE=$(openssl rand -hex 8)|" .env

docker compose up -d
grep AUTH_SETUP_CODE= .env   # the setup code
```

Open `http://<address of the server>:8080` and create your account with the setup code. The [install guide](docs/guides/install.md) goes through it step by step. On Unraid, follow [its own guide](docs/guides/unraid.md).

Do these soon after:

- **Set up [HTTPS](docs/guides/https.md).** Installing the app, reading offline and notifications need it. Before you put Inkpact on the internet, also read what it protects against, and what it does not, in the [threat model](docs/threat-model.md).
- **Copy the [backups](docs/guides/backup.md)** to another disk.

## Documentation

| Where | What is in it |
| --- | --- |
| [Guides](docs/README.md) | Using Inkpact and running it, from the first page to restoring a backup |
| [All settings](docs/guides/settings.md) | Every setting of the server, with its default |
| [Troubleshooting](docs/guides/troubleshooting.md) | What to do when something does not work |
| [Architecture](docs/architecture.md) | How it works, why it was built like this, and the roadmap |

## Contributing

Questions, ideas and how you use Inkpact are welcome in the [discussions](https://github.com/GotGeeks/Inkpact/discussions), and bugs in the [issues](https://github.com/GotGeeks/Inkpact/issues/new/choose). Want to change something yourself? [CONTRIBUTING](.github/CONTRIBUTING.md) says how. Everyone keeps to the [code of conduct](.github/CODE_OF_CONDUCT.md). Found a security problem? Report it [privately](.github/SECURITY.md), not in an issue.

## Licence

[AGPL-3.0](LICENSE). You may use, change and share Inkpact. If you let others use a changed version over a network, you have to offer them its source code.
