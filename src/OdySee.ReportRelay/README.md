# OdySee report relay

A small [Cloudflare Worker](https://developers.cloudflare.com/workers/) that turns reports from the OdySee Hub (bug reports,
crash reports, game ratings) into GitHub issues, so people can report **without a GitHub account**. The GitHub token is a
Worker secret and never ships in the app.

- `POST /report` with `{ kind: "bug" | "crash" | "rating", title, body, attachments?: [{ name, contentType, data }] }` creates
  an issue with the label `bug`, `crash` or `compatibility` and answers `{ number, url }`.
- Attachments (a screenshot as JPEG/PNG, the anonymised log as text; at most 3, 2.5 MB each) are committed to the branch
  `report-files` under `reports/<date>/<id>/` and linked from the issue; screenshots show inline.
- Only OdySee clients (`User-Agent: OdySee/…`), 4 MB per request, 3 reports per minute per sender.
- `GET /` is a health check.

## Set it up (once, about 10 minutes)

You need a free Cloudflare account and Node.js (for `npx`).

1. **GitHub token**: <https://github.com/settings/personal-access-tokens/new> (fine-grained token)
   - Repository access: *Only select repositories* → `Pfahli/odysee`
   - Permissions → Repository: **Issues: Read and write**, **Contents: Read and write**
   - Expiration: up to a year (set a reminder to renew it).
   Keep the token secret: with Contents access it can write to the repository.
2. **Sign in to Cloudflare** from this folder (`src/OdySee.ReportRelay`):
   ```powershell
   npx wrangler login
   ```
3. **Deploy**:
   ```powershell
   npx wrangler deploy
   ```
   It prints the address, e.g. `https://odysee-report-relay.<your-subdomain>.workers.dev`.
4. **Store the token** (pasted when asked, never written into a file):
   ```powershell
   npx wrangler secret put GITHUB_TOKEN
   ```
5. **Check**: opening the address in a browser shows `{"ok":true,"service":"OdySee report relay"}`.
6. **Tell the app**: the address goes into `ReportRelay.DefaultUrl` in `src/OdySee.Hub/ReportRelay.cs` (every install),
   or for one PC into `ReportRelayUrl` in `%APPDATA%\OdySee\hub.json`. Without an address the app opens reports on GitHub
   in the browser (needs an account).

The rate limit uses the Workers rate limiting binding in `wrangler.toml`; if your account does not offer it, delete that block:
the relay works without it.

## Local checks

```powershell
node test.mjs           # checks with a fake GitHub (nothing is sent anywhere)
node test.mjs --serve   # the relay on http://localhost:8787 with a fake GitHub; point the app at it with ODYSEE_RELAY=http://localhost:8787
```

## Housekeeping

Reports are public issues; attachments stay in the `report-files` branch. Delete old folders there (or the whole branch: the
relay recreates it) when they are no longer needed.
