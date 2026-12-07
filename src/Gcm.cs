/* AES-256-GCM via Windows CNG (BCrypt.dll)。
 *
 * 为什么不用 System.Security.Cryptography.AesGcm：
 *   那是 .NET Core 3.0+ 才有的类型，.NET Framework 4.8 里没有。
 *   为了能用 Windows 自带的 csc.exe 编出「双击就能跑、不装任何运行时」的小 exe，
 *   这里直接 P/Invoke 系统 CNG 接口。Windows 7 起就有，Win10/11 必定存在。
 */
using System;
using System.Runtime.InteropServices;

namespace WbExtractor
{
    internal static class Gcm
    {
        const string BCrypt = "bcrypt.dll";

        const uint BCRYPT_OBJECT_LENGTH = 0x00000001;
        const uint BCRYPT_CHAIN_MODE_GCM = 0x00000003;

        [DllImport(BCrypt, CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr phAlgorithm, string pszAlgId, string pszImplementation, uint dwFlags);

        [DllImport(BCrypt, SetLastError = true)]
        static extern int BCryptCloseAlgorithmProvider(IntPtr hAlgorithm, uint dwFlags);

        [DllImport(BCrypt, SetLastError = true)]
        static extern int BCryptSetProperty(IntPtr hObject, [MarshalAs(UnmanagedType.LPWStr)] string pszProperty,
            byte[] pbInput, int cbInput, int dwFlags);

        [DllImport(BCrypt, SetLastError = true)]
        static extern int BCryptGetProperty(IntPtr hObject, [MarshalAs(UnmanagedType.LPWStr)] string pszProperty,
            byte[] pbOutput, int cbOutput, out int pcbResult, int dwFlags);

        [DllImport(BCrypt, SetLastError = true)]
        static extern int BCryptGenerateSymmetricKey(IntPtr hAlgorithm, out IntPtr phKey,
            byte[] pbKeyObject, int cbKeyObject, byte[] pbSecret, int cbSecret, int dwFlags);

        [DllImport(BCrypt, SetLastError = true)]
        static extern int BCryptDestroyKey(IntPtr hKey);

        [StructLayout(LayoutKind.Sequential)]
        struct BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO
        {
            public int cbSize;
            public int dwInfoVersion;
            public IntPtr pbNonce;
            public int cbNonce;
            public IntPtr pbAuthData;
            public int cbAuthData;
            public IntPtr pbTag;
            public int cbTag;
            public IntPtr pbMacContext;
            public int cbMacContext;
            public int cbAAD;
            public long cbData;
            public int dwFlags;
        }

        [DllImport(BCrypt, SetLastError = true)]
        static extern int BCryptDecrypt(IntPtr hKey, byte[] pbInput, int cbInput,
            ref BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO pPaddingInfo,
            byte[] pbIV, int cbIV, byte[] pbOutput, int cbOutput, out int pcbResult, int dwFlags);

        [DllImport(BCrypt, SetLastError = true)]
        static extern int BCryptEncrypt(IntPtr hKey, byte[] pbInput, int cbInput,
            ref BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO pPaddingInfo,
            byte[] pbIV, int cbIV, byte[] pbOutput, int cbOutput, out int pcbResult, int dwFlags);

        static void Check(int status, string what)
        {
            if (status < 0) throw new InvalidOperationException(what + " 失败，NTSTATUS=0x" + status.ToString("X8"));
        }

        /// <summary>
        /// 取一个 ULONG 型属性（如 ObjectLength）。
        /// 不能传 pbOutput=NULL / cbOutput=0 —— 那种「探测长度」的调用方式下
        /// BCrypt 会返回 STATUS_BUFFER_TOO_SMALL(0xC0000023)，容易被当成真失败。
        /// 直接给一个够大的缓冲最省事。
        /// </summary>
        static int GetUlongProp(IntPtr alg, string name)
        {
            byte[] buf = new byte[8];
            int need;
            Check(BCryptGetProperty(alg, name, buf, buf.Length, out need, 0), "读取 " + name);
            return BitConverter.ToInt32(buf, 0);
        }

        /// <summary>AES-256-GCM 解密。tag 必须是 16 字节。</summary>
        public static byte[] Decrypt(byte[] key32, byte[] nonce12, byte[] aad, byte[] ciphertext, byte[] tag16)
        {
            IntPtr alg = IntPtr.Zero, key = IntPtr.Zero;
            IntPtr pNonce = IntPtr.Zero, pAad = IntPtr.Zero, pTag = IntPtr.Zero;
            try
            {
                Check(BCryptOpenAlgorithmProvider(out alg, "AES", null, 0), "BCryptOpenAlgorithmProvider");

                // 必须先设 chain mode，否则 BCryptGenerateSymmetricKey 会按 CBC 准备
                byte[] mode = System.Text.Encoding.Unicode.GetBytes("ChainingModeGCM\0");
                Check(BCryptSetProperty(alg, "ChainingMode", mode, mode.Length, 0), "设置 ChainingMode=GCM");

                int objLen = GetUlongProp(alg, "ObjectLength");
                byte[] keyObj = new byte[objLen];
                Check(BCryptGenerateSymmetricKey(alg, out key, keyObj, keyObj.Length, key32, key32.Length, 0), "BCryptGenerateSymmetricKey");

                pNonce = Marshal.AllocHGlobal(nonce12.Length);
                Marshal.Copy(nonce12, 0, pNonce, nonce12.Length);

                if (aad != null && aad.Length > 0)
                {
                    pAad = Marshal.AllocHGlobal(aad.Length);
                    Marshal.Copy(aad, 0, pAad, aad.Length);
                }

                pTag = Marshal.AllocHGlobal(tag16.Length);
                Marshal.Copy(tag16, 0, pTag, tag16.Length);

                var info = new BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO();
                info.cbSize = Marshal.SizeOf(typeof(BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO));
                info.dwInfoVersion = 1;
                info.pbNonce = pNonce;
                info.cbNonce = nonce12.Length;
                info.pbAuthData = pAad;
                info.cbAuthData = aad == null ? 0 : aad.Length;
                info.pbTag = pTag;
                info.cbTag = tag16.Length;

                byte[] output = new byte[ciphertext.Length];
                int produced;
                Check(BCryptDecrypt(key, ciphertext, ciphertext.Length, ref info, null, 0,
                    output, output.Length, out produced, 0), "BCryptDecrypt（密钥不对或数据损坏时会在这里失败）");

                if (produced != output.Length)
                {
                    byte[] trimmed = new byte[produced];
                    Buffer.BlockCopy(output, 0, trimmed, 0, produced);
                    return trimmed;
                }
                return output;
            }
            finally
            {
                if (pNonce != IntPtr.Zero) Marshal.FreeHGlobal(pNonce);
                if (pAad != IntPtr.Zero) Marshal.FreeHGlobal(pAad);
                if (pTag != IntPtr.Zero) Marshal.FreeHGlobal(pTag);
                if (key != IntPtr.Zero) BCryptDestroyKey(key);
                if (alg != IntPtr.Zero) BCryptCloseAlgorithmProvider(alg, 0);
            }
        }

        /// <summary>自检：用固定向量加密再解密，确认 CNG 这条链路通。</summary>
        public static bool SelfTest()
        {
            byte[] key = new byte[32];
            byte[] nonce = new byte[12];
            byte[] plain = System.Text.Encoding.UTF8.GetBytes("wb-selftest");
            for (int i = 0; i < 32; i++) key[i] = (byte)i;
            for (int i = 0; i < 12; i++) nonce[i] = (byte)(i * 7);

            IntPtr alg = IntPtr.Zero, hKey = IntPtr.Zero;
            IntPtr pNonce = IntPtr.Zero, pTag = IntPtr.Zero;
            try
            {
                Check(BCryptOpenAlgorithmProvider(out alg, "AES", null, 0), "open");
                byte[] mode = System.Text.Encoding.Unicode.GetBytes("ChainingModeGCM\0");
                Check(BCryptSetProperty(alg, "ChainingMode", mode, mode.Length, 0), "mode");
                int objLen = GetUlongProp(alg, "ObjectLength");
                byte[] keyObj = new byte[objLen];
                Check(BCryptGenerateSymmetricKey(alg, out hKey, keyObj, keyObj.Length, key, key.Length, 0), "BCryptGenerateSymmetricKey");

                pNonce = Marshal.AllocHGlobal(12);
                Marshal.Copy(nonce, 0, pNonce, 12);
                pTag = Marshal.AllocHGlobal(16);
                for (int i = 0; i < 16; i++) Marshal.WriteByte(pTag, i, 0);

                var info = new BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO();
                info.cbSize = Marshal.SizeOf(typeof(BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO));
                info.dwInfoVersion = 1;
                info.pbNonce = pNonce; info.cbNonce = 12;
                info.pbTag = pTag; info.cbTag = 16;

                byte[] ct = new byte[plain.Length];
                int produced;
                Check(BCryptEncrypt(hKey, plain, plain.Length, ref info, null, 0, ct, ct.Length, out produced, 0), "encrypt");

                byte[] tag = new byte[16];
                Marshal.Copy(pTag, tag, 0, 16);

                byte[] back = Decrypt(key, nonce, null, ct, tag);
                return System.Text.Encoding.UTF8.GetString(back) == "wb-selftest";
            }
            finally
            {
                if (pNonce != IntPtr.Zero) Marshal.FreeHGlobal(pNonce);
                if (pTag != IntPtr.Zero) Marshal.FreeHGlobal(pTag);
                if (hKey != IntPtr.Zero) BCryptDestroyKey(hKey);
                if (alg != IntPtr.Zero) BCryptCloseAlgorithmProvider(alg, 0);
            }
        }
    }
}
