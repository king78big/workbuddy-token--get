/* WorkBuddy 令牌提取器 —— 单文件 exe（.NET Framework 4.x，Windows 自带）
 *
 * 做三件事：
 *   1. 起一次 WorkBuddy.exe 拿 at-rest 密钥（ELECTRON_RUN_AS_NODE，不注入、不改文件）
 *   2. 解开 %LOCALAPPDATA%\CodeBuddyExtension\Data\Public\auth\*.info 里的 $wbEncrypted 字段
 *   3. 可选：用 /v2/accounts 体检、用 /v2/plugin/auth/token/refresh 续期
 *
 * 产物：一个 exe，双击出界面，不需要装 .NET、Node 或任何运行时。
 */
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace WbExtractor
{
    /// <summary>
    /// 显式的 UTF-8 标准流。为什么不用 Console.Out：
    /// 一旦 stdout 被重定向到管道/文件，Console.OutputEncoding 设了也可能被忽略，
    /// 中文会按控制台代码页（简中 936）吐出去，接收方看到的是乱码。
    /// 自己包一层 StreamWriter 就完全可控。
    /// </summary>
    internal static class Io
    {
        public static readonly TextWriter Out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        public static readonly TextWriter Err = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
    }

    internal sealed class Account
    {
        public string uid = "";
        public string nickname = "";
        public string uin = "";
        public string accessToken = "";
        public string refreshToken = "";
        public string domain = "";
        public string region = "";
        public long expiresAt;          // 毫秒
        public long refreshExpiresAt;   // 毫秒
        public string source = "";      // 来自哪个文件
        public string tokenSource = ""; // JWT 里的 token_source，可能为空
        public string status = "";      // 体检结果：ok / bad / 空(未测)
        public string statusNote = "";
    }

    internal sealed class SourceReport
    {
        public string path = "";
        public string kind = "";       // desktop-auth / vault
        public bool ok;
        public int decrypted;
        public string note = "";
    }

    internal sealed class ExtractResult
    {
        public List<Account> accounts = new List<Account>();
        public List<SourceReport> sources = new List<SourceReport>();
        public string keyId = "";
        public string keySource = "";  // 客户端 / 缓存 / 失败原因
        public string clientExe = "";
        public string authDir = "";
    }

    internal static class Program
    {
        const string AAD_PREFIX = "WB-AAD\0";
        const byte AAD_VERSION = 1;
        const string DEFAULT_SCHEME = "sym-v1";
        const int SUITE_AES_256_GCM = 1;

        [STAThread]
        static int Main(string[] argv)
        {
            // 必须在任何 ProcessStartInfo 之前：清掉大小写重名的环境变量。
            EnvFix.Normalize();

            // 控制台按 UTF-8 输出。这一步会顺带把附加控制台的代码页切到 65001，
            // 否则中文昵称和 emoji 在默认 936 代码页下会变成问号。
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            // .NET Framework 4.8 的默认安全协议还停在 TLS 1.0/1.1，对端只认 1.2/1.3，
            // 不显式打开就会在握手阶段被服务端直接断掉（表现为「基础连接已关闭」）。
            try
            {
                System.Net.ServicePointManager.SecurityProtocol =
                    System.Net.SecurityProtocolType.Tls12 | System.Net.SecurityProtocolType.Tls11;
                System.Net.ServicePointManager.Expect100Continue = false;
            }
            catch { }

            var opts = ParseArgs(argv);

            if (opts.ContainsKey("help") || opts.ContainsKey("h") || opts.ContainsKey("?"))
            {
                PrintHelp();
                return 0;
            }
            if (opts.ContainsKey("selftest")) return RunSelfTest();
            if (opts.ContainsKey("weblogin"))
            {
                int waitSec = 240;
                string wv;
                if (opts.TryGetValue("wait", out wv))
                {
                    int parsed;
                    if (int.TryParse(wv, out parsed) && parsed > 0) waitSec = parsed;
                }
                return RunWebLogin(waitSec);
            }
            // 双击 exe（没有任何参数）时开界面。
            // winexe 没有控制台，跑 CLI 会一闪而过，用户会以为程序没启动。
            if (opts.ContainsKey("gui") || argv == null || argv.Length == 0) return Gui.Run();

            bool json = opts.ContainsKey("json");
            bool noVerify = opts.ContainsKey("no-verify");
            bool usableOnly = opts.ContainsKey("usable-only");
            string outFile = opts.ContainsKey("o") ? opts["o"] : (opts.ContainsKey("out") ? opts["out"] : null);
            string forcedExe = opts.ContainsKey("exe") ? opts["exe"] : null;
            bool verbose = opts.ContainsKey("verbose") || opts.ContainsKey("v");

            try
            {
                var r = Extractor.Run(forcedExe, verbose);

                if (!noVerify && r.accounts.Count > 0)
                {
                    Verifier.VerifyAll(r.accounts, verbose);
                }
                if (usableOnly)
                {
                    r.accounts.RemoveAll(a => a.status != "ok" && a.status != "");
                }

                string text = json ? ToJson(r) : ToText(r, verbose);

                if (!string.IsNullOrEmpty(outFile))
                {
                    File.WriteAllText(outFile, text, new UTF8Encoding(true));
                    Io.Err.WriteLine("已写入 " + outFile); Io.Err.Flush();
                }
                else
                {
                    Io.Out.Write(text); Io.Out.Flush();
                }

                if (r.accounts.Count == 0) return 2;
                return 0;
            }
            catch (ExtractorException ex)
            {
                if (json) { Io.Out.Write("{\"error\":" + Js(ex.Message) + "}"); Io.Out.Flush(); }
                Io.Err.WriteLine("错误：" + ex.Message); Io.Err.Flush();
                return 1;
            }
            catch (Exception ex)
            {
                if (json) { Io.Out.Write("{\"error\":" + Js(ex.ToString()) + "}"); Io.Out.Flush(); }
                Io.Err.WriteLine("错误：" + ex.Message); Io.Err.Flush();
                if (verbose) { Io.Err.WriteLine(ex.ToString()); Io.Err.Flush(); }
                return 1;
            }
        }

        static Dictionary<string, string> ParseArgs(string[] a)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < a.Length; i++)
            {
                string s = a[i];
                if (!s.StartsWith("-")) continue;
                string k = s.TrimStart('-');
                int eq = k.IndexOf('=');
                if (eq > 0) { d[k.Substring(0, eq)] = k.Substring(eq + 1); continue; }
                // 带值的参数：读下一个
                if ((k == "o" || k == "out" || k == "exe" || k == "wait") && i + 1 < a.Length && !a[i + 1].StartsWith("-"))
                {
                    d[k] = a[++i];
                }
                else
                {
                    d[k] = "";
                }
            }
            return d;
        }

        static void PrintHelp()
        {
            Io.Out.WriteLine(@"WorkBuddy 令牌提取器 " + Version.Text + @"

用法：
  WbExtract.exe                 提取全部账号（自动体检）
  WbExtract.exe --json          输出 JSON
  WbExtract.exe -o 文件.json    写入文件（UTF-8 BOM）
  WbExtract.exe --no-verify     跳过联网体检
  WbExtract.exe --usable-only   只输出体检通过的
  WbExtract.exe --exe <路径>    指定客户端可执行文件
  WbExtract.exe --selftest      自检（加密链路 + 路径可达性）
  WbExtract.exe --weblogin      打开浏览器做网页登录，读到登录账号后对回本机凭据
  WbExtract.exe --weblogin --wait 600   同上，最多等 600 秒（默认 240）
  WbExtract.exe                 打开图形界面（不带任何参数时）
  WbExtract.exe --gui           同上，显式指定
  WbExtract.exe --verbose       打印调试信息

退出码：0 成功 / 1 出错 / 2 没读到账号
");
        }


        /// <summary>
        /// 网页登录通道的无界面版本：拉起浏览器 → 等用户登录 → 读 uid → 对回本机凭据。
        /// 只用来验证通道本身；正常使用请走界面上的「网页登录」按钮。
        /// </summary>
        static int RunWebLogin(int waitSec)
        {
            int port;
            bool attached = WebLogin.AttachExisting(out port);
            if (attached)
            {
                Io.Err.WriteLine("接上已开的浏览器，端口 " + port); Io.Err.Flush();
            }
            else
            {
                port = WebLogin.FreePort(WebLogin.DefaultPort);
                string err;
                var proc = WebLogin.Launch(port, out err);
                if (proc == null)
                {
                    Io.Err.WriteLine("打不开浏览器：" + err); Io.Err.Flush();
                    return 1;
                }
                Io.Err.WriteLine(WebLogin.LastNote); Io.Err.Flush();
                for (int i = 0; i < 100; i++)
                {
                    if (WebLogin.PortAlive(port)) break;
                    System.Threading.Thread.Sleep(300);
                }
                if (!WebLogin.PortAlive(port))
                {
                    Io.Err.WriteLine("调试端口 " + port + " 一直没起来"); Io.Err.Flush();
                    return 1;
                }
                Io.Err.WriteLine("调试端口 " + port + " 已就绪"); Io.Err.Flush();
            }

            Io.Err.WriteLine("请在浏览器里用手机号登录 " + WebLogin.LoginUrl + "，最多等 " + waitSec + " 秒……");
            Io.Err.Flush();

            string uid = null;
            for (int i = 0; i < waitSec; i++)
            {
                var st = WebLogin.ReadPageState(port, 4000);
                if (st.uid != null) { uid = st.uid; break; }
                if (i % 5 == 0) { Io.Err.WriteLine("  " + i + "s  " + WebLogin.LastNote); Io.Err.Flush(); }
                System.Threading.Thread.Sleep(1000);
            }

            if (uid == null)
            {
                Io.Err.WriteLine("超时：没读到登录态"); Io.Err.Flush();
                return 2;
            }

            Io.Out.WriteLine("网页登录账号 uid = " + uid); Io.Out.Flush();

            string info = WebLogin.FetchConsoleAccounts(port, 8000);
            if (!string.IsNullOrEmpty(info))
            {
                Io.Out.WriteLine("页面 /console/accounts 返回 " + info.Length + " 字符"); Io.Out.Flush();
            }

            var r = Extractor.Run(null, false);
            Account hit = null;
            for (int i = 0; i < r.accounts.Count; i++)
            {
                if (string.Equals((r.accounts[i].uid ?? "").Trim(), uid, StringComparison.OrdinalIgnoreCase)) hit = r.accounts[i];
            }

            if (hit == null)
            {
                Io.Out.WriteLine("本机凭据里没有这个 uid，取不到 access_token"); Io.Out.Flush();
                return 2;
            }

            Io.Out.WriteLine("命中：" + hit.nickname + " / " + hit.domain + " / access " + (hit.accessToken ?? "").Length + " 字符 / 到期 " + FmtTime(hit.expiresAt));
            Io.Out.Flush();
            return 0;
        }

        static int RunSelfTest()
        {
            int bad = 0;
            Io.Out.WriteLine("=== 加密链路 ===");
            try
            {
                Io.Out.WriteLine(Gcm.SelfTest() ? "  AES-256-GCM   ✓" : "  AES-256-GCM   ✗ 结果不一致");
                if (!Gcm.SelfTest()) bad++;
            }
            catch (Exception e)
            {
                Io.Out.WriteLine("  AES-256-GCM   ✗ " + e.Message);
                bad++;
            }

            Io.Out.WriteLine("\n=== 客户端 ===");
            foreach (var p in Extractor.KnownExePaths())
            {
                Io.Out.WriteLine("  " + p + "  " + (File.Exists(p) ? "✓" : "✗"));
            }
            string found = Extractor.FindClientExe();
            Io.Out.WriteLine("  选用: " + (found ?? "（没找到）"));
            if (found == null) bad++;

            Io.Out.WriteLine("\n=== 凭据目录 ===");
            string dir = Extractor.AuthDirectory();
            bool exists = Directory.Exists(dir);
            Io.Out.WriteLine("  " + dir + "  " + (exists ? "✓" : "✗"));
            if (exists)
            {
                foreach (var f in Directory.GetFiles(dir, "*.info"))
                {
                    Io.Out.WriteLine("    " + Path.GetFileName(f) + "  " + new FileInfo(f).Length + " B");
                }
            }
            else bad++;

            Io.Out.WriteLine("\n=== 密钥 ===");
            try
            {
                var kr = KeyProvider.Get(found, false);
                Io.Out.WriteLine("  keyId = " + kr.KeyId + "  (" + kr.Source + ")");
            }
            catch (Exception e)
            {
                Io.Out.WriteLine("  ✗ " + e.Message);
                bad++;
            }

            Io.Out.WriteLine(bad == 0 ? "\n全部通过。" : "\n有 " + bad + " 项失败。");
            return bad == 0 ? 0 : 1;
        }

        /* ---------------- 输出 ---------------- */

        internal static string ToJson(ExtractResult r)
        {
            var sb = new StringBuilder();
            sb.Append("[\n");
            for (int i = 0; i < r.accounts.Count; i++)
            {
                var a = r.accounts[i];
                sb.Append("  {\n");
                sb.Append("    \"access_token\": ").Append(Js(a.accessToken)).Append(",\n");
                sb.Append("    \"refresh_token\": ").Append(Js(a.refreshToken)).Append(",\n");
                sb.Append("    \"uid\": ").Append(Js(a.uid)).Append(",\n");
                sb.Append("    \"nickname\": ").Append(Js(a.nickname)).Append(",\n");
                sb.Append("    \"uin\": ").Append(Js(a.uin)).Append(",\n");
                sb.Append("    \"domain\": ").Append(Js(a.domain)).Append(",\n");
                sb.Append("    \"expiresAt\": ").Append(a.expiresAt.ToString(CultureInfo.InvariantCulture)).Append(",\n");
                sb.Append("    \"refreshExpiresAt\": ").Append(a.refreshExpiresAt.ToString(CultureInfo.InvariantCulture)).Append(",\n");
                sb.Append("    \"region\": ").Append(Js(a.region)).Append(",\n");
                sb.Append("    \"status\": ").Append(Js(a.status)).Append(",\n");
                sb.Append("    \"statusNote\": ").Append(Js(a.statusNote)).Append("\n");
                sb.Append("  }");
                if (i < r.accounts.Count - 1) sb.Append(",");
                sb.Append("\n");
            }
            sb.Append("]\n");
            return sb.ToString();
        }

        /// <summary>界面里只拿到账号列表时的重载（原来的 ToJson 收的是整个 ExtractResult）。</summary>
        internal static string ToJson(List<Account> list, bool withStatus)
        {
            var r = new ExtractResult();
            r.accounts = list;
            return ToJson(r);
        }

        internal static string ToText(ExtractResult r, bool verbose)
        {
            var sb = new StringBuilder();
            sb.AppendLine("WorkBuddy 令牌提取器 " + Version.Text);
            sb.AppendLine("客户端    : " + (r.clientExe ?? "（没找到）"));
            sb.AppendLine("密钥      : " + (r.keyId.Length > 0 ? r.keyId + "  (" + r.keySource + ")" : r.keySource));
            sb.AppendLine("凭据目录  : " + r.authDir);
            sb.AppendLine();

            if (verbose)
            {
                sb.AppendLine("来源：");
                foreach (var s in r.sources)
                {
                    sb.AppendLine("  " + (s.ok ? "✓" : "✗") + " " + Path.GetFileName(s.path) + "  " + s.note);
                }
                sb.AppendLine();
            }

            if (r.accounts.Count == 0)
            {
                sb.AppendLine("没读到账号。");
                return sb.ToString();
            }

            sb.AppendLine("共 " + r.accounts.Count + " 个账号：");
            sb.AppendLine();
            for (int i = 0; i < r.accounts.Count; i++)
            {
                var a = r.accounts[i];
                sb.AppendLine("[" + (i + 1) + "] " + (a.nickname.Length > 0 ? a.nickname : "(无昵称)") + "   " + a.region);
                sb.AppendLine("    uid      : " + a.uid);
                if (a.uin.Length > 0) sb.AppendLine("    uin      : " + a.uin);
                sb.AppendLine("    domain   : " + a.domain);
                sb.AppendLine("    access   : " + Preview(a.accessToken));
                sb.AppendLine("    refresh  : " + Preview(a.refreshToken));
                sb.AppendLine("    到期     : " + FmtTime(a.expiresAt) + Remain(a.expiresAt));
                if (a.refreshExpiresAt > 0) sb.AppendLine("    刷新到期 : " + FmtTime(a.refreshExpiresAt));
                if (a.tokenSource.Length > 0) sb.AppendLine("    令牌来源 : " + a.tokenSource);
                if (a.status.Length > 0) sb.AppendLine("    体检     : " + (a.status == "ok" ? "✓ 可用" : "✗ " + a.statusNote));
                sb.AppendLine();
            }
            return sb.ToString();
        }

        internal static string Preview(string t)
        {
            if (string.IsNullOrEmpty(t)) return "(无)";
            if (t.Length <= 28) return t;
            return t.Substring(0, 24) + "…（" + t.Length + " 字符）";
        }

        internal static string FmtTime(long ms)
        {
            if (ms <= 0) return "未知";
            var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime();
            return dt.ToString("yyyy-MM-dd HH:mm");
        }

        internal static string Remain(long ms)
        {
            if (ms <= 0) return "";
            long left = ms - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (left <= 0) return "（已过期）";
            var ts = TimeSpan.FromMilliseconds(left);
            if (ts.TotalDays >= 1) return " 剩 " + (int)ts.TotalDays + " 天 " + ts.Hours + " 小时";
            if (ts.TotalHours >= 1) return " 剩 " + (int)ts.TotalHours + " 小时 " + ts.Minutes + " 分";
            return " 剩 " + Math.Max(1, (int)ts.TotalMinutes) + " 分钟";
        }

        /* ---------------- 小工具 ---------------- */

        internal static string Js(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c > 0x7E) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append("\"");
            return sb.ToString();
        }

        /* AAD 拼接：WB-AAD\0 | 版本 | lp(WBEV1) | lp(sym-v1) | u32(suite) | lp(keyId) | 帧码 | 0 | 0
         * 顺序与字节必须与客户端完全一致，差一个字节就 tag 校验失败。 */
        internal static byte[] BuildAad(string keyId, int suite, string scheme)
        {
            var ms = new MemoryStream();
            var p = Encoding.ASCII.GetBytes(AAD_PREFIX);
            ms.Write(p, 0, p.Length);
            ms.WriteByte(AAD_VERSION);
            WriteLp(ms, "WBEV1");
            WriteLp(ms, string.IsNullOrEmpty(scheme) ? DEFAULT_SCHEME : scheme);
            WriteU32(ms, (uint)suite);
            WriteLp(ms, keyId);
            ms.WriteByte(2); // 帧类型 field
            ms.WriteByte(0);
            ms.WriteByte(0);
            return ms.ToArray();
        }

        static void WriteLp(Stream s, string text)
        {
            var b = Encoding.UTF8.GetBytes(text ?? "");
            WriteU32(s, (uint)b.Length);
            s.Write(b, 0, b.Length);
        }

        static void WriteU32(Stream s, uint v)
        {
            s.WriteByte((byte)(v >> 24));
            s.WriteByte((byte)(v >> 16));
            s.WriteByte((byte)(v >> 8));
            s.WriteByte((byte)v);
        }

        internal static byte[] B64(string s)
        {
            if (string.IsNullOrEmpty(s)) return new byte[0];
            string t = s.Replace('-', '+').Replace('_', '/').Replace("\r", "").Replace("\n", "").Replace(" ", "");
            switch (t.Length % 4)
            {
                case 2: t += "=="; break;
                case 3: t += "="; break;
            }
            return Convert.FromBase64String(t);
        }

        internal static long ToMillis(object v)
        {
            if (v == null) return 0;
            double d;
            if (v is double) d = (double)v;
            else if (v is int) d = (int)v;
            else if (v is long) d = (long)v;
            else if (!double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out d)) return 0;
            if (d <= 0) return 0;
            // 秒与毫秒并存：小于 1e12 的当秒
            return d < 1e12 ? (long)(d * 1000) : (long)d;
        }

        internal static string RegionOf(string domain)
        {
            if (string.IsNullOrEmpty(domain)) return "cn";
            return domain.EndsWith(".ai", StringComparison.OrdinalIgnoreCase) ||
                   domain.Equals("workbuddy.ai", StringComparison.OrdinalIgnoreCase) ? "intl" : "cn";
        }

        /// <summary>11 位手机号打码成 139****1111；其它原样。</summary>
        internal static string MaskPhone(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length != 11) return s;
            for (int i = 0; i < 11; i++) if (s[i] < '0' || s[i] > '9') return s;
            return s.Substring(0, 3) + "****" + s.Substring(7);
        }
    }

    internal sealed class ExtractorException : Exception
    {
        public ExtractorException(string m) : base(m) { }
    }

    internal static class Version
    {
        public const string Text = "3.1.0";
    }
}
