# HTTPS and a reverse proxy

A reverse proxy stands in front of Inkpact, takes care of the certificate and passes the requests on. You need HTTPS to install Inkpact on a phone, to read pages offline and to get reminders. You also need it before you open Inkpact to the internet, so that nobody on the way can read along.

If you have a proxy already, add Inkpact to it like any other app. This page has an example for Caddy, nginx and Traefik.

## What the proxy has to do

- **Pass on the name in the address** (the `Host` header) as it is. Live editing does not connect otherwise.
- **Say that the visitor used HTTPS** (`X-Forwarded-Proto`) and who they are (`X-Forwarded-For`).
- **Let WebSockets through.** Live editing uses them.
- **Let large requests through,** also slow ones: files, and an import from Joplin.

Inkpact sets its own security headers. The only one to add in the proxy is HSTS.

It also compresses its own scripts and stylesheets, so the proxy does not have to. Leave compression off for `/api`: the size of a compressed answer can give away a little of what is in it to someone who watches the connection. Inkpact itself compresses only the list of pages there, which is one of the [accepted risks](../threat-model.md#accepted-risks).

## Caddy

Caddy gets a certificate by itself and does all of the above without further settings. In its `Caddyfile`:

```caddyfile
notes.example.org {
	reverse_proxy 192.168.1.10:8080
}
```

Use the address of the machine that runs Inkpact. With both on one Docker network, use `app:8080`.

## nginx

```nginx
server {
    listen 443 ssl;
    server_name notes.example.org;

    ssl_certificate     /etc/letsencrypt/live/notes.example.org/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/notes.example.org/privkey.pem;

    # Large files, and an import from Joplin. nginx allows 1 MB without this line.
    client_max_body_size 2g;

    location / {
        proxy_pass http://192.168.1.10:8080;
        proxy_http_version 1.1;
        proxy_set_header Host $http_host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;

        # Live editing.
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";

        # Pass uploads and downloads on as they come in, and give slow ones time.
        proxy_request_buffering off;
        proxy_buffering off;
        proxy_read_timeout 30m;
    }
}
```

In Nginx Proxy Manager, turn on Websockets Support for the host, and put the `client_max_body_size` and `proxy_request_buffering` lines under Advanced.

## Traefik

With Traefik on the same Docker network, remove the `ports` of `app` in `docker-compose.yml` and add labels. Change the names to match your own setup:

```yaml
    labels:
      - traefik.enable=true
      - traefik.http.routers.inkpact.rule=Host(`notes.example.org`)
      - traefik.http.routers.inkpact.entrypoints=websecure
      - traefik.http.routers.inkpact.tls.certresolver=letsencrypt
      - traefik.http.services.inkpact.loadbalancer.server.port=8080
    networks:
      - default
      - traefik
```

At the bottom of the file, say that the network is there already:

```yaml
networks:
  traefik:
    external: true
```

Traefik 3 cuts off every request that takes longer than 60 seconds to arrive, so a large file over a slow connection fails halfway. Give it more time in Traefik's own configuration:

```yaml
entryPoints:
  websecure:
    address: ':443'
    transport:
      respondingTimeouts:
        readTimeout: 30m
```

## Tell Inkpact about the proxy

Inkpact believes a proxy on a private network address (`10.x`, `172.16.x` to `172.31.x`, `192.168.x`). That covers Docker and most homes, so there is usually nothing to set. Two settings are for other cases:

| Setting | When |
| --- | --- |
| `Network__TrustedProxies__0` | The proxy has another address. Put it here, or a range such as `203.0.113.0/24` |
| `Network__ForwardLimit` | There are two proxies in a row, such as a Cloudflare tunnel in front of Traefik. Set it to `2`. Otherwise all visitors seem to be one and the same, and share one limit on sign-ins |

With two proxies, the inner one also has to pass on what the outer one says. Traefik only does that for an address it trusts:

```yaml
entryPoints:
  websecure:
    forwardedHeaders:
      trustedIPs: ['192.0.2.10']
```

List only the address of the outer proxy there, not a whole Docker network: whoever is in that list can pretend to be anyone.

## Check that it works

1. Open `https://notes.example.org` and sign in.
2. Open a page. The label at the top right says **Live**.
3. Add a picture of a few megabytes.

If the label stays at **Connecting…**, the proxy does not let WebSockets through, changes the `Host` header, or does not send `X-Forwarded-Proto`. [Troubleshooting](troubleshooting.md) has more.

> [!TIP]
> Before you open Inkpact to the internet, read what it protects against and what it does not, in the [threat model](../threat-model.md). A VPN such as Tailscale or WireGuard is a good way to reach it from outside without opening it to everyone.
