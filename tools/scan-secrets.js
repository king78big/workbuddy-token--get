// 公开前的自检：确认源码与产物里没有任何真实账号数据。
// 规则全部是「形态判定」，不含任何具体 uid / 手机号 / 路径，避免本文件自己成为泄漏源。
const fs = require("fs");
const path = require("path");

const ROOT = path.resolve(__dirname, "..");
const SCAN_EXT = new Set([".cs", ".js", ".json", ".ps1", ".cmd", ".bat", ".md", ".txt", ".rsp", ".xml", ".xaml"]);

const PATTERNS = [
  { name: "JWT", re: /eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{20,}/ },
  { name: "UUID", re: /\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b/i },
  { name: "手机号", re: /\b1[3-9]\d{9}\b/ },
  { name: "uin(12位数字)", re: /\b\d{12}\b/ },
  { name: "用户主目录绝对路径", re: /[A-Z]:\\Users\\[^\\\s"]+/i },
  { name: "邮箱", re: /[a-z0-9._%+-]+@[a-z0-9.-]+\.[a-z]{2,}/i },
];

function walk(dir, out) {
  let ents;
  try { ents = fs.readdirSync(dir, { withFileTypes: true }); } catch { return; }
  for (const e of ents) {
    if (e.name === "node_modules" || e.name === ".git" || e.name === "bin" || e.name === "obj") continue;
    const p = path.join(dir, e.name);
    if (e.isDirectory()) walk(p, out);
    else if (SCAN_EXT.has(path.extname(e.name).toLowerCase())) out.push(p);
  }
}

const files = [];
walk(ROOT, files);

const hits = [];
for (const f of files) {
  let txt;
  try { txt = fs.readFileSync(f, "utf8"); } catch { continue; }
  const lines = txt.split(/\r?\n/);
  for (let i = 0; i < lines.length; i++) {
    for (const p of PATTERNS) {
      if (p.re.test(lines[i])) {
        hits.push({ file: path.relative(ROOT, f), line: i + 1, kind: p.name, text: lines[i].trim().slice(0, 120) });
      }
    }
  }
}

console.log("扫描 " + files.length + " 个文本文件");
if (hits.length === 0) console.log("命中 0 条 —— 源码里没有账号数据");
else {
  console.log("命中 " + hits.length + " 条：");
  for (const h of hits) console.log("  [" + h.kind + "] " + h.file + ":" + h.line + "  " + h.text);
}

const exe = path.join(ROOT, "bin", "WbExtract.exe");
if (fs.existsSync(exe)) {
  const s = fs.readFileSync(exe).toString("latin1");
  const jwt = /eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{20,}/.test(s);
  const uuid = /\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b/i.test(s);
  const phone = /\b1[3-9]\d{9}\b/.test(s);
  console.log("\nbin/WbExtract.exe  JWT=" + jwt + "  UUID=" + uuid + "  手机号=" + phone);
  if (jwt || uuid || phone) process.exitCode = 1;
}
if (hits.length > 0) process.exitCode = 1;
