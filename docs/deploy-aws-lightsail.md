# Deploying Pinmeld on AWS Lightsail (~$7/month)

This guide runs Pinmeld on a single Lightsail instance:
- **HTTPS:** automatic, through Caddy and Let's Encrypt.
- **Database:** a SQLite file on the instance's SSD.
- **Backup:** to S3 through [Litestream](https://litestream.io), uploading changes every 15 minutes, with 7 days of point-in-time history. Change how often with `LITESTREAM_SYNC_INTERVAL` in `.env`: more often loses less if the disk dies, but each upload is a billed S3 request.

```
            Internet
               │ :443
        ┌──────▼──────┐   Lightsail instance (1 GB, 40 GB SSD)
        │    Caddy    │   automatic HTTPS
        └──────┬──────┘
        ┌──────▼──────┐        ┌────────────┐
        │  Pinmeld   │──────▶ │ pinmeld.db│ (SQLite, WAL)
        │   server    │        └─────┬──────┘
        └─────────────┘              │ streamed changes
                              ┌──────▼──────┐        ┌───────────┐
                              │ Litestream  │──────▶ │  S3 bucket │
                              └─────────────┘        └───────────┘
```

## Cost

| Item | Monthly |
|---|---|
| Lightsail Linux, 1 GB plan (includes a static IPv4 address and at least 1 TB of transfer) | ~$7.00 |
| S3 backups (a few hundred MB plus requests, and a few KB of keys) | < $0.10 |
| Domain name | ~$1 (varies) |

Check current prices at <https://aws.amazon.com/lightsail/pricing/>. The $5 plan (512 MB) is too small: the system and Docker use most of its memory, it swaps constantly, and it runs out of CPU credits, which can take the site down during updates.

## 1. Create the S3 backup bucket and credentials

This is the default setup (`LITESTREAM_AUTH=keys`): an S3 bucket, and an access key that can only reach that bucket. To avoid storing a key on the server, see [Keyless backups](#keyless-backups-optional) instead, and skip this step.

1. **Create the buckets.** In the S3 console, create a bucket such as `acme-pinmeld-backups` for the database, in the same region you'll use for Lightsail, and a second one such as `acme-pinmeld-keys` for the server's [keys](#keys). Keep **Block all public access** on for both.
2. **Create a policy.** In IAM → Policies → Create policy → JSON, paste [`deploy/lightsail/iam-policy.json`](../deploy/lightsail/iam-policy.json), replacing `YOUR-PINMELD-BACKUPS` and `YOUR-PINMELD-KEYS` with your bucket names. Name it `pinmeld-litestream`.
3. **Create a user.** In IAM → Users → Create user, name it `pinmeld-litestream` with no console access, and attach only that policy.
4. **Create an access key.** On that user, go to Security credentials → Create access key and choose "Application running outside AWS". Save both values; you'll need them in step 5.
5. **Clean up old backup files.** Litestream deletes snapshots older than 7 days itself, but not the smaller backup files between them, so the bucket grows by a few MB a day without this. With your own AWS credentials (the `pinmeld-litestream` key isn't allowed), apply [`deploy/lightsail/s3-lifecycle.json`](../deploy/lightsail/s3-lifecycle.json):

   ```bash
   aws s3api put-bucket-lifecycle-configuration --bucket acme-pinmeld-backups \
     --lifecycle-configuration file://deploy/lightsail/s3-lifecycle.json
   ```

   It deletes backup files 8 days after they're written, once the oldest snapshot no longer needs them. Uploaded recordings and pictures (`media/`) are never removed by it; delete those on the Storage page. It also clears unfinished uploads and, if the bucket keeps versions, versions of files that were deleted. The command replaces any lifecycle rules the bucket already has, so add your own rules to the file first. In the console the same rules go under the bucket's Management tab → Lifecycle rules.

The key can read and write the backups bucket, and only upload to the keys bucket: it can't read the keys back. If the server is ever compromised, nothing else in your AWS account is exposed.

## 2. Create the Google sign-in client

Pinmeld never stores passwords; everyone signs in through single sign-on. This step sets up Google. To use JumpCloud, Okta, Entra ID or another OpenID Connect provider instead of (or as well as) Google, follow [sso-oidc.md](sso-oidc.md) and set the `OIDC_*` values in step 5.

1. **Create or choose a project** in [Google Cloud Console](https://console.cloud.google.com/).
2. **Set up the consent screen.** Go to APIs & Services → OAuth consent screen (Google Auth Platform → Branding/Audience):
   - **Audience:** choose **Internal** if everyone uses your Google Workspace domain, or **External** for anyone with a Google account.
   - **Scopes:** add only `openid`, `email` and `profile`. These are non-sensitive, so no Google verification review is needed.
   - **Publishing status:** for **External**, set it to **In production**. In "Testing", only the test users you list can sign in.
3. **Create the client.** Go to APIs & Services → Credentials → **Create credentials → OAuth client ID**:
   - **Application type:** **Web application**.
   - **Authorised redirect URI:** `https://pinmeld.example.com/auth/callback/google`, using your domain.
4. **Save the credentials.** Copy the **Client ID** and **Client secret**; they go into `.env` in step 5.

## 3. Create the Lightsail instance

1. **Create the instance.** Lightsail → Create instance → Linux/Unix → **OS only → Ubuntu 24.04 LTS**, and choose the **$7 (1 GB)** plan.
2. **Attach a static IP.** In Networking → Create static IP, attach it to the instance. A static IP is free while attached.
3. **Open the firewall.** In the instance's Networking tab, under the IPv4 firewall, add **HTTPS (443)**. **SSH (22)** and **HTTP (80)** are open by default. Caddy needs port 80 for Let's Encrypt validation and HTTP→HTTPS redirects.
4. **Turn on snapshots.** In the instance's Snapshots tab, turn on **automatic snapshots**. They cost a few cents a month and act as a second safety net.
5. **Point DNS at the server.** At your DNS provider, create an `A` record for `pinmeld.example.com` pointing at the static IP. If the DNS provider is Cloudflare, turn its proxy off ("DNS only"), so Caddy can get its certificate.

## 4. Publish the server image

Images are built by GitHub Actions, not on the instance, which doesn't have the RAM to compile .NET.

```bash
git tag v0.1.0
git push origin v0.1.0
```

The **Release image** workflow pushes `ghcr.io/<owner>/pinmeld-server:0.1.0` and `:latest`, for both amd64 and arm64.

> GitHub creates new container packages as **private**. Either make the package public (GitHub → your profile → Packages → pinmeld-server → Package settings → Change visibility), or run `docker login ghcr.io` on the instance with a token that has the `read:packages` scope.

## 5. Install on the instance

SSH in from the Lightsail console's "Connect using SSH", or with your key. Then:

```bash
curl -fsSLO https://raw.githubusercontent.com/<owner>/pinmeld/main/deploy/lightsail/bootstrap.sh
less bootstrap.sh                                   # review it
sudo PINMELD_REPO_RAW=https://raw.githubusercontent.com/<owner>/pinmeld/main bash bootstrap.sh
exit                                                # log back in so the docker group membership applies
```

The script adds a 1 GB swap file, installs Docker, turns on automatic security updates, and puts the deployment files in `/opt/pinmeld`.

Next, edit the configuration:

```bash
cd /opt/pinmeld
nano .env
```

| Variable | Example |
|---|---|
| `PINMELD_IMAGE` | `ghcr.io/<owner>/pinmeld-server:0.1.0` (pin a version; `latest` works but makes updates less predictable) |
| `PINMELD_DOMAIN` | `pinmeld.example.com` |
| `ACME_EMAIL` | your email address, for certificate expiry notices |
| `LITESTREAM_BUCKET` | `acme-pinmeld-backups` |
| `KEYS_BACKUP_BUCKET` | `acme-pinmeld-keys` |
| `AWS_REGION` | `us-east-1` |
| `LITESTREAM_AUTH` | `keys` (default), or `instance` for [keyless backups](#keyless-backups-optional) |
| `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` | from step 1 (leave empty with `LITESTREAM_AUTH=instance`) |
| `GOOGLE_CLIENT_ID` / `GOOGLE_CLIENT_SECRET` | from step 2 (leave empty if you only use an OIDC provider) |
| `OIDC_*` | optional: your OIDC provider, see [sso-oidc.md](sso-oidc.md) |
| `PINMELD_BOOTSTRAP_ADMINS` | the email address you sign in with. It becomes an instance administrator on first sign-in. |
| `PINMELD_EXTENSION_REDIRECT_URIS` | leave empty. The official extension is always allowed; this is only for builds with a different extension ID. |

Then start the stack:

```bash
docker compose up -d
docker compose ps
curl -fsS https://pinmeld.example.com/health/ready     # → Healthy
```

Open `https://pinmeld.example.com/auth/login` and sign in with the bootstrap admin account. Then create your organisation and invite people with the API (`POST /api/orgs`, `POST /api/orgs/{id}/invitations`). A web UI for this comes with the viewer.

On first start, the services run in this order:
1. `volume-init` sets permissions on the data volume.
2. `restore` finds no backup and exits cleanly.
3. The server creates a new database.
4. Litestream starts streaming it to S3, and `keys-backup` uploads the new keys to the keys bucket.

## Diagrams

AI assistants connected over MCP find out which of a doc's mermaid diagrams can't be drawn: `create_doc`, `edit_doc`
and `read_doc` say so, with the doc line. The server checks them itself, with mermaid's own parser in an embedded
JavaScript engine (V8, through ClearScript), so there's nothing extra to run. It reads diagrams without drawing them,
so it can miss the rare mistake that only drawing would show.

**Memory.** The engine is loaded on the first check and closed after three quiet minutes: about 115 MB while it's
loaded, nothing otherwise. Its JavaScript heap is capped, and a check that runs too long or uses too much is
stopped, so the server carries on without diagram checks for that call. To turn it off, add
`PINMELD_DIAGRAMS_CHECK=false` to `.env`.

**Seeing diagrams.** The server doesn't draw diagrams. `read_doc` and `create_doc` give the doc's address, and
`?diagram=2` opens it at its second diagram; an assistant with a browser it can take screenshots in, such as the
Pinmeld review plugin's, can look at it there. People download diagrams as PNG, animated GIF or SVG with the buttons
on each one.

## Site maps on the server

Site maps normally run in someone's browser, through the extension. They can also run on the server, from a button or
on a schedule, signing in to the site with a test account or a sign-in header. A crawler (headless Chromium, in the same
image as the server) does that, in a container of its own that docker compose starts with the rest. There's nothing to
set up: the server makes the key the crawler signs in with, in a volume only the two share. Site maps' switch in
Admin → Features turns server runs off with the rest of site maps.

**What it may crawl.** The crawler opens pages that run the sites' own code, so it's kept apart from everything else:

- Its container has no access to the database, the keys or the server's files. It reaches the server only over the
  Docker network, with the key, and drops its root rights (and the key) before Chromium starts.
- Every request a page makes goes through its filter, which refuses private, loopback and link-local addresses (the
  server, the host, the cloud's metadata service) and ports other than 80 and 443.
- It only crawls sites that prove they want it: the site serves `/.well-known/pinmeld.txt` with the line the map's
  **On the server** dialog shows. Pinmeld's own hosted sites don't need the file.
- Sign-in details are kept encrypted with the server's keys and sent to the crawler only for the run.

**Memory.** Idle, the crawler is a Node process of about 60 MB, waiting for work. During a run Chromium uses 200–400 MB; its container is capped
at 450 MB (700 MB with swap), and runs take one page at a time. On the 1 GB plan the server is pushed partly into swap
while a run goes, so schedule runs for quiet hours. A page that uses too much memory crashes on its own and is noted
in the run; the crawler carries on with the next.

**Image size.** Chromium makes the image about 1.6 GB (363 MB before). Pulls on update take longer; the disk has room.

## Running it as a public demo

`PINMELD_DEMO=true` in `.env` turns the server into a public demo, as on demo.pinmeld.online. Then:

- **Anyone can sign in** with a verified Google account, no invitation needed. They join the "Pinmeld demo" organisation
  as Commenters, in the "Demo visitors" team, which can comment in the "Pinmeld tour" product.
- **Everyone is a guest.** A visitor's Google name and picture aren't kept: they appear as "Guest 48213" (the same
  number every time), can't choose a name, and see no email addresses in member, team or access lists. Their email
  is still stored, for sign-in and for dealing with abuse. Administrators see names and emails as usual.
- **No emails**: notification emails are never sent, whatever an organisation's integrations say.
- **Comments only go on the practice pages**: `PINMELD_DEMO_PRACTICE_PAGES`, comma-separated URL prefixes (default
  `https://pinmeld.online/try/`, the tutorial page). On other sites the extension shows comments but offers no tools.
- **No uploads or freehand drawing.** Screenshots and page details, AI assistants (MCP), issue trackers, share links
  and hosted sites are turned off, whatever the Admin panel says. Pictures on boards, link previews and pictures in
  docs (`![](…)`) are refused too.
- **Links to other websites are refused** in the same places: full addresses, `www.…`, bare domains such as
  `example.com`, and email addresses. Links to the practice pages' sites and `Pinmeld__Demo__AllowedLinkHosts`
  (default `pinmeld.online`, with its subdomains) are fine.
- **Some words are refused** in comments, replies, names, doc titles and live edits to docs, kanbans and boards. The
  list is [dsojevic/profanity-list](https://github.com/dsojevic/profanity-list) (MIT), bundled with the server.
  `Pinmeld__Demo__MinSeverity` (default 2, so "hell" and "damn" pass), `Pinmeld__Demo__AllowedWords` and
  `Pinmeld__Demo__ExtraBlockedWords` tune it. A live edit that adds a blocked word is never stored or sent to
  anyone; the editor that sent it asks its user to reload.
- **Daily limits per person**: `Pinmeld__Demo__CommentsPerDay` (20), `RepliesPerDay` (40), `DocsPerDay` (5) and
  `DocEditsPerDay` (4000 live edits; the editor sends about four a second while typing). And for everyone together,
  so a crowd or someone with many accounts can't flood it: `TotalCommentsPerDay` (500), `TotalRepliesPerDay` (1000),
  `TotalDocsPerDay` (100).
- **A daily reset** at `PINMELD_DEMO_RESET_AT_UTC` (HH:mm, default 00:00) wipes the demo organisation (comments,
  docs, kanbans, boards and their files) and puts the sample comments, docs and kanban back. Everyone stays a member,
  and the limits start again. The reset also deletes visitors who haven't signed in for
  `Pinmeld__Demo__ForgetVisitorsAfterDays` (30), and audit entries older than `Pinmeld__Demo__KeepAuditDays` (30).
  An instance administrator can reset it now with `POST /api/admin/demo/reset`. A reset that fails is tried again after
  1, 5 and 15 minutes, and a demo that's only partly built is built again when the server starts.
- **Privacy**: the site's [privacy policy](https://pinmeld.online/privacy.html#demo) describes the demo; keep it in
  step if you change these settings (and with Litestream's backup retention, 8 days).

Instance administrators (`PINMELD_BOOTSTRAP_ADMINS`) aren't limited by any of this. Everything is in the database,
so anything outside the demo organisation is kept, but treat the whole server as disposable: don't run a demo on a
server that holds real work.

## Keyless backups (optional)

Lightsail instances can't have IAM roles, so by default Litestream uses an access key. Instead, you can back up to a **Lightsail bucket** and attach the instance to it ("resource access"). The instance then gets short-lived credentials automatically, and no key is stored on the server.

Trade-offs compared with the default:
- **Cost:** the smallest Lightsail bucket plan is about $1/month per bucket, compared with a few cents for S3.
- **Scope:** an attached instance gets full access to its buckets, while the default IAM policy only allows reading, writing and deleting objects, and only uploading keys. So in this mode, the instance can read the keys bucket too: the keys are still kept apart from the database backup, but not out of the server's reach. Use the buckets for Pinmeld only.

Setup:
1. **Create the buckets.** Lightsail → Storage → Create bucket, in the **same region** as the instance, on the smallest plan: one for the database, and one for the [keys](#keys). Leave them private.
2. **Attach the instance** to both. In each bucket's Permissions tab, under Resource access, choose **Attach instance** and pick your Pinmeld instance.
3. **Configure `.env`.** Set `LITESTREAM_BUCKET` and `KEYS_BACKUP_BUCKET` to the buckets' names, `AWS_REGION` to their region, `LITESTREAM_AUTH=instance`, and leave `AWS_ACCESS_KEY_ID` and `AWS_SECRET_ACCESS_KEY` empty.

Then continue with step 5 as usual. To check that it works, run `docker compose logs --tail=50 litestream` and look for errors. The `litestream`, `restore`, `keys-backup` and `keys-restore` containers use host networking in this mode, so they can reach the instance metadata service.

Lightsail buckets don't take S3 lifecycle rules, so the cleanup in [step 1](#1-create-the-s3-backup-bucket-and-credentials) isn't available here: hourly backup files older than the snapshots stay until you delete them (everything under `pinmeld.db/0001/` older than 8 days can go).

To switch an existing install, set `LITESTREAM_AUTH` and run `docker compose up -d`. A new bucket starts empty, so Litestream writes a fresh full snapshot to it; the old bucket's history isn't copied over.

## Operations

### Updating
```bash
cd /opt/pinmeld
sed -i 's#pinmeld-server:.*#pinmeld-server:0.2.0#' .env
docker compose pull && docker compose up -d
```
Expect a few seconds of downtime while the server restarts. Database migrations run automatically on startup.

**New deployment files.** `docker compose pull` only updates images. When a release changes the files in `deploy/lightsail` (the [keys backup](#keys) added `keys-backup.sh` and new services), download them again and compare `.env` with `.env.example`:
```bash
cd /opt/pinmeld
for f in docker-compose.yml litestream-auth.keys.yml litestream-auth.instance.yml litestream.yml keys-backup.sh Caddyfile; do
  curl -fsSL "https://raw.githubusercontent.com/<owner>/pinmeld/main/deploy/lightsail/$f" -o "$f"
done
docker compose up -d
```
For the keys backup on an existing install: create the keys bucket and add its statement to the IAM policy as in [step 1](#1-create-the-s3-backup-bucket-and-credentials) (or attach the instance to a second Lightsail bucket in keyless mode), then set `KEYS_BACKUP_BUCKET` in `.env` before `docker compose up -d`.

### Checking backups
```bash
docker compose logs --tail=50 litestream
# Dry-run a restore from S3 into a scratch path (doesn't touch the live database):
docker compose run --rm restore restore -dry-run -o /tmp/check.db /data/pinmeld.db
```
Also check the S3 console: objects under `pinmeld.db/` should keep updating as people use the app.

For the keys, `docker compose logs keys-backup` should show "keys backed up", and the keys bucket should have files under `keys/`. They only change when the server makes a new key, every few months.

### Restoring
**The instance was lost or rebuilt.** Create a new instance, then repeat steps 3 and 5 with the same `.env`, but before `docker compose up -d`, put the keys back:

```bash
cd /opt/pinmeld
docker compose run --rm -e AWS_ACCESS_KEY_ID=<yours> -e AWS_SECRET_ACCESS_KEY=<yours> keys-restore
docker compose up -d
```

Use your own AWS credentials (any that can read the keys bucket), not the server's: its key can only upload there. In keyless mode, leave out the `-e` options: the attached instance can read the bucket. Then on first start, `restore` pulls the latest database from S3 automatically, because the new volume is empty, and the server finds its old keys, so sessions, sign-in providers added on the Admin page and integrations all keep working.

If you already started the server before restoring the keys, stop it first (`docker compose stop server`), run `keys-restore`, then `docker compose up -d`.

**Rolling back to a point in time**, for example after a bad change:
```bash
cd /opt/pinmeld
docker compose stop server litestream
docker compose run --rm restore restore -o /data/restored.db -timestamp 2026-11-18T09:00:00Z /data/pinmeld.db
# Check restored.db, then swap it in:
docker compose run --rm --entrypoint sh restore -c 'cd /data && mv pinmeld.db pinmeld.db.bad && rm -f pinmeld.db-wal pinmeld.db-shm && mv restored.db pinmeld.db'
docker compose up -d
```

> Never copy `pinmeld.db` with `cp` while the server is running; the copy can be inconsistent. Use Litestream, or `sqlite3 pinmeld.db "VACUUM INTO 'copy.db'"`.

### Locked out?
If no instance administrator can sign in, add an email address that can sign in to `PINMELD_BOOTSTRAP_ADMINS` in `.env` and run `docker compose up -d`. That account becomes an administrator on its next sign-in.

### Keys
`/data/keys` holds the token-signing keys and the keys that encrypt secrets: sessions, and the secrets saved in the database, such as the client secrets of sign-in providers added on the Admin page and integrations' tokens. They are created on first start.

They aren't in the database backup, so a stolen backup doesn't give away those secrets. Instead, `keys-backup` uploads them to their own bucket (`KEYS_BACKUP_BUCKET`) when it starts and whenever they change, checking hourly. The server's AWS key can only upload there, not read, so the keys can't be fetched with it either. To restore them, see [Restoring](#restoring).

If they're lost, for example when you restore the database without them or `KEYS_BACKUP_BUCKET` isn't set, comments, docs and accounts are all still there, but:

- everyone signs in again;
- sign-in providers added under **Admin → Sign-in providers** are taken off the sign-in page until an administrator enters their client secret again (the page marks them, and the server log names them). Providers in `.env` aren't affected;
- integrations' saved secrets can't be read either, so set them up again.

Without a keys bucket, you can copy `/data/keys` somewhere safe yourself instead (not next to the database backup), and put it back before starting a restored server.

### Watching memory
```bash
free -m
docker stats --no-stream
```
The crawler idles at about 60 MB and is capped at 450 MB during a run, see [Site maps on the server](#site-maps-on-the-server).
The server is capped at a 256 MB heap and a 576 MB container limit (the 128 MB above the heap is for the diagram check's engine), which leaves the 1 GB plan about 70 MB for everything else when the server is at its cap; it normally runs far below it. The server isn't allowed to swap (`memswap_limit`): under extreme load it's killed and restarts in about 10 seconds, rather than stalling for minutes while it swaps. If `docker compose ps` shows the server restarting with exit code 137 (killed for running out of memory), or swap use stays high, move to a larger plan: stop the stack (`docker compose stop`), take an instance snapshot, create a new instance from it on the larger plan, and move the static IP over.

### Monitoring
On the 2 GB plan, the `monitoring` profile adds Prometheus and Grafana with a Pinmeld dashboard. Grafana stays on `127.0.0.1:3000`, so reach it with `ssh -L 3000:localhost:3000`. Download its files and turn it on as in [docs/monitoring.md](monitoring.md#on-lightsail).

### Disk
Pinmeld stores only its database, which stays small. Check with `df -h /`; Docker images are the main use of disk, and `docker image prune` clears old ones.

## Limits of this setup
- **One instance.** SQLite allows one writer, so don't run two servers against the same database or the same Litestream bucket path.
- **Downtime during updates and instance maintenance.** It is usually seconds.
- **Data-loss window.** Up to the last 15 minutes of writes (`LITESTREAM_SYNC_INTERVAL`) can be lost if the instance's disk is lost; a normal restart or redeploy loses nothing. Lightsail snapshots add a daily fallback.
