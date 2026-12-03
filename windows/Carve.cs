using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace Recovery
{
    public static class Carve
    {
        const int Block = 1024 * 1024;
        static readonly byte[] png = { 137, 80, 78, 71, 13, 10, 26, 10 },
                               pngEnd = { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 };
        static bool Bytes(byte[] b, int p, byte[] signature, int available)
        {
            if (available < signature.Length)
                return false;
            for (int i = 0; i < signature.Length; i++)
                if (b[p + i] != signature[i])
                    return false;
            return true;
        }
        static bool Text(byte[] b, int p, string signature, int available)
        {
            if (available < signature.Length)
                return false;
            for (int i = 0; i < signature.Length; i++)
                if (b[p + i] != signature[i])
                    return false;
            return true;
        }
        static string ArchiveType(string file, long directoryBytes)
        {
            if (directoryBytes > 8 * Block)
                return ".zip";
            try
            {
                using (var f = File.OpenRead(file)) using (var z = new ZipArchive(f, ZipArchiveMode.Read))
                {
                    if (z.GetEntry("[Content_Types].xml") == null)
                        return ".zip";
                    if (z.GetEntry("word/document.xml") != null)
                        return ".docx";
                    if (z.GetEntry("xl/workbook.xml") != null)
                        return ".xlsx";
                    if (z.GetEntry("ppt/presentation.xml") != null)
                        return ".pptx";
                }
            }
            catch (InvalidDataException)
            {
            }
            return ".zip";
        }
        static void Save(ImageStream s, string dir, long at, long end, string ext, long directoryBytes,
                         byte[] scratch, CancellationToken stop)
        {
            string basename = Path.Combine(dir, "At-" + at.ToString("X12"));
            string tmp = basename + ".partial";
            try
            {
                using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                {
                    s.Position = at;
                    while (s.Position < end)
                    {
                        stop.ThrowIfCancellationRequested();
                        int n = s.Read(scratch, 0, (int)Math.Min(scratch.Length, end - s.Position));
                        if (n == 0)
                            throw new EndOfStreamException();
                        f.Write(scratch, 0, n);
                    }
                }
                if (ext == ".zip")
                    ext = ArchiveType(tmp, directoryBytes);
                File.Move(tmp, basename + ext);
            }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }
        public static int Scan(ImageStream s, string dir, CancellationToken stop, Action<string, int> progress)
        {
            var b = new byte[Block + 32];
            var scratch = new byte[128 * 1024];
            int count = 0, gap = 0;
            long at = 0, segment = 0, jpeg = -1, pdf = -1, picture = -1;
            var clock = Stopwatch.StartNew();
            while (at < s.Length)
            {
                stop.ThrowIfCancellationRequested();
                if (gap < s.gaps.Count && at >= s.gaps[gap].start)
                {
                    at = Math.Max(at, s.gaps[gap++].end);
                    segment = at;
                    jpeg = pdf = picture = -1;
                    continue;
                }
                long limit = gap < s.gaps.Count ? s.gaps[gap].start : s.Length;
                s.Position = at;
                int wanted = (int)Math.Min(b.Length, limit - at), n = 0;
                while (n < wanted)
                {
                    int r = s.Read(b, n, wanted - n);
                    if (r == 0)
                        throw new EndOfStreamException();
                    n += r;
                }
                int step = Math.Min(n, Block);
                for (int i = 0; i < step; i++)
                {
                    long pos = at + i, start = pos, end = 0, cd = 0;
                    int left = n - i;
                    string ext = null;
                    switch (b[i])
                    {
                    case 255:
                        if (left >= 3 && b[i + 1] == 216 && b[i + 2] == 255)
                        {
                            if (jpeg < 0 || pos - jpeg > 128L * Block)
                                jpeg = pos;
                        }
                        else if (left >= 2 && b[i + 1] == 217 && jpeg >= 0)
                        {
                            ext = ".jpg";
                            start = jpeg;
                            end = pos + 2;
                            jpeg = -1;
                        }
                        break;
                    case 137:
                        if (Bytes(b, i, png, left))
                            picture = pos;
                        break;
                    case 0:
                        if (picture >= 0 && Bytes(b, i, pngEnd, left))
                        {
                            ext = ".png";
                            start = picture;
                            end = pos + 12;
                            picture = -1;
                        }
                        break;
                    case 37:
                        if (Text(b, i, "%PDF-", left))
                            pdf = pos;
                        else if (pdf >= 0 && Text(b, i, "%%EOF", left))
                        {
                            ext = ".pdf";
                            start = pdf;
                            end = pos + 5;
                            pdf = -1;
                        }
                        break;
                    case 82:
                        if (left >= 12 && Text(b, i, "RIFF", left))
                        {
                            long size = BitConverter.ToUInt32(b, i + 4);
                            if (size < 4)
                                break;
                            if (Text(b, i + 8, "WAVE", 4))
                                ext = ".wav";
                            else if (Text(b, i + 8, "AVI ", 4))
                                ext = ".avi";
                            else if (Text(b, i + 8, "WEBP", 4))
                                ext = ".webp";
                            end = pos + 8 + size;
                        }
                        break;
                    case 66:
                        if (left >= 30 && b[i + 1] == 77 && BitConverter.ToUInt32(b, i + 6) == 0 &&
                            BitConverter.ToUInt16(b, i + 26) == 1)
                        {
                            uint size = BitConverter.ToUInt32(b, i + 2),
                                 pixels = BitConverter.ToUInt32(b, i + 10),
                                 dib = BitConverter.ToUInt32(b, i + 14);
                            if ((dib == 40 || dib == 108 || dib == 124) && pixels >= 14 + dib && pixels < size)
                            {
                                ext = ".bmp";
                                end = pos + size;
                            }
                        }
                        break;
                    case 80:
                        if (left >= 22 && b[i + 1] == 75 && b[i + 2] == 5 && b[i + 3] == 6 &&
                            BitConverter.ToUInt32(b, i + 4) == 0 && BitConverter.ToUInt16(b, i + 10) > 0)
                        {
                            cd = BitConverter.ToUInt32(b, i + 12);
                            long directory = pos - cd;
                            start = directory - BitConverter.ToUInt32(b, i + 16);
                            end = pos + 22 + BitConverter.ToUInt16(b, i + 20);
                            if (start < segment || cd < 46 || directory < start + 30 || end > limit)
                                break;
                            s.Position = start;
                            if (s.Read(scratch, 0, 4) != 4 || BitConverter.ToUInt32(scratch, 0) != 0x04034b50)
                                break;
                            s.Position = directory;
                            if (s.Read(scratch, 0, 4) == 4 && BitConverter.ToUInt32(scratch, 0) == 0x02014b50)
                                ext = ".zip";
                        }
                        break;
                    }
                    if (ext != null && start >= segment && end <= limit && end > start)
                    {
                        if ((ext == ".jpg" || ext == ".png" || ext == ".pdf") && end - start > 128L * Block)
                            continue;
                        Save(s, dir, start, end, ext, cd, scratch, stop);
                        count++;
                    }
                }
                at += step;
                if (clock.ElapsedMilliseconds >= 250 || at == s.Length)
                {
                    progress("Searching file signatures  ·  " + count + " candidates",
                             (int)(100.0 * at / s.Length));
                    clock.Restart();
                }
            }
            return count;
        }
    }
}
