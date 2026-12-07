/* 把一张 PNG 转成多尺寸 .ico。
 *
 * 为什么要自己写：本机没有 ImageMagick、没有 ffmpeg、也没有 .NET SDK（只有 Windows 自带的
 * .NET Framework 4.8 与 csc.exe）。System.Drawing 能解码 PNG 并缩放到各尺寸，
 * 但 .NET 的 Icon 类只会「读」不会「写」，所以 ICO 容器格式自己拼。
 *
 * ICO 要两种内嵌格式：
 *   - 大尺寸（192/256）用 PNG 压缩，否则单张位图就 256KB；
 *   - 小尺寸（<=128）用 32bpp DIB，因为部分旧版外壳代码对 PNG 小图标支持不好。
 *
 * 用法：IconBuilder.exe <输入.png> <输出.ico>
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class IconBuilder
{
    // 只留 Windows 外壳真正会取的尺寸：任务栏 16/24、资源管理器 32/48、
    // Alt+Tab 与桌面 64/128、大图标视图 256。多余层级只是白占体积。
    static readonly int[] Sizes = new int[] { 16, 24, 32, 48, 64, 128, 256 };

    static int Main(string[] a)
    {
        if (a.Length < 2)
        {
            Console.Error.WriteLine("用法: IconBuilder.exe <输入.png> <输出.ico>");
            return 2;
        }
        string src = a[0], dst = a[1];

        try
        {
            using (var original = Image.FromFile(src))
            {
                Console.WriteLine("源图: " + original.Width + "x" + original.Height + "  " + original.PixelFormat);

                var entries = new List<byte[]>();
                foreach (int s in Sizes)
                {
                    using (var bmp = Render(original, s))
                    {
                        byte[] payload = s >= 192 ? EncodePng(bmp) : EncodeDib(bmp);
                        entries.Add(payload);
                        Console.WriteLine("  " + s.ToString().PadLeft(3) + "px  " + payload.Length.ToString().PadLeft(7) + " B  " +
                            (s >= 192 ? "PNG" : "DIB"));
                    }
                }

                WriteIco(dst, entries);
                Console.WriteLine("写出: " + dst + "  " + new FileInfo(dst).Length + " B");
                return 0;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("失败: " + e.Message);
            return 1;
        }
    }

    /// <summary>高质量缩放。图标里人脸是主体，用 HighQualityBicubic + 预乘 alpha 边。</summary>
    static Bitmap Render(Image src, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            // 居中裁成正方形再缩放，避免非方图被拉扁
            int side = Math.Min(src.Width, src.Height);
            var rect = new Rectangle((src.Width - side) / 2, (src.Height - side) / 2, side, side);
            using (var attr = new ImageAttributes())
            {
                attr.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, size, size), rect.X, rect.Y, rect.Width, rect.Height, GraphicsUnit.Pixel, attr);
            }
        }
        return bmp;
    }

    static byte[] EncodePng(Bitmap bmp)
    {
        using (var ms = new MemoryStream())
        {
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    /// <summary>32bpp DIB：BITMAPINFOHEADER + 自下而上的 BGRA 像素 + AND 掩码。</summary>
    static byte[] EncodeDib(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        int maskStride = ((w + 31) / 32) * 4;
        int maskBytes = maskStride * h;

        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            // BITMAPINFOHEADER
            bw.Write(40);            // biSize
            bw.Write(w);             // biWidth
            bw.Write(h * 2);         // biHeight：DIB 高度 = 图像 + 掩码
            bw.Write((short)1);      // biPlanes
            bw.Write((short)32);     // biBitCount
            bw.Write(0);             // biCompression = BI_RGB
            bw.Write(w * h * 4 + maskBytes); // biSizeImage
            bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);

            // 像素：BGRA，自下而上
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[w * 4];
                for (int y = h - 1; y >= 0; y--)
                {
                    IntPtr p = new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride);
                    System.Runtime.InteropServices.Marshal.Copy(p, row, 0, row.Length);
                    bw.Write(row);
                }
            }
            finally { bmp.UnlockBits(data); }

            // AND 掩码：全 0（完全由 alpha 决定），但长度必须补齐
            bw.Write(new byte[maskBytes]);
            bw.Flush();
            return ms.ToArray();
        }
    }

    static void WriteIco(string path, List<byte[]> payloads)
    {
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((short)0);              // reserved
            bw.Write((short)1);              // type = icon
            bw.Write((short)payloads.Count);

            int offset = 6 + 16 * payloads.Count;
            for (int i = 0; i < payloads.Count; i++)
            {
                int s = Sizes[i];
                bw.Write((byte)(s >= 256 ? 0 : s));  // 宽：256 记作 0
                bw.Write((byte)(s >= 256 ? 0 : s));  // 高
                bw.Write((byte)0);                   // 调色板数
                bw.Write((byte)0);                   // reserved
                bw.Write((short)1);                  // planes
                bw.Write((short)32);                 // bpp
                bw.Write(payloads[i].Length);
                bw.Write(offset);
                offset += payloads[i].Length;
            }
            foreach (var p in payloads) bw.Write(p);
        }
    }
}
