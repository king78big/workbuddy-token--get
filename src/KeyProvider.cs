/* at-rest 密钥的来源。
 *
 * 客户端把「加密这些 .info 文件的密钥」放在自己的 Electron 主进程里，
 * 只通过一个内部 binding 暴露：electron_browser_workbuddy_storage.loggerGet()。
 * 拿到它的唯一正当方式是让客户端自己以 ELECTRON_RUN_AS_NODE 模式跑一行 JS —— 
 * 不注入、不改文件、不需要管理员。
 *
 * 返回的 JSON: {"version":1,"atRestSecretKey":"<base64>"}
 * 派生规则：key = sha256(那个 base64 字符串的 UTF-8 字节)，不是解码后的字节。
 *          keyId = sha256(key) 的十六进制前 16 位。
 */
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace WbExtractor
{
    internal sealed class KeyResult
    {
        public byte[] Key;      // 32 字节
        public string KeyId = "";
        public string Source = "";   // 客户端 / 缓存
    }

    internal static class KeyProvider
    {
        const string SCRIPT =
            "try{process.stdout.write(process._linkedBinding('electron_browser_workbuddy_storage').loggerGet())}" +
            "catch(e){process.exitCode=3;process.stderr.write(String(e&&e.message||e))}";

        // 同一进程内只起一次子进程：每次约 0.5 秒，界面里反复调用没必要重跑。
        static KeyResult _cached;
        static DateTime _failedAt = DateTime.MinValue;
        static string _failMsg = "";

        public static KeyResult Get(string exePath, bool verbose)
        {
            if (_cached != null) return _cached;

            // 失败后 60 秒内不重试，避免界面卡在反复起进程上。
            if (_failMsg.Length > 0 && (DateTime.UtcNow - _failedAt).TotalSeconds < 60)
                throw new ExtractorException(_failMsg);

            if (exePath == null) throw Fail("没有找到 WorkBuddy 客户端可执行文件");

            string stdout = null, stderr = null;
            int code = Run(exePath, SCRIPT, out stdout, out stderr, 20000);
            if (verbose) Console.Error.WriteLine("[debug] key script exit=" + code + " out=" + (stdout ?? "").Length + "B");

            if (code != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                throw Fail("读取密钥失败（exit=" + code + "）：" +
                    (string.IsNullOrWhiteSpace(stderr) ? "客户端没有返回内容" : Trunc(stderr, 300)));
            }

            string secret = null;
            try
            {
                var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                var obj = ser.DeserializeObject(stdout) as System.Collections.Generic.Dictionary<string, object>;
                if (obj != null && obj.ContainsKey("atRestSecretKey"))
                    secret = Convert.ToString(obj["atRestSecretKey"]);
            }
            catch (Exception e)
            {
                throw Fail("密钥响应不是合法 JSON：" + Trunc(stdout, 200) + "（" + e.Message + "）");
            }

            if (string.IsNullOrEmpty(secret)) throw Fail("响应里没有 atRestSecretKey：" + Trunc(stdout, 200));

            byte[] key = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(secret));
            byte[] idHash = SHA256.Create().ComputeHash(key);
            string keyId = BitConverter.ToString(idHash, 0, 8).Replace("-", "").ToLowerInvariant();

            var r = new KeyResult { Key = key, KeyId = keyId, Source = "客户端" };
            _cached = r;
            return r;
        }

        public static void Invalidate()
        {
            _cached = null;
            _failMsg = "";
        }

        static ExtractorException Fail(string msg)
        {
            _failMsg = msg;
            _failedAt = DateTime.UtcNow;
            return new ExtractorException(msg);
        }

        static string Trunc(string s, int n)
        {
            if (s == null) return "";
            s = s.Trim();
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        /* 起子进程。注意：工作目录设成目标 exe 所在目录，
         * 且不能继承调用方的 cwd —— 某些沙箱/受控目录下会读不到目标文件。 */
        internal static int Run(string exePath, string jsCode, out string stdout, out string stderr, int timeoutMs)
        {
            var psi = new ProcessStartInfo();
            psi.FileName = exePath;
            psi.Arguments = "-e " + QuoteForCmd(jsCode);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.WorkingDirectory = Path.GetDirectoryName(exePath);
            psi.EnvironmentVariables["ELECTRON_RUN_AS_NODE"] = "1";

            using (var p = new Process())
            {
                p.StartInfo = psi;
                var so = new StringBuilder();
                var se = new StringBuilder();
                p.OutputDataReceived += (s, e) => { if (e.Data != null) so.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) se.AppendLine(e.Data); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    stdout = so.ToString();
                    stderr = "超时 " + timeoutMs + "ms";
                    return -1;
                }
                p.WaitForExit(); // 等异步读取 flush
                stdout = so.ToString();
                stderr = se.ToString();
                return p.ExitCode;
            }
        }

        /// <summary>命令行引用：含空格/引号时用双引号包住，内部引号转义。</summary>
        static string QuoteForCmd(string s)
        {
            if (s.IndexOf(' ') < 0 && s.IndexOf('"') < 0 && s.IndexOf('\t') < 0) return s;
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }
    }
}
