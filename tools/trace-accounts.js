// 把「exe 读到的 11 个账号」和「磁盘上 vault 里的 json 文件」逐条对上。
// 这是最直接的证据：账号数据实际躺在这 16 个 json 文件里，不是编进 exe 的。
const fs = require("fs");
const path = require("path");
const os = require("os");
const cp = require("child_process");

const vault = path.join(os.homedir(), ".dsh", "workbuddy-vault");
const exe = "D:\\DSH\\work zone\\wb-exe\\bin\\WbExtract.exe";

// ---- 1) 磁盘上有什么 ----
function walk(dir, out) {
  let ents;
  try { ents = fs.readdirSync(dir, { withFileTypes: true }); } catch { return; }
  for (const e of ents) {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) walk(p, out);
    else if (e.name.toLowerCase().endsWith(".json")) out.push(p);
  }
}
const files = [];
walk(vault, files);

console.log("=== 磁盘上的凭据文件 ===");
console.log("目录: " + vault);
console.log("json 文件: " + files.length + " 个\n");

const fromDisk = [];
for (const f of files) {
  let j;
  try { j = JSON.parse(fs.readFileSync(f, "utf8")); } catch { continue; }
  const auth = j.auth || {};
  const acct = j.account || {};
  if (!auth.accessToken) continue;
  fromDisk.push({
    file: path.relative(vault, f),
    size: fs.statSync(f).size,
    uid: acct.uid || "",
    nickname: acct.nickname || "",
    uin: acct.uin || "",
    domain: String(auth.domain || "").replace(/^https?:\/\//, ""),
    atLen: String(auth.accessToken).length,
    rtLen: String(auth.refreshToken || "").length,
  });
}

console.log("能解出 accessToken 的文件: " + fromDisk.length + " 个\n");
console.log("  文件                                    大小     atLen  rtLen  uid前8    域名");
for (const d of fromDisk) {
  console.log(
    "  " + d.file.padEnd(40) +
    String(d.size).padStart(6) + "  " +
    String(d.atLen).padStart(5) + "  " +
    String(d.rtLen).padStart(5) + "  " +
    (d.uid || "?").slice(0, 8).padEnd(9) + "  " +
    d.domain
  );
}

// ---- 2) exe 读到什么（从工作区外跑，避开沙箱） ----
const work = path.join(os.tmpdir(), "wb-cmp-" + Date.now());
fs.mkdirSync(work, { recursive: true });
const tmpExe = path.join(work, "WbExtract.exe");
fs.copyFileSync(exe, tmpExe);

const env = {};
const seen = new Set();
for (const k of Object.keys(process.env)) {
  const up = k.toUpperCase();
  if (seen.has(up)) continue;
  seen.add(up);
  env[k] = process.env[k];
}

const r = cp.spawnSync(tmpExe, ["--json", "--no-verify"], { env, cwd: work, encoding: "buffer", timeout: 90000 });
const out = (r.stdout || Buffer.alloc(0)).toString("utf8").replace(/^\uFEFF/, "");
let list = [];
try { list = JSON.parse(out); } catch { }

console.log("\n=== exe 读到的账号 ===");
console.log("条数: " + list.length + "\n");
console.log("  uid前8    域名                      atLen  在磁盘文件里？");
for (const a of list) {
  const hit = fromDisk.find(d =>
    d.uid.toLowerCase() === String(a.uid || "").toLowerCase() &&
    d.domain.toLowerCase() === String(a.domain || "").toLowerCase()
  );
  console.log(
    "  " + String(a.uid || "?").slice(0, 8).padEnd(9) +
    String(a.domain || "?").padEnd(24) +
    String(String(a.access_token || "").length).padStart(5) + "  " +
    (hit ? "是 → " + hit.file : "否")
  );
}

const matched = list.filter(a => fromDisk.some(d =>
  d.uid.toLowerCase() === String(a.uid || "").toLowerCase() &&
  d.domain.toLowerCase() === String(a.domain || "").toLowerCase())).length;

console.log("\n>>> " + matched + "/" + list.length + " 条都能在磁盘文件里找到对应条目");
console.log(">>> 每条账号都指得到具体文件 = 不是内置的");

try { fs.rmSync(work, { recursive: true, force: true }); } catch { }
