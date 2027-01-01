# Try it first

Look around in Inkpact with made-up notes, before you set up a server of your own. You need [Docker](install.md#what-you-need), and nothing that you do in the demo is kept.

## Start it

```bash
curl -fLO https://raw.githubusercontent.com/GotGeeks/Inkpact/main/deploy/docker-compose.demo.yml
docker compose -f docker-compose.demo.yml up
```

Open `http://localhost:8080` on the same computer. In the first seconds the page says that the notes are being put in. Then choose who to sign in as: there is no password to type.

| Who | What they can do |
| --- | --- |
| Noor Visser | Everything. Noor is the administrator, so the settings of the server are there too |
| Sam de Wit | Read and write in the same notes |

Start with the page **What to try**.

## See two people at work

Sign in as Noor in one window, and as Sam in a private window or in another browser. Put them side by side and open the same page in both: you see each other type.

## Stop it

Press Ctrl+C where you started it. Then clean up:

```bash
docker compose -f docker-compose.demo.yml down
```

Everything in the demo is in memory, so it is gone now. When you start it again, it is as new.

> [!IMPORTANT]
> The demo is not a server for your own notes: they would be gone with the next restart, and everyone knows its passwords. That is also why only your own computer can open it. [Install Inkpact](install.md) for the real thing, which takes about ten minutes.

## When it does not start

- **The port is in use.** Another program has 8080. Choose another one: `INKPACT_PORT=8081 docker compose -f docker-compose.demo.yml up`, and open that.
- **It keeps saying that the notes are being put in.** See why with `docker compose -f docker-compose.demo.yml logs fill`.
