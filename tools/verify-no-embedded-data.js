// 公开前自检（二进制版）：确认 exe 里没有嵌入任何账号数据。
//
// 做法：先从本机凭据里动态取出真实 uid / uin / 令牌片段（不写死任何值，
// 避免本文件自己成为泄漏源），再拿这些真实值去 exe 二进制里搜。
// 搜不到 = 账号不是内置的，是运行时从磁盘读的。
//
// 用法：node tools/verify-no-embedded-data.js [exe路径]
const fs = require("fs");
const path = require("path");
const os = require("os");

const EXE = process.argv[2] || path.resolve(__dirname, "..", "bin", "WbExtract.exe");
const VAULT = path.join(os.homedir(), ".dsh", "workbuddy-vault");

if (!fs.existsSync(EXE)) {
  console.error("找不到 exe：" + EXE);
  process.exit(2);
}

const buf = fs.readFileSync(EXE);
const findAscii = (s) => buf.indexOf(Buffer.from(s, "latin1"));
const findUtf16 = (s) => buf.indexOf(Buffer.from(s, "utf16le"));
const found = (s) => findAscii(s) >= 0 || findUtf16(s) >= 0;

// ---- 从本机凭据动态收集真实值 ----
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
walk(VAULT, files);

const uids = new Set();
const uins = new Set();
const tokenHeads = new Set();

for (const f of files) {
  let j;
  try { j = JSON.parse(fs.readFileSync(f, "utf8")); } catch { continue; }
  const acct = j.account || {};
  const auth = j.auth || {};
  if (acct.uid) uids.add(String(acct.uid).slice(0, 8));
  if (acct.uin) uins.add(String(acct.uin));
  const t = auth.accessToken;
  if (t && t.length > 40) tokenHeads.add(String(t).slice(0, 40));
}

console.log("exe      : " + EXE);
console.log("大小     : " + buf.length + " 字节");
console.log("凭据目录 : " + VAULT + "（" + files.length + " 个 json）");
console.log("");

let leaked = 0;

console.log("=== 真实 uid 前 8 位（" + uids.size + " 个）===");
for (const u of uids) {
  const hit = found(u);
  console.log("  " + u.padEnd(12) + (hit ? "找到了！" : "无"));
  if (hit) leaked++;
}

console.log("\n=== 真实 uin（" + uins.size + " 个）===");
for (const n of uins) {
  const hit = found(n);
  console.log("  " + n.padEnd(14) + (hit ? "找到了！" : "无"));
  if (hit) leaked++;
}

console.log("\n=== 令牌片段（" + tokenHeads.size + " 个）===");
for (const t of tokenHeads) {
  const hit = found(t);
  console.log("  " + t.slice(0, 24) + "…  " + (hit ? "找到了！" : "无"));
  if (hit) leaked++;
}

console.log("\n=== 对照组（代码常量，应该存在）===");
console.log("  /v2/accounts   " + (found("/v2/accounts") ? "有 ✓" : "无 ✗"));
console.log("  WB-AAD         " + (found("WB-AAD") ? "有 ✓" : "无 ✗"));

console.log("\n=== 结论 ===");
if (leaked === 0) {
  console.log("exe 里没有任何账号数据。界面上的账号是运行时从磁盘凭据读出来的。");
} else {
  console.log("发现 " + leaked + " 处账号数据被嵌进 exe，需要排查。");
  process.exitCode = 1;
}
