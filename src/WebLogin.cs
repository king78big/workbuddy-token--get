using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;

namespace WbExtractor
{
    /// <summary>
    /// 网页登录通道：拉起一个独立 profile 的 Edge（或接管已开着的指纹浏览器），
    /// 让用户在真实的 workbuddy.cn 页面上登录，然后用 CDP 读出登录后的 uid，
    /// 再把 uid 对回本机凭据，取到该账号真正的 access_token。
    ///
    /// 为什么不是「从网页里抠 token」：已实测网页版只发 cookie 会话，
    /// localStorage / cookie / IndexedDB 里始终没有 JWT，八个入口全是 0 命中。
    /// 所以网页登录负责「确定是谁」，令牌仍来自本机凭据文件。
    /// </summary>
    internal static class WebLogin
    {
        public const int DefaultPort = 9339;
        public const string LoginUrl = "https://www.workbuddy.cn/";

        public static string LastNote = "";

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        // ---------------------------------------------------------------- 浏览器

        static string[] BrowserCandidates()
        {
            var list = new List<string>();
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            string[] roots = new string[] { pf, pf86, local };
            string[] rels = new string[]
            {
                @"Microsoft\Edge\Application\msedge.exe",
                @"Google\Chrome\Application\chrome.exe"
            };
            for (int i = 0; i < roots.Length; i++)
            {
                if (string.IsNullOrEmpty(roots[i])) continue;
                for (int j = 0; j < rels.Length; j++)
                    list.Add(Path.Combine(roots[i], rels[j]));
            }

            // 注册表里的 App Paths 最准，放最前面
            string[] keys = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe"
            };
            for (int i = 0; i < keys.Length; i++)
            {
                string v = RegDefault(keys[i]);
                if (!string.IsNullOrEmpty(v) && File.Exists(v)) list.Insert(0, v);
            }

            return list.ToArray();
        }

