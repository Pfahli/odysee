// OdySee report relay: a Cloudflare Worker that turns reports from the OdySee Hub into GitHub issues, so people can report
// bugs, crashes and ratings without a GitHub account. The GitHub token lives only here (a Worker secret), never in the app.
//
//   POST /report   { kind: "bug" | "crash" | "rating", title, body, attachments?: [{ name, contentType, data (base64) }] }
//               -> { number, url }   (the new issue)
//   GET  /         -> { ok: true }   (health check)
//
// Attachments (a screenshot, the anonymised log) are committed to the branch FILES_BRANCH (default "report-files") under
// reports/<date>/<id>/ and linked from the issue; images show inline. Limits: a few reports per minute per sender (rate
// limiting binding LIMITER, when configured), 4 MB per request, 3 attachments, OdySee clients only.
//
// Secrets / variables (see README.md): GITHUB_TOKEN (secret: fine-grained token with Issues and Contents read/write on the
// repository), GITHUB_REPO (default "Pfahli/odysee"), FILES_BRANCH (default "report-files").

const MAX_REQUEST = 4 * 1024 * 1024;
const MAX_BODY = 60000;
const MAX_FILES = 3;
const MAX_FILE = 2.5 * 1024 * 1024;
const KINDS = { bug: "bug", crash: "crash", rating: "compatibility" };
const TYPES = { "image/png": "png", "image/jpeg": "jpg", "text/plain": "txt" };

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (request.method === "GET" && url.pathname === "/") return json({ ok: true, service: "OdySee report relay" });
    if (url.pathname !== "/report") return json({ error: "not found" }, 404);
    if (request.method !== "POST") return json({ error: "use POST" }, 405);
    if (!(request.headers.get("User-Agent") || "").startsWith("OdySee/")) return json({ error: "unknown client" }, 403);
    if (Number(request.headers.get("Content-Length") || 0) > MAX_REQUEST) return json({ error: "report too large" }, 413);
    if (!env.GITHUB_TOKEN) return json({ error: "relay not configured" }, 503);

    if (env.LIMITER) {
      const ip = request.headers.get("CF-Connecting-IP") || "unknown";
      const { success } = await env.LIMITER.limit({ key: ip });
      if (!success) return json({ error: "too many reports, try again in a minute" }, 429);
    }

    let r;
    try { r = await request.json(); } catch { return json({ error: "not JSON" }, 400); }
    const problem = validate(r);
    if (problem) return json({ error: problem }, 400);

    const gh = github(env);
    try {
      let body = r.body.trim();
      const files = r.attachments || [];
      if (files.length) {
        const branch = env.FILES_BRANCH || "report-files";
        await ensureBranch(gh, branch);
        const id = crypto.randomUUID().slice(0, 8);
        const folder = `reports/${new Date().toISOString().slice(0, 10)}/${id}`;
        const links = [];
        for (const f of files) {
          const name = safeName(f.name, TYPES[f.contentType]);
          const path = `${folder}/${name}`;
          await gh(`/contents/${path}`, "PUT", { message: `Report attachment ${id}: ${name}`, content: f.data, branch });
          const raw = `https://raw.githubusercontent.com/${gh.repo}/${branch}/${path}`;
          const blob = `https://github.com/${gh.repo}/blob/${branch}/${path}`;
          links.push(f.contentType.startsWith("image/") ? `![${name}](${raw})` : `[${name}](${blob})`);
        }
        body += "\n\n### Attachments\n" + links.join("\n\n");
      }
      body += "\n\n<sub>Sent from OdySee through the report relay (no GitHub account needed).</sub>";
      await ensureLabel(gh, KINDS[r.kind]);
      const issue = await gh("/issues", "POST", { title: r.title.trim().slice(0, 200), body, labels: [KINDS[r.kind]] });
      return json({ number: issue.number, url: issue.html_url });
    } catch (e) {
      return json({ error: "GitHub: " + (e.message || e) }, 502);
    }
  },
};

function validate(r) {
  if (!r || typeof r !== "object") return "empty report";
  if (!KINDS[r.kind]) return "unknown kind";
  if (typeof r.title !== "string" || r.title.trim().length < 3) return "title missing";
  if (typeof r.body !== "string" || !r.body.trim()) return "text missing";
  if (r.body.length > MAX_BODY) return "text too long";
  if (r.attachments != null) {
    if (!Array.isArray(r.attachments) || r.attachments.length > MAX_FILES) return "too many attachments";
    for (const f of r.attachments) {
      if (!f || !TYPES[f.contentType] || typeof f.data !== "string") return "attachment type not allowed";
      if (!/^[A-Za-z0-9+/=\r\n]+$/.test(f.data)) return "attachment is not base64";
      if (f.data.length * 0.75 > MAX_FILE) return "attachment too large";
    }
  }
  return null;
}

function safeName(name, ext) {
  const base = String(name || "file").replace(/\.[^.]*$/, "").replace(/[^A-Za-z0-9_-]+/g, "-").slice(0, 40) || "file";
  return `${base}.${ext}`;
}

function github(env) {
  const repo = env.GITHUB_REPO || "Pfahli/odysee";
  const call = async (path, method = "GET", body) => {
    const res = await fetch(`https://api.github.com/repos/${repo}${path}`, {
      method,
      headers: {
        Authorization: `Bearer ${env.GITHUB_TOKEN}`,
        Accept: "application/vnd.github+json",
        "X-GitHub-Api-Version": "2022-11-28",
        "User-Agent": "odysee-report-relay",
        ...(body ? { "Content-Type": "application/json" } : {}),
      },
      body: body ? JSON.stringify(body) : undefined,
    });
    if (res.status === 404 && method === "GET") return null;
    if (!res.ok) throw new Error(`${res.status} ${(await res.text()).slice(0, 200)}`);
    return res.status === 204 ? null : res.json();
  };
  call.repo = repo;
  return call;
}

const LABEL_COLORS = { bug: "d73a4a", crash: "b60205", compatibility: "0e8a16" };

/** The issue label, created the first time (GitHub may drop labels that do not exist). */
async function ensureLabel(gh, name) {
  if (await gh(`/labels/${encodeURIComponent(name)}`)) return;
  try { await gh("/labels", "POST", { name, color: LABEL_COLORS[name] || "ededed" }); } catch { }   // created meanwhile: fine
}

/** The attachments branch: created from the default branch the first time. */
async function ensureBranch(gh, branch) {
  if (await gh(`/git/ref/heads/${branch}`)) return;
  const info = await gh("");
  const head = await gh(`/git/ref/heads/${info.default_branch}`);
  await gh("/git/refs", "POST", { ref: `refs/heads/${branch}`, sha: head.object.sha });
}

function json(obj, status = 200) {
  return new Response(JSON.stringify(obj), { status, headers: { "Content-Type": "application/json" } });
}
