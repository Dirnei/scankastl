# Deploying Scankastl

The station has no login. **Everyone who can reach it can see, download and delete every scan. Never expose it to the internet.**

## Prepare the scanner

1. Connect the scanner to your network and give it a fixed address in your router.
2. Leave it on permanent power.
3. Open `https://<scanner address>` to check that it is reachable. The certificate warning is expected.

## Build and try it

```sh
docker build -t scankastl .
docker run -d --name scankastl -p 8080:8080 -v scankastl:/data \
  -e Scankastl__Scanner__Address=https://<scanner address> \
  -e TZ=Europe/Vienna --stop-timeout 60 scankastl
```

Then open `http://localhost:8080`.

## What the container needs

- **One instance only.** Stop the old one before a new one starts (in Kubernetes: `strategy: Recreate`).
- **A persistent volume at `/data`** on local or block storage. SQLite does not work reliably on many network file systems. The container runs as user 1654, which must be able to write there (`fsGroup: 1654`).
- **Outgoing access** to the scanner on TCP 443, and on UDP 161 for the button.
- **60 seconds to stop** (`terminationGracePeriodSeconds: 60`), so that a sheet that is being scanned is saved.
- **Health check:** `GET /health` on port 8080. It does not depend on the scanner.
- **A reverse proxy** must keep the `Host` header and must not cut connections that are open for a long time (`/api/events`).

## Settings

Set them as environment variables. An invalid value stops the station at the start with a message that names the setting.

| Variable | Default | Meaning |
|---|---|---|
| `Scankastl__Scanner__Address` | required | Address of the scanner, starting with `https://` |
| `Scankastl__Scanner__Resolution` | `300` | 100, 150, 200, 300, 400 or 600 dpi |
| `Scankastl__Scanner__ColorMode` | `Color` | `Color` or `Grayscale` |
| `Scankastl__Scanner__SettleTime` | `00:00:01` | Pause between inserting a sheet and scanning it |
| `Scankastl__Grouping__Time` | `00:00:20` | Time in which another sheet joins the same document |
| `Scankastl__Processing__Languages` | `deu+eng` | Languages for searchable text. Others must be added to the image |
| `Scankastl__Processing__Parallelism` | `1` | Pages processed at the same time |
| `Scankastl__Retention__Days` | `30` | Days until a document is deleted |
| `Scankastl__Retention__Enabled` | `true` | `false` turns automatic deletion off |
| `Scankastl__Storage__MinimumFreeMegabytes` | `500` | No scans start below this |
| `Scankastl__Button__StationAddress` | empty | Turns the START/STOP button on, see below |
| `Scankastl__Button__Port` | `54925` | UDP port for button messages |
| `Scankastl__Web__TrustedProxies__0` | empty | Only for proxies that replace `Host`: their network, for example `10.42.0.0/16` |
| `AllowedHosts` | `*` | Host names under which the station may be opened, separated by `;` |
| `TZ` | UTC | Time zone for document names |

## The START/STOP button (optional)

Scanning starts by itself when paper is inserted. The button additionally scans a loaded sheet while scanning is paused.

1. Make UDP port 54925 of the container reachable from the scanner, and set `Scankastl__Button__StationAddress` to the IPv4 address the scanner has to use. In Kubernetes that is the address of a load balancer or node, not of the pod.
2. Start the station.
3. On the scanner's web page, set the button to **Scan to PC** and select **Scankastl**. The entry appears only while the station is running.

## Backup

Everything is in `/data`. Stop the station before copying it. Documents are deleted automatically, so download what you want to keep.