        static string RegDefault(string subKey)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKey))
                {
                    if (k != null)
                    {
                        object v = k.GetValue(null);
                        if (v != null) return v.ToString();
                    }
                }
            }
            catch { }
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(subKey))
                {
                    if (k != null)
                    {
                        object v = k.GetValue(null);
                        if (v != null) return v.ToString();
                    }
                }
            }
            catch { }
            return null;
        }

        public static string FindBrowser()
        {
            string[] list = BrowserCandidates();
            for (int i = 0; i < list.Length; i++) if (File.Exists(list[i])) return list[i];
            return null;
        }

        public static string ProfileDir()
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WbExtractor");
            return Path.Combine(root, "weblogin-profile");
        }

        /// <summary>找已开着的指纹浏览器：AdsPower 会把调试端口写进 DevToolsActivePort。</summary>
        public static bool AttachExisting(out int port)
        {
            port = 0;
            // 先看我们自己拉起的那个 profile：里面已经有登录态，优先复用。
            string own = Path.Combine(ProfileDir(), "DevToolsActivePort");
            if (File.Exists(own))
            {
                string[] ol = null;
                try { ol = File.ReadAllLines(own); } catch { }
                if (ol != null && ol.Length > 0)
                {
                    int op;
                    if (int.TryParse(ol[0].Trim(), out op) && IsCdp(op)) { port = op; return true; }
                }
            }

            string[] roots = new string[]
            {
                @"D:\.ADSPOWER_GLOBAL\cache",
                @"C:\.ADSPOWER_GLOBAL\cache",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ADSPOWER_GLOBAL", "cache")
            };
            for (int i = 0; i < roots.Length; i++)
            {
                if (!Directory.Exists(roots[i])) continue;
                string[] dirs = null;
                try { dirs = Directory.GetDirectories(roots[i]); } catch { }
                if (dirs == null) continue;
                for (int j = 0; j < dirs.Length; j++)
                {
                    string f = Path.Combine(dirs[j], "DevToolsActivePort");
                    if (!File.Exists(f)) continue;
                    string[] lines = null;
                    try { lines = File.ReadAllLines(f); } catch { }
                    if (lines == null || lines.Length == 0) continue;
                    int p;
                    if (!int.TryParse(lines[0].Trim(), out p)) continue;
                    if (!IsCdp(p)) continue;
                    port = p;
                    return true;
                }
            }
            return false;
        }

        public static bool PortAlive(int port)
        {
            try
            {
                using (var c = new System.Net.Sockets.TcpClient())
                {
                    var ar = c.BeginConnect("127.0.0.1", port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(400)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// 光端口通不够：必须是真 CDP。用 /json/version 验明正身。
        /// 否则会把恰好占用同一端口的其它程序（本机就撞过一次）误判成浏览器。
        /// </summary>
        public static bool IsCdp(int port)
        {
            string v = HttpText(port, "/json/version", 1500);
            if (string.IsNullOrEmpty(v)) return false;
            return v.IndexOf("webSocketDebuggerUrl", StringComparison.Ordinal) >= 0
                || v.IndexOf("\"Browser\"", StringComparison.Ordinal) >= 0;
        }

        /// <summary>从起点开始找一个既没被监听、也不是 CDP 的端口。</summary>
        public static int FreePort(int start)
        {
            for (int p = start; p < start + 40; p++)
            {
                if (!PortAlive(p)) return p;
            }
            return start;
        }

        public static Process Launch(int port, out string err)
        {
            err = "";
            string exe = FindBrowser();
            if (exe == null) { err = "本机没有找到 Edge / Chrome"; return null; }
            string dir = ProfileDir();
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); }
            catch (Exception ex) { err = "建不了 profile 目录：" + ex.Message; return null; }

            var psi = new ProcessStartInfo();
            psi.FileName = exe;
            psi.UseShellExecute = false;
            // .NET Framework 4.8 没有 ProcessStartInfo.ArgumentList，只能手工拼 Arguments。
            psi.Arguments = "--user-data-dir=\"" + dir + "\""
                + " --remote-debugging-port=" + port
                + " --no-first-run"
                + " --no-default-browser-check"
                + " --new-window"
                + " --window-size=1280,900"
                + " --disable-features=Translate,OptimizationHints"
                + " \"" + LoginUrl + "\"";
            try
            {
                LastNote = "已用 " + Path.GetFileName(exe) + " 打开 " + LoginUrl + "（端口 " + port + "）";
                var proc = Process.Start(psi);
                try { if (proc != null && proc.MainWindowHandle != IntPtr.Zero) SetForegroundWindow(proc.MainWindowHandle); }
                catch { }
                return proc;
            }
            catch (Exception ex) { err = "启动浏览器失败：" + ex.Message; return null; }
        }

        // ---------------------------------------------------------------- CDP

        public static string HttpText(int port, string path, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.KeepAlive = false;
                req.Proxy = null;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rs = resp.GetResponseStream())
                using (var sr = new StreamReader(rs, Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch { return null; }
        }

        /// <summary>在 /json/list 里挑一个 workbuddy / codebuddy 的 page，返回它的 ws 地址。</summary>
        public static string PickPageWs(int port, out string pageUrl)
        {
            pageUrl = "";
            string json = HttpText(port, "/json/list", 3000);
            if (string.IsNullOrEmpty(json)) return null;
            string best = null;
            int idx = 0;
            while (true)
            {
                int at = json.IndexOf("\"webSocketDebuggerUrl\"", idx, StringComparison.Ordinal);
                if (at < 0) break;
                idx = at + 1;
                string ws = ReadJsonStringAt(json, at);
                if (string.IsNullOrEmpty(ws)) continue;
                // 往回找同一对象的 url / type
                int start = json.LastIndexOf('{', at);
                string url = ReadJsonField(json, start, at, "url");
                string type = ReadJsonField(json, start, at, "type");
                if (type != "page") continue;
                bool hit = url != null && (url.IndexOf("workbuddy", StringComparison.OrdinalIgnoreCase) >= 0
                                        || url.IndexOf("codebuddy", StringComparison.OrdinalIgnoreCase) >= 0);
                if (hit) { pageUrl = url; return ws; }
                if (best == null) { best = ws; pageUrl = url; }
            }
            return best;
        }

        static string ReadJsonField(string json, int objStart, int objEnd, string field)
        {
            if (objStart < 0) objStart = 0;
            int at = json.IndexOf("\"" + field + "\"", objStart, StringComparison.Ordinal);
            if (at < 0 || at > objEnd) return null;
            return ReadJsonStringAt(json, at);
        }

        static string ReadJsonStringAt(string json, int keyAt)
        {
            int colon = json.IndexOf(':', keyAt);
            if (colon < 0) return null;
            int i = colon + 1;
            while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
            if (i >= json.Length || json[i] != '"') return null;
            i++;
            var sb = new StringBuilder();
            while (i < json.Length)
            {
                char c = json[i];
                if (c == '\\')
                {
                    i++;
                    if (i >= json.Length) break;
                    char e = json[i];
                    if (e == 'n') sb.Append('\n');
                    else if (e == 'r') sb.Append('\r');
                    else if (e == 't') sb.Append('\t');
                    else if (e == 'u')
                    {
                        if (i + 4 < json.Length)
                        {
                            int code;
                            if (int.TryParse(json.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                                sb.Append((char)code);
                            i += 4;
                        }
                    }
                    else sb.Append(e);
                    i++;
                    continue;
                }
                if (c == '"') break;
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>最小 CDP 客户端：一条连接、请求按 id 配对、同步等结果。</summary>
        internal sealed class Cdp : IDisposable
        {
            readonly ClientWebSocket _ws;
            int _nextId;
            public string LastError = "";

            Cdp(ClientWebSocket ws) { _ws = ws; }

            public static Cdp Open(string wsUrl, int timeoutMs)
            {
                var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(5);
                var task = ws.ConnectAsync(new Uri(wsUrl), CancellationToken.None);
                if (!task.Wait(timeoutMs)) { try { ws.Dispose(); } catch { } return null; }
                if (task.IsFaulted) { try { ws.Dispose(); } catch { } return null; }
                return new Cdp(ws);
            }

            public string Send(string method, string paramsJson, int timeoutMs)
            {
                int id = ++_nextId;
                string msg = "{\"id\":" + id + ",\"method\":\"" + method + "\"";
                if (!string.IsNullOrEmpty(paramsJson)) msg += ",\"params\":" + paramsJson;
                msg += "}";
                byte[] bytes = Encoding.UTF8.GetBytes(msg);
                var seg = new ArraySegment<byte>(bytes);
                var sendTask = _ws.SendAsync(seg, WebSocketMessageType.Text, true, CancellationToken.None);
                if (!sendTask.Wait(timeoutMs)) { LastError = "发送超时"; return null; }

                var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                var buf = new byte[64 * 1024];
                var acc = new StringBuilder();
                while (DateTime.UtcNow < deadline)
                {
                    int left = (int)Math.Max(50, (deadline - DateTime.UtcNow).TotalMilliseconds);
                    var recvTask = _ws.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                    if (!recvTask.Wait(left)) { LastError = "接收超时"; return null; }
                    var r = recvTask.Result;
                    if (r.MessageType == WebSocketMessageType.Close) { LastError = "连接被关闭"; return null; }
                    acc.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                    if (!r.EndOfMessage) continue;
                    string text = acc.ToString();
                    acc.Length = 0;
                    if (text.IndexOf("\"id\":" + id + ",", StringComparison.Ordinal) >= 0
                        || text.IndexOf("\"id\":" + id + "}", StringComparison.Ordinal) >= 0)
                        return text;
                }
                LastError = "等不到响应";
                return null;
            }

            /// <summary>在页面里求值，取字符串结果。表达式请自行 JSON.stringify。</summary>
            public string Eval(string expression, int timeoutMs)
            {
                string paramsJson = "{\"expression\":" + Program.Js(expression) + ",\"returnByValue\":true,\"awaitPromise\":true}";
                string resp = Send("Runtime.evaluate", paramsJson, timeoutMs);
                if (resp == null) return null;
                int at = resp.IndexOf("\"result\"", StringComparison.Ordinal);
                if (at < 0) { LastError = "响应里没有 result"; return null; }
                string value = ReadJsonField(resp, at, resp.Length, "value");
                if (value == null)
                {
                    // 可能是异常或 undefined
                    if (resp.IndexOf("\"exceptionDetails\"", StringComparison.Ordinal) >= 0) LastError = "页面求值抛异常";
                }
                return value;
            }

            public void Dispose()
            {
                try
                {
                    var t = _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    t.Wait(600);
                }
                catch { }
                try { _ws.Dispose(); } catch { }
            }
        }

        // ---------------------------------------------------------------- 读登录态

        const string UidExpr =
            "(function(){try{" +
            "var a=localStorage['CODEBUDDY_IDE_SELECTED_ACCOUNT_ID']||'';" +
            "var b='';try{b=sessionStorage['website-userId']||'';}catch(e){}" +
            "var c='';try{var raw=sessionStorage['workbuddy.website.auth.observation.v1'];if(raw){var o=JSON.parse(raw);if(o&&o.identity&&o.identity.userId)c=o.identity.userId;}}catch(e){}" +
            "var li=localStorage['loggedIn']||'';" +
            "return JSON.stringify({a:a,b:b,c:c,li:li});" +
            "}catch(e){return JSON.stringify({err:String(e&&e.message||e)});}})()";

        public struct PageState
        {
            public string uid;
            public string raw;
            public bool loggedIn;
        }

        static bool IsUuid(string s)
        {
            if (s == null) return false;
            s = s.Trim();
            if (s.Length != 36) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (i == 8 || i == 13 || i == 18 || i == 23) { if (c != '-') return false; continue; }
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        public static PageState ReadPageState(int port, int timeoutMs)
        {
            var st = new PageState();
            string pageUrl;
            string ws = PickPageWs(port, out pageUrl);
            if (ws == null) { LastNote = "调试端口 " + port + " 上还没有页面"; return st; }
            using (var cdp = Cdp.Open(ws, timeoutMs))
            {
                if (cdp == null) { LastNote = "连不上页面调试通道"; return st; }
                string raw = cdp.Eval(UidExpr, timeoutMs);
                if (raw == null) { LastNote = "读取登录态失败：" + cdp.LastError; return st; }
                st.raw = raw;
                string a = jsonField(raw, "a");
                string b = jsonField(raw, "b");
                string c = jsonField(raw, "c");
                string li = jsonField(raw, "li");
                st.loggedIn = li == "true";
                if (IsUuid(a)) st.uid = a.Trim();
                else if (IsUuid(b)) st.uid = b.Trim();
                else if (IsUuid(c)) st.uid = c.Trim();
                LastNote = st.uid == null ? "页面已打开，但还没登录（或者登录后尚未写入本地记录）" : "已读到网页登录账号 " + st.uid;
            }
            return st;
        }

        static string jsonField(string json, string name)
        {
            if (string.IsNullOrEmpty(json)) return "";
            int at = json.IndexOf("\"" + name + "\"", StringComparison.Ordinal);
            if (at < 0) return "";
            string v = ReadJsonStringAt(json, at);
            return v == null ? "" : v;
        }

        /// <summary>在页面里打一次 /console/accounts（同源带 cookie），拿到昵称 / uin / 掩码手机号。</summary>
        public static string FetchConsoleAccounts(int port, int timeoutMs)
        {
            string pageUrl;
            string ws = PickPageWs(port, out pageUrl);
            if (ws == null) return null;
            const string expr =
                "(async function(){try{" +
                "var r=await fetch('/console/accounts',{credentials:'include'});" +
                "var t=await r.text();" +
                "return JSON.stringify({s:r.status,t:t.slice(0,4000)});" +
                "}catch(e){return JSON.stringify({s:0,t:String(e&&e.message||e)});}})()";
            using (var cdp = Cdp.Open(ws, timeoutMs))
            {
                if (cdp == null) return null;
                return cdp.Eval(expr, timeoutMs);
            }
        }

        public static string Field(string json, string name)
        {
            return jsonField(json, name);
        }
    }
}
