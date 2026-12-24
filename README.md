![Peloton To Garmin Banner](/images/logo/readme_banner.png?raw=true "Peloton to Garmin Banner")
[![GitHub license](https://img.shields.io/github/license/philosowaffle/peloton-to-garmin.svg)](https://github.com/philosowaffle/peloton-to-garmin/blob/master/LICENSE)
[![GitHub Release](https://img.shields.io/github/release/philosowaffle/peloton-to-garmin.svg?style=flat)]()
[![Github all releases](https://img.shields.io/github/downloads/philosowaffle/peloton-to-garmin/total.svg)](https://GitHub.com/philosowaffle/peloton-to-garmin/releases/)
# peloton-to-garmin
[![](https://img.shields.io/static/v1?label=Sponsor&message=%E2%9D%A4&logo=GitHub&color=%23fe8e86)](https://github.com/sponsors/philosowaffle)
<span class="badge-buymeacoffee"><a href="https://www.buymeacoffee.com/philosowaffle" title="Donate to this project using Buy Me A Coffee"><img src="https://img.shields.io/badge/buy%20me%20a%20coffee-donate-yellow.svg" alt="Buy Me A Coffee donate button" /></a></span>

**Peloton Tag:** _#PelotonToGarmin_

Sync your Peloton workouts to Garmin.

* Fetch latest workouts from Peloton
  * Bike, Tread, Rower, Meditation, Strength, Outdoor, and more
* Automatically upload your workout to Garmin
* Convert Peloton workouts to a variety of formats for offline backup
* Earn Badges and credit for Garmin Challenges
* Counts towards VO2 Max and Training Stress Scores
* Supports Garmin accounts protected by Two Step Verification
* Supports mapping Exercises from Strength workouts
* **Garmin Activity Enrichment** — automatically update Garmin activity names, descriptions, and fields with Peloton class info after sync
* **Garmin FIT Merge** — inject Peloton-only metrics (power, cadence, resistance, speed) directly into your Garmin watch-recorded FIT file, keeping your watch data authoritative while adding Peloton detail
* **Training Plan** — view your current fitness (CTL), fatigue (ATL), and form (TSB) scores calculated from your Peloton history, with daily workout intensity recommendations and suggested classes

Head on over to the [Wiki](https://philosowaffle.github.io/peloton-to-garmin) to get started!

![Example Cycling Workout](/images/example_cycle.png?raw=true "Example Cycling Workout")

## Quick Start with Docker Compose

The recommended way to run P2G is with the WebUI via Docker Compose. This gives you a browser-based UI to configure settings, trigger syncs, and view your training plan.

**1. Create a `p2g` group and add your user (Linux/macOS):**

```bash
sudo groupadd -g 1015 p2g
sudo usermod -aG p2g $USER
# Log out and back in for the group change to take effect
```

**2. Create the directory structure:**

```bash
mkdir -p p2g/config/api p2g/config/webui p2g/data p2g/output
cd p2g
```

**3. Create `docker-compose.yaml`:**

```yaml
services:
  p2g-api:
    container_name: p2g-api
    image: ghcr.io/frizat82/peloton-to-garmin:api-stable
    user: :p2g
    environment:
      - TZ=America/Chicago        # set your local timezone
      - P2G_CONFIG_DIRECTORY=/app/config
    # ports:
    #   - 8001:8080               # optional: expose API directly
    volumes:
      - ./config/api/:/app/config
      - ./data:/app/data          # persists settings across restarts
      - ./output:/app/output      # generated workout files and logs
    healthcheck:
      test: ["CMD", "curl", "-f", "http://localhost:8080/health"]
      interval: 30s
      timeout: 10s
      start_period: 40s
      retries: 3

  p2g-webui:
    container_name: p2g-webui
    image: ghcr.io/frizat82/peloton-to-garmin:webui-stable
    user: :p2g
    ports:
      - 8002:8080
    environment:
      - TZ=America/Chicago
      - P2G_CONFIG_DIRECTORY=/app/config
      - P2G_Api__HostUrl=http://p2g-api:8080
    volumes:
      - ./config/webui:/app/config
    depends_on:
      p2g-api:
        condition: service_healthy
    healthcheck:
      test: ["CMD", "curl", "-f", "http://localhost:8080/health"]
      interval: 30s
      timeout: 10s
      start_period: 40s
      retries: 3

```

> **Image tags:** `*-stable` only updates when a release is cut (recommended for production). `*-latest` tracks every merge to master.

**4. Start P2G:**

```bash
docker compose up -d
```

Then open `http://localhost:8002` in your browser to configure your Peloton and Garmin credentials and start syncing.

> **Note:** The WebUI deployment method stores credentials encrypted at rest. See the [Warnings](#warnings) section below for the Console/headless deployment caveat.

## Key Environment Variables

Configuration can be passed as environment variables using the `P2G_` prefix with `__` as the section separator.

When you run the API and WebUI, `P2G_FORMAT__*` and `P2G_NOTIFICATIONS__*` variables override the values saved in the WebUI Settings page. The Settings page shows those settings as read-only and names the variable that sets them. Only top-level settings can be overridden this way. Nested keys such as `P2G_FORMAT__CYCLING__PREFERREDLAPTYPE`, and values that aren't valid, are ignored with a warning in the API log.

| Variable | Default | Description |
|---|---|---|
| `P2G_PELOTON__EMAIL` | — | Peloton account email |
| `P2G_PELOTON__PASSWORD` | — | Peloton account password |
| `P2G_PELOTON__NUMWORKOUTSTODOWNLOAD` | `5` | Number of recent workouts to check each sync |
| `P2G_GARMIN__EMAIL` | — | Garmin Connect email |
| `P2G_GARMIN__PASSWORD` | — | Garmin Connect password |
| `P2G_GARMIN__UPLOAD` | `false` | Enable uploading to Garmin Connect |
| `P2G_FORMAT__FIT` | `false` | Convert workouts to FIT format |
| `P2G_FORMAT__TCX` | `false` | Convert workouts to TCX format |
| `P2G_FORMAT__INCLUDETIMEINPOWERZONES` | `false` | Embed Peloton power zone durations in FIT file (cycling only). Leave `false` to let Garmin calculate zones from your Garmin FTP. |
| `P2G_FORMAT__INCLUDETIMEINHRZONES` | `false` | Embed Peloton HR zone durations in FIT file. Leave `false` to let Garmin calculate zones from your Max HR setting. |
| `P2G_APP__ENABLEPOLLING` | `false` | Enable automatic background syncing |
| `P2G_APP__POLLINGINTERVALSECONDS` | `86400` | How often to sync (seconds) |
| `P2G_NOTIFICATIONS__DISCORDWEBHOOKURL` | — | Discord webhook URL for sync notifications. If unset, notifications are disabled. |
| `P2G_NOTIFICATIONS__NOTIFYONSUCCESS` | `false` | Set to `true` to also receive a Discord message on successful syncs. Failures always notify when a webhook is configured. |
| `P2G_NOTIFICATIONS__NOTIFYAFTERQUIETDAYS` | `5` | Send one Discord warning when no new workout has synced for this many days. `0` turns it off. |

Full configuration reference: [Wiki](https://philosowaffle.github.io/peloton-to-garmin)

## Local Development

Both the **API** and **WebUI** must run together — the WebUI is a Blazor frontend that calls the API for all data.

### Docker Compose (quickest)

The easiest way to run locally is with the pre-built images from GHCR. See the [Quick Start with Docker Compose](#quick-start-with-docker-compose) section above — just run `docker compose up -d` and open `http://localhost:8002`.

A sample compose file and config templates are also available under `docker/webui/`.

### VS Code

**Ports:** API on `http://localhost:8031`, WebUI on `http://localhost:8041`

Use the compound launch configuration **`Api + WebUI`** (defined in `.vscode/launch.json`) to start both services in one step:

1. Open the Run & Debug panel (`Ctrl+Shift+D`)
2. Select **`Api + WebUI`** from the dropdown
3. Press **Start** (F5)
4. Open `http://localhost:8041` in your browser

### Command line

Run each in a separate terminal:

```bash
# Terminal 1 — API
dotnet run --project src/Api/Api.csproj --no-launch-profile

# Terminal 2 — WebUI
dotnet run --project src/WebUI/WebUI.csproj --no-launch-profile
```

Then open `http://localhost:8041`.

## Contributors

Special thanks to all the [contributors](https://github.com/philosowaffle/peloton-to-garmin/graphs/contributors) who have helped improve this project!

If you're interested in contributing to P2G, [start here](https://philosowaffle.github.io/peloton-to-garmin/latest/contributing/).

## Warnings

⚠️ WARNING!!! For the Console or Docker Headless deployments your username and password for Peloton and Garmin Connect are stored in clear text, WHICH IS NOT SECURE. If you have concerns about storing your credentials in an unsecure file, do not use this option.

This warning does not apply to the Docker WebUI deployment, which stores credentials encrypted at rest.

## Donate
<a href="https://www.buymeacoffee.com/philosowaffle" target="_blank"><img src="https://www.buymeacoffee.com/assets/img/custom_images/black_img.png" alt="Buy Me A Coffee" style="height: 41px !important;width: 174px !important;box-shadow: 0px 3px 2px 0px rgba(190, 190, 190, 0.5) !important;-webkit-box-shadow: 0px 3px 2px 0px rgba(190, 190, 190, 0.5) !important;" ></a>
