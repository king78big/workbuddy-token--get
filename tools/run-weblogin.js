// 在不受 DSH 沙箱与本机 NO_PROXY 环境变量冲突影响的前提下，跑一次 --weblogin 通道，
// 把 stdout/stderr 落盘，供后续判断网页登录到底停在哪一步。
const cp = require("child_process");
const fs = require("fs");
const path = require("path");

const wd = "C:\\Users\\king1337\\wbprobe\\WebUI";
const exe = path.join(wd, "WorkBuddy 账号提取器.exe");
const wait = process.argv[2] || "45";

// 修掉 NO_PROXY/no_proxy 重名：Windows 环境变量大小写不敏感，node 的 env 对象是普通对象，
// 这里显式只留一份，避免子进程里 ProcessStartInfo 构造时再炸。
const env = {};
for (const k of Object.keys(process.env)) {
  if (k.toUpperCase() === "NO_PROXY") {
    if (!env.NO_PROXY) env.NO_PROXY = process.env[k];
    continue;
  }
  env[k] = process.env[k];
}

const out = fs.openSync(path.join(wd, "wl-out.txt"), "w");
const err = fs.openSync(path.join(wd, "wl-err.txt"), "w");

const child = cp.spawn(exe, ["--weblogin", "--wait", wait], {
  cwd: wd,
  env,
  stdio: ["ignore", out, err],
  detached: true,
});
child.unref();
console.log("pid=" + child.pid + " wait=" + wait);
