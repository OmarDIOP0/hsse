using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace HSSE.Data.Seed;

/// <summary>
/// Fichiers de démonstration générés à la volée (aucune image ni PDF embarqué dans le dépôt) :
/// photos « terrain » stylisées en PNG et comptes-rendus en PDF minimal.
/// </summary>
internal static class DemoAssets
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Scène portuaire simple (ciel, mer ou quai, conteneurs) : variée selon <paramref name="seed"/>.</summary>
    public static byte[] Photo(int seed, int width = 640, int height = 420)
    {
        var random = new Random(seed);
        var pixels = new byte[height * (width * 3 + 1)];
        (byte R, byte G, byte B)[] skies = [(118, 167, 214), (240, 190, 140), (160, 170, 190), (98, 140, 200)];
        (byte R, byte G, byte B)[] boxes = [(62, 60, 144), (231, 0, 0), (213, 213, 221), (22, 163, 74), (217, 119, 6), (45, 40, 144), (110, 110, 114)];
        var sky = skies[random.Next(skies.Length)];
        var horizon = height * (45 + random.Next(15)) / 100;

        // Rectangles de conteneurs
        var rects = new List<(int X, int Y, int W, int H, (byte R, byte G, byte B) C)>();
        var baseY = height * 82 / 100;
        for (var x = random.Next(10, 40); x < width - 60; x += random.Next(70, 110))
        {
            var stack = random.Next(1, 4);
            for (var s = 0; s < stack; s++)
            {
                rects.Add((x, baseY - (s + 1) * 46, 64, 42, boxes[random.Next(boxes.Length)]));
            }
        }

        for (var y = 0; y < height; y++)
        {
            var row = y * (width * 3 + 1);
            pixels[row] = 0; // filtre PNG « None »
            for (var x = 0; x < width; x++)
            {
                (byte R, byte G, byte B) c;
                if (y < horizon)
                {
                    var t = (double)y / horizon;
                    c = ((byte)(sky.R * (1 - t * .35)), (byte)(sky.G * (1 - t * .25)), (byte)Math.Min(255, sky.B + 20 * t));
                }
                else if (y < baseY)
                {
                    c = (48, 64, 92); // mer / bassin
                }
                else
                {
                    c = (70, 70, 76); // quai
                    if ((x / 24 + y / 24) % 2 == 0) c = (76, 76, 82);
                }

                foreach (var r in rects)
                {
                    if (x >= r.X && x < r.X + r.W && y >= r.Y && y < r.Y + r.H)
                    {
                        c = (x - r.X) % 8 == 0 ? ((byte)(r.C.R * .8), (byte)(r.C.G * .8), (byte)(r.C.B * .8)) : r.C;
                    }
                }

                var i = row + 1 + x * 3;
                pixels[i] = c.R;
                pixels[i + 1] = c.G;
                pixels[i + 2] = c.B;
            }
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;  // 8 bits par canal
        header[9] = 2;  // RVB
        WriteChunk(png, "IHDR", header);

        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(pixels);
            }
            WriteChunk(png, "IDAT", compressed.ToArray());
        }

        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    /// <summary>PDF d'une page, texte en Helvetica (WinAnsi, accents français).</summary>
    public static byte[] Pdf(string title, IReadOnlyList<string> lines)
    {
        static string Escape(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

        var content = new StringBuilder();
        content.Append("BT /F1 18 Tf 56 780 Td (").Append(Escape(title)).Append(") Tj ET\n");
        var y = 740;
        foreach (var line in lines)
        {
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 11 Tf 56 {y} Td (").Append(Escape(line)).Append(") Tj ET\n");
            y -= 18;
        }

        var latin1 = Encoding.Latin1;
        var streamBytes = latin1.GetBytes(content.ToString());
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ];

        using var pdf = new MemoryStream();
        void Write(string s) => pdf.Write(latin1.GetBytes(s));
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Position);
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        offsets.Add(pdf.Position);
        Write(string.Create(CultureInfo.InvariantCulture, $"5 0 obj\n<< /Length {streamBytes.Length} >>\nstream\n"));
        pdf.Write(streamBytes);
        Write("\nendstream\nendobj\n");

        var xref = pdf.Position;
        Write("xref\n0 6\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write(string.Create(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n"));
        }
        Write(string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return pdf.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);

        var crc = 0xFFFFFFFFu;
        foreach (var b in typeBytes) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc ^ 0xFFFFFFFFu);
        stream.Write(crcBytes);
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
