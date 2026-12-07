/* 体检：真打一次接口，看令牌还活着没有。
 *
 * 为什么不能只看 JWT 的 exp：实测遇到过 exp 还没到、服务端已经作废的令牌。
 * 唯一可信的判定是带三个鉴权头请求 /v2/accounts，返回 200 且 JSON 里 code==0。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace WbExtractor
{
    internal static class Verifier
    {
        public static void VerifyAll(List<Account> accounts, bool verbose)
        {
            // 并行没意义：目标服务端对同 IP 的并发有限制，串行 3~4 个账号也就一两秒。
            foreach (var a in accounts)
            {
                try
                {
                    string note;
                    bool ok = Verify(a, out note, verbose);
                    a.status = ok ? "ok" : "bad";
                    a.statusNote = note;
                }
                catch (Exception e)
                {
                    a.status = "bad";
                    a.statusNote = e.Message;
                }
            }
        }

        public static bool Verify(Account a, out string note, bool verbose)
        {
            note = "";
            if (string.IsNullOrEmpty(a.accessToken)) { note = "没有 access_token"; return false; }
            if (string.IsNullOrEmpty(a.domain)) { note = "没有 domain"; return false; }

            string url = "https://" + a.domain + "/v2/accounts";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                req.UserAgent = "wb-extract/" + Version.Text;
                req.Headers["Authorization"] = "Bearer " + a.accessToken;
                req.Headers["X-Access-Token"] = a.accessToken;
                req.Headers["X-Domain"] = a.domain;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    int code = ReadCode(body);
                    if (verbose) Console.Error.WriteLine("[debug] verify " + a.domain + " http=" + (int)resp.StatusCode + " code=" + code);
                    if ((int)resp.StatusCode == 200 && code == 0) { return true; }
                    note = "HTTP " + (int)resp.StatusCode + (code >= 0 ? " / code " + code : "");
                    return false;
                }
            }
            catch (WebException we)
            {
                var hr = we.Response as HttpWebResponse;
                if (hr != null)
                {
                    note = "HTTP " + (int)hr.StatusCode + "（令牌已失效）";
                    if (verbose) Console.Error.WriteLine("[debug] verify " + a.domain + " -> " + note);
                    return false;
                }
                note = we.Message;
                return false;
            }
            catch (Exception e)
            {
                note = e.Message;
                return false;
            }
        }

        /// <summary>从响应体里抠出最外层的 code，抠不到返回 -1。</summary>
        static int ReadCode(string body)
        {
            if (string.IsNullOrEmpty(body)) return -1;
            int i = body.IndexOf("\"code\"", StringComparison.Ordinal);
            if (i < 0) return -1;
            int j = body.IndexOf(':', i);
            if (j < 0) return -1;
            j++;
            while (j < body.Length && (body[j] == ' ' || body[j] == '\t')) j++;
            int start = j;
            if (start < body.Length && (body[start] == '-' || (body[start] >= '0' && body[start] <= '9')))
            {
                while (j < body.Length && ((body[j] >= '0' && body[j] <= '9') || body[j] == '-')) j++;
                int v;
                if (int.TryParse(body.Substring(start, j - start), out v)) return v;
            }
            return -1;
        }

        /* 续期：POST /v2/plugin/auth/token/refresh
         * 头必须是 X-Refresh-Token / X-Auth-Refresh-Source / X-Domain，
         * 且绝对不能带 Authorization —— 带了服务端回 403 access_denied。
         * 另外 refresh_token 本身会轮换，拿到新的必须整份换掉。 */
        public static bool Refresh(Account a, out string note, bool verbose)
        {
            note = "";
            if (string.IsNullOrEmpty(a.refreshToken)) { note = "没有 refresh_token"; return false; }
            string host = string.IsNullOrEmpty(a.domain) ? "www.workbuddy.cn" : a.domain;
            string url = "https://" + host + "/v2/plugin/auth/token/refresh";

            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                req.UserAgent = "wb-extract/" + Version.Text;
                req.Headers["X-Refresh-Token"] = a.refreshToken;
                req.Headers["X-Auth-Refresh-Source"] = "plugin";
                req.Headers["X-Domain"] = host;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                byte[] payload = Encoding.UTF8.GetBytes("{}");
                req.ContentLength = payload.Length;
                using (var s = req.GetRequestStream()) s.Write(payload, 0, payload.Length);

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    if (verbose) Console.Error.WriteLine("[debug] refresh " + host + " http=" + (int)resp.StatusCode + " len=" + body.Length);

                    var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                    var root = ser.DeserializeObject(body) as Dictionary<string, object>;
                    if (root == null) { note = "响应不是 JSON 对象"; return false; }
                    if (root.ContainsKey("code") && Convert.ToInt32(root["code"]) != 0)
                    {
                        note = "code " + root["code"] + (root.ContainsKey("msg") ? "：" + root["msg"] : "");
                        return false;
                    }
                    var data = root.ContainsKey("data") ? root["data"] as Dictionary<string, object> : null;
                    if (data == null) { note = "响应里没有 data"; return false; }

                    string at = data.ContainsKey("accessToken") ? Convert.ToString(data["accessToken"]) : "";
                    string rt = data.ContainsKey("refreshToken") ? Convert.ToString(data["refreshToken"]) : "";
                    if (string.IsNullOrEmpty(at)) { note = "响应里没有 accessToken"; return false; }

                    a.accessToken = at;
                    if (!string.IsNullOrEmpty(rt)) a.refreshToken = rt; // refresh 会轮换
                    if (data.ContainsKey("expiresIn")) a.expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + Convert.ToInt64(data["expiresIn"]) * 1000;
                    if (data.ContainsKey("refreshExpiresIn")) a.refreshExpiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + Convert.ToInt64(data["refreshExpiresIn"]) * 1000;
                    if (data.ContainsKey("domain") && !string.IsNullOrEmpty(Convert.ToString(data["domain"]))) a.domain = Convert.ToString(data["domain"]);
                    a.status = "ok";
                    a.statusNote = "已续期";
                    note = "已续期";
                    return true;
                }
            }
            catch (WebException we)
            {
                var hr = we.Response as HttpWebResponse;
                note = hr != null ? "HTTP " + (int)hr.StatusCode : we.Message;
                return false;
            }
            catch (Exception e) { note = e.Message; return false; }
        }
    }
}
