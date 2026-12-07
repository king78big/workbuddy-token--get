# WorkBuddy 账号提取器

前言：做这个的初衷是因为WorkBuddy积分不够用 用接码但是不好转移登录凭证给登录器使用所以写了这个软件
可以搭配[wb接入DSH插件](https://github.com/dingminhua/dsh-connect-workbuddy)使用
我还写了个网页版账号注入器一部分代码也来自于[wb接入DSH插件](https://github.com/dingminhua/dsh-connect-workbuddy)如果有人有兴趣可能考虑公开

从本机 WorkBuddy 桌面客户端的本地凭据里取出已登录账号的 `access_token`，并支持联网体检、续期、网页登录定位账号。

单个 exe，不依赖 .NET 运行时之外的任何东西（.NET Framework 4.8 是 Windows 10/11 自带组件），不注入进程、不改客户端文件、不需要管理员权限。

## 这个仓库里有什么

```
src/            全部 C# 源码（8 个文件，约 3400 行）
tools/          IconBuilder.cs（png → 多尺寸 ico）、run-weblogin.js、scan-secrets.js（公开前自检）
assets/app.ico  程序图标
build.ps1       一键编译（调 Windows 自带的 csc.exe）
build.rsp       csc 参数文件
```

**这个仓库里没有任何账号数据。** 没有令牌、没有 uid、没有手机号、没有 uin、没有本机路径。

程序界面上看到的账号，全部是**运行时**从当前这台机器的两个位置读出来的：

```
%LOCALAPPDATA%\CodeBuddyExtension\Data\Public\auth\*.info    客户端凭据（加密）
%USERPROFILE%\.dsh\workbuddy-vault\**\*.json                 令牌仓（明文）
```

换一台机器跑，读到的就是那台机器的账号；机器上没有客户端，就是 0 条。

两个脚本可以自己验证这一点：

```bash
# 扫源码文本，按形态判定（JWT / UUID / 手机号 / uin / 用户目录路径 / 邮箱）
node tools/scan-secrets.js

# 从本机凭据里动态取真实 uid / uin / 令牌片段，再去 exe 二进制里搜
node tools/verify-no-embedded-data.js
```

`verify-no-embedded-data.js` 的输出会逐条列出「这个真实 uid 在 exe 里有没有」——全部为「无」就说明账号不是编进去的。它同时会拿 `/v2/accounts`、`WB-AAD` 这类代码常量做对照组，证明搜索本身是有效的（不是搜不到而是搜法有问题）。

## 它是怎么工作的

账号令牌不在网页里，也不在浏览器存储里——网页版只发 cookie 会话，八个入口实测 JWT 命中 0。真令牌在桌面客户端的凭据文件里，而且**落盘时是加密的**：

1. 客户端把 `accessToken` / `refreshToken` 包成 `{"$wbEncrypted":1,"envelope":"..."}`，AES-256-GCM。
2. 密钥不落盘：调用客户端的 `electron_browser_workbuddy_storage` 绑定在运行时取（`ELECTRON_RUN_AS_NODE=1 WorkBuddy.exe -e "..."`）。
3. 密钥派生：`key = SHA256(UTF8(secretBase64字符串))`，注意是**字符串**不是解码后的字节。
4. AAD 是自拼的长度前缀转录：`"WB-AAD\0"` + `[1]` + `lp("WBEV1")` + `lp("sym-v1")` + `u32be(1)` + `lp(keyId)` + `[2,0,0]`，其中 `lp(x) = u32be(utf8字节长) || utf8(x)`。

解出来之后按 `uid + domain` 去重，用三头（`Authorization: Bearer` / `X-Access-Token` / `X-Domain`）打 `/v2/accounts` 体检，`200 && code==0` 才算可用。

**注意**：JWT 的 `exp` 不可信。实测有账号 exp 写着还有 25 天，服务端已经返回 401。唯一标准是真打接口。

## 编译

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

产物 `bin\WbExtract.exe`，约 340 KB。需要 .NET Framework 4.x（Windows 自带，`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）。

没有 .NET SDK 也能编译——`build.rsp` 里是完整的 csc 参数，`build.ps1` 只是把它跑起来。

图标：把 png 放到 `assets/app-source.png`，或 `-Icon <png路径>` 指定；都没有就复用已有的 `assets/app.ico`。

## 用法

双击 `WbExtract.exe` 打开界面（不带参数时默认开界面）。

命令行：

```
WbExtract.exe                 提取全部账号（自动体检）
WbExtract.exe --json          输出 JSON
WbExtract.exe -o 文件.json    写入文件（UTF-8 BOM）
WbExtract.exe --no-verify     跳过联网体检
WbExtract.exe --usable-only   只输出体检通过的
WbExtract.exe --exe <路径>    指定客户端可执行文件
WbExtract.exe --selftest      自检（加密链路 + 路径可达性）
WbExtract.exe --weblogin      打开浏览器做网页登录，读到账号后对回本机凭据
WbExtract.exe --gui           显式开界面
WbExtract.exe --verbose       打印调试信息
```

退出码：0 成功 / 1 出错 / 2 没读到账号。

## 界面

- 左侧列表带状态药丸，顶部四个筛选片（全部 / 可用 / 失效 / 未体检）实时显示条数。
- 「全部体检」一次打完全部账号，结论直接回写到列表和筛选片。
- 详情页能看到完整令牌（可复制）、两个到期时间、体检结论。
- 「删除」只把记录从列表移除，**不会删本机凭据文件**——那些文件客户端自己在用。选中后按 `Delete` 键同效，`F5` 重新提取。
- 「网页登录」会拉起一个独立 profile 的 Edge 停在 workbuddy.cn，你登录后它读页面上的 uid，再对回本机凭据把该账号选中。

## 已知限制

- 只读本机已有凭据。没在客户端登录过的账号，网页登录能识别出是谁，但取不到令牌。
- 续期会轮换 `refresh_token`，旧值即刻作废，所以续期成功后要立刻用新值。
- 网页登录读 uid 依赖页面把 uid 写进 `localStorage` / `sessionStorage`；站点改版可能失效。
- 体检需要联网，请求打到 `https://<domain>/v2/accounts`。

## 免责

仅用于读取你自己机器上、你自己账号的凭据。令牌等同于账号权限，别外传、别提交进仓库。
