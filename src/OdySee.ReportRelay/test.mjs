// Local checks for the relay with a fake GitHub (no Cloudflare, no GitHub, nothing is sent anywhere).
//   node test.mjs           runs the checks
//   node test.mjs --serve   serves the relay on http://localhost:8787 (fake GitHub; what it would create is printed)
import worker from "./worker.js";
import http from "node:http";

const created = [];
let branchExists = false;
globalThis.fetch = async (url, opt = {}) => {
  const u = new URL(url), m = opt.method || "GET", path = u.pathname.replace(/^\/repos\/[^/]+\/[^/]+/, "");
  const ok = (obj, status = 200) => new Response(JSON.stringify(obj), { status, headers: { "Content-Type": "application/json" } });
  if (!u.hostname.endsWith("github.com")) throw new Error("unexpected host " + u.hostname);
  if (opt.headers?.Authorization !== "Bearer test-token") return ok({ message: "Bad credentials" }, 401);
  if (m === "GET" && path === "/git/ref/heads/report-files") return branchExists ? ok({ object: { sha: "b" } }) : ok({}, 404);
  if (m === "GET" && path === "") return ok({ default_branch: "main" });
  if (m === "GET" && path === "/git/ref/heads/main") return ok({ object: { sha: "abc" } });
  if (m === "POST" && path === "/git/refs") { branchExists = true; created.push({ branch: JSON.parse(opt.body).ref }); return ok({}, 201); }
  if (m === "PUT" && path.startsWith("/contents/")) { const b = JSON.parse(opt.body); created.push({ file: path.slice(10), bytes: Buffer.from(b.content, "base64").length }); return ok({}, 201); }
  if (m === "GET" && path.startsWith("/labels/")) return ok({}, 404);
  if (m === "POST" && path === "/labels") { created.push({ label: JSON.parse(opt.body).name }); return ok({}, 201); }
  if (m === "POST" && path === "/issues") { const b = JSON.parse(opt.body); created.push({ issue: b }); return ok({ number: 42, html_url: "https://github.com/Pfahli/odysee/issues/42" }, 201); }
  return ok({ message: "fake GitHub: " + m + " " + path }, 404);
};

const env = { GITHUB_TOKEN: "test-token", GITHUB_REPO: "Pfahli/odysee", FILES_BRANCH: "report-files" };
const call = (body, headers = {}) => worker.fetch(new Request("https://relay.test/report", {
  method: "POST", headers: { "User-Agent": "OdySee/0.5.1", "Content-Type": "application/json", ...headers }, body: typeof body === "string" ? body : JSON.stringify(body),
}), env);

if (process.argv.includes("--serve")) {
  http.createServer(async (req, res) => {
    const chunks = []; for await (const c of req) chunks.push(c);
    const r = await worker.fetch(new Request("http://localhost:8787" + req.url, { method: req.method, headers: req.headers, body: req.method === "POST" ? Buffer.concat(chunks) : undefined }), env);
    res.writeHead(r.status, { "Content-Type": "application/json" }); res.end(await r.text());
    while (created.length) console.log(JSON.stringify(created.shift(), (k, v) => (k === "body" && typeof v === "string" ? v.slice(0, 1500) : v), 1));
  }).listen(8787, () => console.log("relay on http://localhost:8787 (fake GitHub)"));
} else {
  const results = [];
  const check = async (name, res, want) => { const j = await res.json(); const pass = res.status === want; results.push(pass); console.log(`${pass ? "ok  " : "FAIL"} ${name}: ${res.status} ${JSON.stringify(j)}`); };
  const png = Buffer.from([0x89, 0x50, 0x4e, 0x47, 1, 2, 3]).toString("base64");
  await check("bug with screenshot and log", await call({ kind: "bug", title: "Bug: No 3D", body: "It stays flat.", attachments: [{ name: "screenshot.png", contentType: "image/png", data: png }, { name: "odysee-log.txt", contentType: "text/plain", data: Buffer.from("log line").toString("base64") }] }), 200);
  console.log("   created:", JSON.stringify(created.map(c => c.issue ? { issue: c.issue.title, labels: c.issue.labels, body: c.issue.body.slice(-260) } : c)));
  created.length = 0;
  await check("rating without files", await call({ kind: "rating", title: "RDR 2 with VK3D: 5/5", body: "Great depth." }), 200);
  await check("wrong client", await call({ kind: "bug", title: "x x x", body: "y" }, { "User-Agent": "curl/8" }), 403);
  await check("unknown kind", await call({ kind: "spam", title: "x x x", body: "y" }), 400);
  await check("executable attachment", await call({ kind: "bug", title: "x x x", body: "y", attachments: [{ name: "a.exe", contentType: "application/octet-stream", data: "AA==" }] }), 400);
  await check("not JSON", await call("hello"), 400);
  await check("text too long", await call({ kind: "bug", title: "x x x", body: "y".repeat(70000) }), 400);
  await check("health", await worker.fetch(new Request("https://relay.test/"), env), 200);
  console.log(results.every(Boolean) ? "\nall checks passed" : "\nSOME CHECKS FAILED");
  process.exit(results.every(Boolean) ? 0 : 1);
}
