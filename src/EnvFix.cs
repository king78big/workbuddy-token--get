/* .NET Framework 的环境变量陷阱。
 *
 * ProcessStartInfo 的每个构造函数都会做这件事：
 *     foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
 *         environmentVariables.Add((string)e.Key, (string)e.Value);
 * 而 environmentVariables 是 StringDictionary —— **大小写不敏感**。
 *
 * 于是当进程环境里同时存在 NO_PROXY 与 no_proxy（Windows 环境变量本身是
 * 大小写不敏感的，但注册表/父进程可以塞进两个不同写法），Add 会抛
 *     ArgumentException: 已添加项。字典中的关键字:"NO_PROXY" 所添加的关键字:"no_proxy"
 * 而且是在 new ProcessStartInfo() 那一刻就炸，连 try/catch 都挡不住调用方。
 *
 * .NET Core 修了这个（用的是 case-sensitive 的字典 + 去重），.NET Framework 4.8 没有。
 * 唯一稳的做法：在进程启动最早期，把自己环境里的重名项去掉一份。
 * 子进程继承的是「我们这份」，去掉一份对客户端取密钥没有任何影响。
 */
using System;
using System.Collections;
using System.Collections.Generic;

namespace WbExtractor
{
    internal static class EnvFix
    {
        static bool _done;

        /// <summary>必须早于任何 new ProcessStartInfo()。</summary>
        public static void Normalize()
        {
            if (_done) return;
            _done = true;

            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var drop = new List<string>();

                foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
                {
                    string k = e.Key as string;
                    if (string.IsNullOrEmpty(k)) continue;
                    if (!seen.Add(k)) drop.Add(k);   // 已经出现过同名的（忽略大小写）→ 这个多余
                }

                foreach (var k in drop)
                {
                    try { Environment.SetEnvironmentVariable(k, null); } catch { }
                }
            }
            catch
            {
                // 拿不到环境变量也不该让程序起不来；退化成「可能仍会撞」。
            }
        }

        /// <summary>临时改一个环境变量，返回还原用的委托。避免碰 ProcessStartInfo.EnvironmentVariables。</summary>
        public static Action SetTemp(string name, string value)
        {
            string old = null;
            try { old = Environment.GetEnvironmentVariable(name); } catch { }
            try { Environment.SetEnvironmentVariable(name, value); } catch { }
            return () =>
            {
                try { Environment.SetEnvironmentVariable(name, old); } catch { }
            };
        }
    }
}
