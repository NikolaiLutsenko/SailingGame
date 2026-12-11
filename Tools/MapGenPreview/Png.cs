using System;
using System.IO;
using System.IO.Compression;

namespace MapGenPreview
{
    /// <summary>Minimal RGB image with a PNG writer (no System.Drawing) and a tiny pixel font for labels.</summary>
    sealed class Image
    {
        public readonly int W, H;
        public readonly byte[] Rgb;

        public Image(int w, int h, byte r = 0, byte g = 0, byte b = 0)
        {
            W = w; H = h; Rgb = new byte[w * h * 3];
            for (int i = 0; i < w * h; i++) { Rgb[i * 3] = r; Rgb[i * 3 + 1] = g; Rgb[i * 3 + 2] = b; }
        }

        public void Set(int x, int y, float r, float g, float b)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) return;
            int k = (y * W + x) * 3;
            Rgb[k] = B(r); Rgb[k + 1] = B(g); Rgb[k + 2] = B(b);
        }

        public void Blend(int x, int y, float r, float g, float b, float a)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) return;
            int k = (y * W + x) * 3;
            Rgb[k] = B(Rgb[k] + (r - Rgb[k]) * a);
            Rgb[k + 1] = B(Rgb[k + 1] + (g - Rgb[k + 1]) * a);
            Rgb[k + 2] = B(Rgb[k + 2] + (b - Rgb[k + 2]) * a);
        }

        public void Fill(int x0, int y0, int w, int h, float r, float g, float b)
        {
            for (int y = y0; y < y0 + h; y++) for (int x = x0; x < x0 + w; x++) Set(x, y, r, g, b);
        }

        public void Paste(Image src, int ox, int oy)
        {
            for (int y = 0; y < src.H; y++)
            {
                int ty = oy + y;
                if (ty < 0 || ty >= H) continue;
                for (int x = 0; x < src.W; x++)
                {
                    int tx = ox + x;
                    if (tx < 0 || tx >= W) continue;
                    Array.Copy(src.Rgb, (y * src.W + x) * 3, Rgb, (ty * W + tx) * 3, 3);
                }
            }
        }

        static byte B(float v) => (byte)(v < 0f ? 0 : v > 255f ? 255 : v + 0.5f);

        // ---- 3×5 font: digits, a few letters and signs
        static readonly string Glyphs = "0123456789.#-mSCMkv ABDEFGHIJLNOPQRTUWXYZ";
        static readonly string[] Font =
        {
            "111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001",
            "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111",
            "000000000000010", "101111101111101", "000000111000000", "000000111111101", "111100111001111",
            "111100100100111", "101111111101101", "100101110101101", "000101101101010", "000000000000000",
            // capitals for the sheet's captions (theme, style)
            "010101111101101", "110101110101110", "110101101101110", "111100110100111", "111100110100100", "011100101101011",
            "101101111101101", "111010010010111", "001001001101010", "100100100100111", "110101101101101", "010101101101010",
            "110101110100100", "010101101110011", "110101110101101", "111010010010010", "101101101101111", "101101101111101",
            "101101010101101", "101101010010010", "111001010100111",
        };

        public void Text(int x, int y, string s, int scale, float r, float g, float b, bool outline = true)
        {
            if (outline)
                for (int oy = -1; oy <= 1; oy++) for (int ox = -1; ox <= 1; ox++)
                    if (ox != 0 || oy != 0) TextRaw(x + ox, y + oy, s, scale, 0, 0, 0);
            TextRaw(x, y, s, scale, r, g, b);
        }

        void TextRaw(int x, int y, string s, int scale, float r, float g, float b)
        {
            foreach (char c in s)
            {
                int gi = Glyphs.IndexOf(c);
                if (gi >= 0)
                {
                    string f = Font[gi];
                    for (int row = 0; row < 5; row++)
                        for (int col = 0; col < 3; col++)
                            if (f[row * 3 + col] == '1')
                                Fill(x + col * scale, y + row * scale, scale, scale, r, g, b);
                }
                x += 4 * scale;
            }
        }

        // ---- PNG
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            using var fs = File.Create(path);
            fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            var ihdr = new byte[13];
            BE(ihdr, 0, W); BE(ihdr, 4, H);
            ihdr[8] = 8; ihdr[9] = 2;   // 8-bit RGB
            Chunk(fs, "IHDR", ihdr);
            using (var raw = new MemoryStream())
            {
                using (var z = new ZLibStream(raw, CompressionLevel.Optimal, true))
                    for (int y = 0; y < H; y++)
                    {
                        z.WriteByte(0);
                        z.Write(Rgb, y * W * 3, W * 3);
                    }
                Chunk(fs, "IDAT", raw.ToArray());
            }
            Chunk(fs, "IEND", Array.Empty<byte>());
        }

        static void BE(byte[] b, int o, int v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

        static uint[] crcTable;
        static uint Crc(byte[] type, byte[] data)
        {
            if (crcTable == null)
            {
                crcTable = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    crcTable[n] = c;
                }
            }
            uint crc = 0xFFFFFFFFu;
            foreach (var bt in type) crc = crcTable[(crc ^ bt) & 0xFF] ^ (crc >> 8);
            foreach (var bt in data) crc = crcTable[(crc ^ bt) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        static void Chunk(Stream s, string type, byte[] data)
        {
            var len = new byte[4]; BE(len, 0, data.Length);
            var t = System.Text.Encoding.ASCII.GetBytes(type);
            s.Write(len); s.Write(t); s.Write(data);
            var crc = new byte[4]; BE(crc, 0, (int)Crc(t, data));
            s.Write(crc);
        }
    }
}
