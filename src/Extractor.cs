/* 从本机凭据文件里读出账号。
 *
 * 两个来源：1) 客户端自己的 auth\*.info（令牌被 $wbEncrypted 包着）
 *          2) 本机令牌仓 vault\*.json（明文，体积更小，字段名不同）
 * 同一账号会在两处各出现一次，按 uid + domain 去重，保留到期更晚的那份。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace WbExtractor
{
    internal static class Extractor
    {
        /// <summary>
        /// 已知安装位置。这里只放「相对用户目录 / 环境变量」的通用位置，
        /// 不放任何一台具体机器的绝对路径（本项目要能直接公开）。
        /// 用户装在别处时用 --exe 指定，或靠下面的浅扫兜底。
        /// </summary>
        public static string[] KnownExePaths()
        {
            var list = new List<string>();
            string[] names = new string[] { "WorkBuddy.exe", "WorkBuddyAI.exe" };

            string[] roots = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local", "Programs")
            };

            for (int i = 0; i < roots.Length; i++)
            {
                if (string.IsNullOrEmpty(roots[i])) continue;
                for (int j = 0; j < names.Length; j++)
                {
                    list.Add(Path.Combine(roots[i], "WorkBuddy", names[j]));
                    list.Add(Path.Combine(roots[i], "WorkBuddyAI", names[j]));
                }
            }
            return list.ToArray();
        }

        static string _cachedExe;

        public static string AuthDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodeBuddyExtension", "Data", "Public", "auth");
        }

        public static string VaultDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".dsh", "workbuddy-vault");
        }

        public static string FindClientExe(bool verbose = false)
        {
            if (_cachedExe != null) return _cachedExe;

            foreach (var p in KnownExePaths())
            {
                if (verbose) Console.Error.WriteLine("[debug] 检查 " + p + " -> " + File.Exists(p));
                if (File.Exists(p)) { _cachedExe = p; return p; }
            }

            // 兜底：在几个常见根目录里浅扫（深度 4，跳过系统目录）
            foreach (var root in new string[] {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local") })
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                string hit = Scan(root, 4);
                if (hit != null) { _cachedExe = hit; return hit; }
            }
            return null;
        }

        static string Scan(string dir, int depth)
        {
            if (depth <= 0) return null;
            try
            {
                foreach (var f in Directory.GetFiles(dir, "WorkBuddy*.exe"))
                {
                    string n = Path.GetFileName(f).ToLowerInvariant();
                    if (n == "workbuddy.exe" || n == "workbuddyai.exe") return f;
                }
                foreach (var d in Directory.GetDirectories(dir))
                {
                    string n = Path.GetFileName(d).ToLowerInvariant();
                    if (n == "windows" || n == "system32" || n == "node_modules" || n.StartsWith("$")) continue;
                    string hit = Scan(d, depth - 1);
                    if (hit != null) return hit;
                }
            }
            catch { }
            return null;
        }

        public static ExtractResult Run(string forcedExe, bool verbose)
        {
            var result = new ExtractResult();
            result.authDir = AuthDirectory();

            string exe = forcedExe ?? FindClientExe(verbose);
            result.clientExe = exe;

            if (exe == null || !File.Exists(exe))
                throw new ExtractorException("没有找到 WorkBuddy 客户端可执行文件。用 --exe 指定，或先安装客户端。");

            KeyResult key = null;
            try
            {
                key = KeyProvider.Get(exe, verbose);
                result.keyId = key.KeyId;
                result.keySource = key.Source;
            }
            catch (ExtractorException e)
            {
                // 拿不到密钥不算致命：vault 里是明文，仍能出账号。
                result.keySource = "失败（" + e.Message + "）";
                if (verbose) Console.Error.WriteLine("[debug] 密钥获取失败，仅读明文仓");
            }

            // 1) 客户端 auth 目录
            if (Directory.Exists(result.authDir))
            {
                foreach (var f in Directory.GetFiles(result.authDir, "*.info").OrderBy(x => x))
                {
                    var rep = new SourceReport { path = f, kind = "desktop-auth" };
                    try
                    {
                        var list = ParseInfoFile(f, key, rep);
                        result.accounts.AddRange(list);
                        rep.ok = true;
                    }
                    catch (Exception e)
                    {
                        rep.ok = false;
                        rep.note = e.Message;
                    }
                    result.sources.Add(rep);
                }
            }
            else
            {
                result.sources.Add(new SourceReport { path = result.authDir, kind = "desktop-auth", ok = false, note = "目录不存在" });
            }

            // 2) 本机令牌仓（明文）
            string vault = VaultDirectory();
            if (Directory.Exists(vault))
            {
                foreach (var f in Directory.GetFiles(vault, "*.json", SearchOption.AllDirectories).OrderBy(x => x))
                {
                    if (Path.GetFileName(f).StartsWith("_")) continue;
                    var rep = new SourceReport { path = f, kind = "vault" };
                    try
                    {
                        var a = ParseVaultFile(f);
                        if (a != null) { result.accounts.Add(a); rep.ok = true; }
                        else { rep.ok = false; rep.note = "不是令牌仓文件"; }
                    }
                    catch (Exception e) { rep.ok = false; rep.note = e.Message; }
                    result.sources.Add(rep);
                }
            }

            result.accounts = Dedupe(result.accounts);
            return result;
        }

        /* ---------------- 客户端 auth\*.info ---------------- */

        static List<Account> ParseInfoFile(string path, KeyResult key, SourceReport rep)
        {
            var list = new List<Account>();
            string text = File.ReadAllText(path, Encoding.UTF8);
            var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            ser.MaxJsonLength = 8 * 1024 * 1024;
            var root = ser.DeserializeObject(text) as Dictionary<string, object>;
            if (root == null) throw new ExtractorException("不是 JSON 对象");

            Dictionary<string, object> auth = GetDict(root, "auth");
            if (auth == null && root.ContainsKey("accessToken")) auth = root; // 少数版本扁平

            if (auth == null) throw new ExtractorException("没有 auth 段");

            // 先解出 access / refresh；两者都是 $wbEncrypted 包装
            object rawAccess = auth.ContainsKey("accessToken") ? auth["accessToken"] : null;
            object rawRefresh = auth.ContainsKey("refreshToken") ? auth["refreshToken"] : null;

            int decrypted = 0;
            string access = OpenText(rawAccess, key, ref decrypted);
            string refresh = OpenText(rawRefresh, key, ref decrypted);

            var acct = BuildFromAuth(auth, access, refresh, path);
            if (acct == null) throw new ExtractorException("缺少 accessToken（解密字段 " + decrypted + "）");

            rep.decrypted = decrypted;
            rep.note = "解密 " + decrypted + " 个字段";

            // 文件里还可能有 accounts / allAccounts 数组，各自带 accessToken
            foreach (var keyName in new string[] { "accounts", "allAccounts" })
            {
                var arr = GetList(root, keyName);
                if (arr == null) continue;
                foreach (var item in arr)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    var inner = GetDict(d, "auth") ?? d;
                    object ia = inner.ContainsKey("accessToken") ? inner["accessToken"] : null;
                    object ir = inner.ContainsKey("refreshToken") ? inner["refreshToken"] : null;
                    if (ia == null) continue;
                    int tmp = 0;
                    string at = OpenText(ia, key, ref tmp);
                    string rt = OpenText(ir, key, ref tmp);
                    var extra = BuildFromAuth(inner, at, rt, path);
                    if (extra != null) list.Add(extra);
                }
            }

            if (list.Count == 0) list.Add(acct);
            else if (acct != null) list.Insert(0, acct);

            return list;
        }

        static Account BuildFromAuth(Dictionary<string, object> auth, string access, string refresh, string path)
        {
            if (string.IsNullOrEmpty(access)) return null;

            var a = new Account();
            a.accessToken = access;
            a.refreshToken = refresh ?? "";
            a.source = path;
            a.domain = Str(auth, "domain");
            a.expiresAt = Program.ToMillis(auth.ContainsKey("expiresAt") ? auth["expiresAt"] : null);
            a.refreshExpiresAt = Program.ToMillis(auth.ContainsKey("refreshExpiresAt") ? auth["refreshExpiresAt"] : null);
            a.uid = Str(auth, "uid");
            a.uin = Str(auth, "uin");
            a.nickname = Str(auth, "nickname");

            FillFromJwt(a);

            if (a.expiresAt <= 0)
            {
                long sec = Str(auth, "expiresIn") == "" ? 0 : ParseLong(Str(auth, "expiresIn"));
                if (sec > 0) a.expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + sec * 1000;
            }
            if (a.refreshExpiresAt <= 0)
            {
                long sec = Str(auth, "refreshExpiresIn") == "" ? 0 : ParseLong(Str(auth, "refreshExpiresIn"));
                if (sec > 0) a.refreshExpiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + sec * 1000;
            }

            if (a.domain == "") a.domain = a.region == "intl" ? "www.workbuddy.ai" : "www.workbuddy.cn";
            a.region = Program.RegionOf(a.domain);
            if (a.nickname == "") a.nickname = Program.MaskPhone(JwtString(a.accessToken, "preferred_username"));
            else a.nickname = Program.MaskPhone(a.nickname);
            return a;
        }

        static string OpenText(object raw, KeyResult key, ref int count)
        {
            if (raw == null) return "";
            var d = raw as Dictionary<string, object>;
            if (d != null && d.ContainsKey("$wbEncrypted"))
            {
                if (key == null) throw new ExtractorException("字段是加密的，但没拿到密钥");
                string plain = OpenField(d, key.Key);
                count++;
                return plain;
            }
            return Convert.ToString(raw) ?? "";
        }

        /// <summary>解一个 {$wbEncrypted:1, envelope:"<base64>"} 包装。</summary>
        internal static string OpenField(Dictionary<string, object> wrapper, byte[] key32)
        {
            string envB64 = Str(wrapper, "envelope");
            if (envB64 == "") throw new ExtractorException("信封为空");

            var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            var env = ser.DeserializeObject(Encoding.UTF8.GetString(Program.B64(envB64))) as Dictionary<string, object>;
            if (env == null) throw new ExtractorException("信封不是 JSON 对象");

            string keyId = Str(env, "keyId");
            string nonceB64 = Str(env, "nonce");
            string ctB64 = Str(env, "ciphertext");
            string tagB64 = Str(env, "authTag");
            string scheme = Str(env, "scheme");
            int suite = (int)ParseLong(Str(env, "suite"));

            if (keyId == "" || nonceB64 == "" || ctB64 == "" || tagB64 == "")
                throw new ExtractorException("信封缺字段");
            if (suite != 1) throw new ExtractorException("未知 cipher suite: " + suite);

            byte[] nonce = Program.B64(nonceB64);
            byte[] ct = Program.B64(ctB64);
            byte[] tag = Program.B64(tagB64);
            if (nonce.Length != 12) throw new ExtractorException("nonce 应为 12 字节，实际 " + nonce.Length);
            if (tag.Length != 16) throw new ExtractorException("authTag 应为 16 字节，实际 " + tag.Length);

            byte[] aad = Program.BuildAad(keyId, suite, scheme);
            byte[] plain = Gcm.Decrypt(key32, nonce, aad, ct, tag);
            return Encoding.UTF8.GetString(plain);
        }

        /* ---------------- vault\*.json（明文） ---------------- */

        static Account ParseVaultFile(string path)
        {
            string text = File.ReadAllText(path, Encoding.UTF8);
            var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            ser.MaxJsonLength = 8 * 1024 * 1024;
            var root = ser.DeserializeObject(text) as Dictionary<string, object>;
            if (root == null) return null;

            var auth = GetDict(root, "auth");
            if (auth == null) return null;
            string access = Str(auth, "accessToken");
            if (access == "") return null;

            var acct = GetDict(root, "account");
            var a = new Account();
            a.accessToken = access;
            a.refreshToken = Str(auth, "refreshToken");
            a.source = path;
            a.domain = Str(auth, "domain");
            a.expiresAt = Program.ToMillis(auth.ContainsKey("expiresAt") ? auth["expiresAt"] : null);
            a.refreshExpiresAt = Program.ToMillis(auth.ContainsKey("refreshExpiresAt") ? auth["refreshExpiresAt"] : null);

            if (acct != null)
            {
                a.uid = Str(acct, "uid");
                a.uin = Str(acct, "uin");
                a.nickname = Str(acct, "nickname");
            }

            FillFromJwt(a);
            if (a.expiresAt <= 0) a.expiresAt = Program.ToMillis(auth.ContainsKey("expiresAt") ? auth["expiresAt"] : null);
            if (a.domain == "") a.domain = a.region == "intl" ? "www.workbuddy.ai" : "www.workbuddy.cn";
            a.region = Program.RegionOf(a.domain);
            a.nickname = Program.MaskPhone(a.nickname == "" ? JwtString(a.accessToken, "preferred_username") : a.nickname);
            return a;
        }

        /* ---------------- 共用 ---------------- */

        static void FillFromJwt(Account a)
        {
            var payload = JwtPayload(a.accessToken);
            if (payload == null) return;
            if (string.IsNullOrEmpty(a.uid)) a.uid = JwtStr(payload, "sub");
            if (string.IsNullOrEmpty(a.nickname)) a.nickname = JwtStr(payload, "preferred_username");
            if (a.expiresAt <= 0) a.expiresAt = Program.ToMillis(payload.ContainsKey("exp") ? payload["exp"] : null);
            string ts = JwtStr(payload, "token_source");
            if (ts != "") a.tokenSource = ts;
            string iss = JwtStr(payload, "iss");
            if (a.domain == "" && iss.Contains(".ai")) a.region = "intl";
        }

        internal static Dictionary<string, object> JwtPayload(string token)
        {
            try
            {
                var parts = token.Split('.');
                if (parts.Length < 2) return null;
                var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                return ser.DeserializeObject(Encoding.UTF8.GetString(Program.B64(parts[1]))) as Dictionary<string, object>;
            }
            catch { return null; }
        }

        static string JwtString(string token, string field)
        {
            var p = JwtPayload(token);
            return p == null ? "" : JwtStr(p, field);
        }

        static string JwtStr(Dictionary<string, object> d, string k)
        {
            return d != null && d.ContainsKey(k) ? (Convert.ToString(d[k]) ?? "") : "";
        }

        static List<Account> Dedupe(List<Account> src)
        {
            var map = new Dictionary<string, Account>();
            foreach (var a in src)
            {
                string k = (a.uid ?? "") + "|" + (a.domain ?? "").ToLowerInvariant();
                Account old;
                if (!map.TryGetValue(k, out old)) { map[k] = a; continue; }
                if (a.expiresAt > old.expiresAt) map[k] = a;
            }
            var list = map.Values.ToList();
            list.Sort((x, y) => y.expiresAt.CompareTo(x.expiresAt));
            return list;
        }

        static Dictionary<string, object> GetDict(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k)) return null;
            return d[k] as Dictionary<string, object>;
        }

        static List<object> GetList(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k)) return null;
            return d[k] as List<object>;
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return "";
            return Convert.ToString(d[k], System.Globalization.CultureInfo.InvariantCulture) ?? "";
        }

        static long ParseLong(string s)
        {
            long v;
            if (long.TryParse(s, out v)) return v;
            double dv;
            if (double.TryParse(s, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out dv)) return (long)dv;
            return 0;
        }
    }
}
