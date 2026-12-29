# Updating

Two commands, and a copy of your database is made by itself when it is needed.

## See whether there is a new version

The administrator gets a notice in the account menu when a new version is out, and **Settings → About** links to what is new. That page also says which version runs now.

The [releases on GitHub](https://github.com/GotGeeks/Inkpact/releases) say what changed. While Inkpact is at 0.x, read them before you update.

## Update

In the folder with `docker-compose.yml`:

```bash
docker compose pull
docker compose up -d
```

Inkpact is away for a moment. Whoever is writing can go on: their text waits on their device. Afterwards the app says that an update is ready, and **Update now** loads the new version in the browser.

| You use | How to update |
| --- | --- |
| Unraid, with the template | Check for updates on the Docker tab, then Apply update |
| The script with [your own PostgreSQL](own-postgresql.md) | `deploy/inkpact.sh update` |

> [!TIP]
> Nothing new to download, though a release is out? Its image follows after it has passed its checks. Try again in half an hour.

## The copies before an update

When a new version changes the database, Inkpact first makes a copy of it in `/data/backups`. If that fails, it stops with a message in the log and has changed nothing.

These copies stay until you remove them. When a version has run well for a while, this keeps the newest three:

```bash
docker compose exec app sh -c 'ls -1t /data/backups/*-before-*.dump | tail -n +4 | xargs -r rm --'
```

## Go back to an earlier version

An older version cannot read a database that a newer one changed. So going back means restoring the copy from before the update:

1. Set the old version in `.env`, for example `INKPACT_IMAGE=ghcr.io/gotgeeks/inkpact:0.19.0`.
2. [Restore](backup.md#another-day-than-the-newest) the copy with `before` in its name.

What was written after the update is lost, so do this soon or not at all.

## Choose which version you get

Set `INKPACT_IMAGE` in `.env`:

| Image | What it is |
| --- | --- |
| `ghcr.io/gotgeeks/inkpact:latest` | The newest release. This is what you get without a choice |
| `ghcr.io/gotgeeks/inkpact:0.19` | The newest 0.19 |
| `ghcr.io/gotgeeks/inkpact:0.19.1` | This release, with security fixes of the system under it |
| `ghcr.io/gotgeeks/inkpact:edge` | Every change as soon as it is made. For trying out, not for your notes |

## The notice about new versions

Once a day Inkpact asks GitHub for the newest release. It sends its own name and version, and nothing about you, your server or your notes. `UpdateCheck__Enabled: 'false'` turns it off.

## Check where an image comes from

Every image is signed by the workflow that built it. With [cosign](https://docs.sigstore.dev/) 3 or later:

```bash
cosign verify ghcr.io/gotgeeks/inkpact:latest \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  --certificate-identity https://github.com/GotGeeks/Inkpact/.github/workflows/image.yml@refs/heads/main
```

The image also has a list of every package in it (SBOM), and says from which commit it was built:

```bash
docker buildx imagetools inspect ghcr.io/gotgeeks/inkpact:latest --format '{{ json .SBOM }}'
docker buildx imagetools inspect ghcr.io/gotgeeks/inkpact:latest --format '{{ json .Provenance }}'
```

## Build the image yourself

From a checkout of the source:

```bash
docker build -t inkpact .
```

Set `INKPACT_IMAGE=inkpact` in `.env` and start Inkpact as usual. Such an image calls itself a development build and does not look for updates. `--build-arg INKPACT_VERSION=0.19.1` gives it a version.
