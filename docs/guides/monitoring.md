# Monitoring

How to see that Inkpact works, get a warning when it does not, and read its log.

## Is it up?

| Address | What it says |
| --- | --- |
| `/api/health` | Whether Inkpact answers at all |
| `/api/health/ready` | Whether it can do its work: `ok`, `degraded` or `unhealthy`, with the state of the database and of the part that reads pages (the sidecar) |

For a monitor such as Uptime Kuma, use `/api/health/ready`. It answers with an error (503) when the database is away. `degraded` still answers normally: people can write, while search, links and imports wait.

```bash
curl http://localhost:8080/api/health/ready
```

Docker uses the same check. `docker ps`, or the Docker tab on Unraid, shows `unhealthy` when something is wrong. Docker does not restart Inkpact because of it.

The top of **Administration** says it as well, and also when a backup failed, the disk gets full or mail does not go out.

## The log

```bash
docker compose logs app
docker compose logs -f app   # and go on with what comes
```

Each line has the time in UTC. The log never has the text of a page, a title, a file name, a search, an address someone typed or a password. So you can share it when you ask for help. The one exception is the setup code, before there is an account.

For a program that collects logs, such as Loki or Graylog, set `Logging__Console__FormatterName` to `json`.

Who signed in and what was shared is in the [security log](administration.md#who-did-what), and not here.

## Numbers for Prometheus

Inkpact can give [Prometheus](https://prometheus.io) numbers about itself: how long requests take, who is connected, and how much memory it uses.

1. Make a token with `openssl rand -hex 32`, and put it in `.env` as `METRICS_TOKEN`.
2. In `docker-compose.yml`, remove the `#` in front of `Metrics__Token`, and run `docker compose up -d`.
3. Add this to the configuration of Prometheus:

   ```yaml
   scrape_configs:
     - job_name: inkpact
       authorization:
         credentials: the token
       static_configs:
         - targets: ['app:8080']
   ```

`app:8080` works when Prometheus is on the same Docker network. From elsewhere, use your own address with `scheme: https`.

Without a token, `/metrics` does not exist. The numbers never have a name, a title or an address in them.

### What to watch

| Question | In Prometheus | Good is |
| --- | --- | --- |
| How long does a search take? | `histogram_quantile(0.95, sum by (le) (rate(inkpact_http_request_duration_seconds_bucket{area="search"}[1h])))` | under 0.2 s |
| How long does opening a page take the server? | `histogram_quantile(0.95, sum by (le) (rate(inkpact_page_open_duration_seconds_bucket[1h])))` | well under 0.5 s |
| How fast does a change reach the others? | `histogram_quantile(0.95, sum by (le) (rate(inkpact_sync_update_duration_seconds_bucket[1h])))` | well under 1 s |
| How much memory is in use? | `inkpact_memory_bytes + inkpact_sidecar_memory_bytes` | under 500 MB when nobody works |
| Does the part that reads pages run? | `inkpact_sidecar_up` | 1 |
| Does tidying up keep pace? | `inkpact_updates_waiting` | goes down when nobody writes |
