using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Threading;
using DiscUtils;
using DiscUtils.Streams;
using DiscUtils.Ntfs;
using DiscUtils.Fat;

namespace Recovery
{
    public sealed class ImageStream : Stream
    {
        readonly FileStream f;
        public readonly List<Area> gaps = new List<Area>();
        public int sector = 512;
        public ImageStream(string path)
        {
            f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (File.Exists(path + ".json"))
                {
                    Map m = Map.Load(path);
                    if (m.version != 1 || m.fileKey != Engine.Key(f) || m.size != f.Length)
                        throw new IOException("The image and its recovery map do not match.");
                    sector = m.sector;
                    gaps.AddRange(m.missing);
                    gaps.AddRange(m.pending);
                    if (m.next < m.size)
                        gaps.Add(new Area { start = m.next, end = m.size });
                    gaps.Sort((a, b) => a.start.CompareTo(b.start));
                }
            }
            catch
            {
                f.Dispose();
                throw;
            }
        }
        public override int Read(byte[] b, int off, int n)
        {
            int left = 0, right = gaps.Count;
            long p = Position;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (gaps[mid].end <= p)
                    left = mid + 1;
                else
                    right = mid;
            }
            if (left < gaps.Count && gaps[left].start < p + n && n != 0)
                throw new IOException("This file or its folder uses sectors that could not be recovered.");
            return f.Read(b, off, n);
        }
        public override bool CanRead
        {
            get {
                return true;
            }
        }
        public override bool CanWrite
        {
            get {
                return false;
            }
        }
        public override bool CanSeek
        {
            get {
                return true;
            }
        }
        public override long Length
        {
            get {
                return f.Length;
            }
        }
        public override long Position
        {
            get {
                return f.Position;
            }
            set {
                f.Position = value;
            }
        }
        public override long Seek(long p, SeekOrigin o)
        {
            return f.Seek(p, o);
        }
        public override void SetLength(long v)
        {
            throw new NotSupportedException();
        }
        public override void Write(byte[] b, int o, int n)
        {
            throw new NotSupportedException();
        }
        public override void Flush()
        {
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                f.Dispose();
            base.Dispose(disposing);
        }
    }
    public class SourceVolume
    {
        public DiscFileSystem fs;
        public Stream stream;
        public string title;
        public override string ToString()
        {
            return title;
        }
    }
    public sealed class Image : IDisposable
    {
        public readonly List<SourceVolume> volumes = new List<SourceVolume>();
        public readonly ImageStream raw;
        DiscUtils.Raw.Disk disk;
        readonly HashSet<long> starts = new HashSet<long>();
        public Image(string path)
        {
            raw = new ImageStream(path);
            try
            {
                if (Add(raw, "Whole image"))
                {
                    starts.Add(0);
                    return;
                }
                disk =
                    new DiscUtils.Raw.Disk(raw, Ownership.None, Geometry.FromCapacity(raw.Length, raw.sector));
                if (disk.IsPartitioned)
                {
                    int i = 0;
                    foreach (var p in disk.Partitions.Partitions)
                    {
                        i++;
                        try
                        {
                            var s = p.Open();
                            if (Add(s, "Partition " + i))
                                starts.Add(p.FirstSector * raw.sector);
                            else
                                s.Dispose();
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (InvalidDataException)
            {
            }
            catch
            {
                Dispose();
                throw;
            }
        }
        bool Add(Stream s, string title)
        {
            DiscFileSystem fs;
            s.Position = 0;
            if (NtfsFileSystem.Detect(s))
            {
                s.Position = 0;
                fs = new NtfsFileSystem(s);
            }
            else
            {
                s.Position = 0;
                if (!FatFileSystem.Detect(s))
                    return false;
                s.Position = 0;
                fs = new FatFileSystem(s);
            }
            volumes.Add(new SourceVolume { fs = fs, stream = s, title = title + "   ·   " + fs.FriendlyName });
            return true;
        }
        public void Dispose()
        {
            foreach (var v in volumes)
            {
                v.fs.Dispose();
                if (v.stream != raw)
                    v.stream.Dispose();
            }
            if (disk != null)
                disk.Dispose();
            raw.Dispose();
        }
        public void FindLostVolumes(CancellationToken stop, Action<string, int> progress)
        {
            byte[] block = new byte[Engine.Block];
            long at = 0;
            int gap = 0;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (at < raw.Length && volumes.Count < 128)
            {
                stop.ThrowIfCancellationRequested();
                if (gap < raw.gaps.Count && at >= raw.gaps[gap].start)
                {
                    at = Math.Max(at, raw.gaps[gap++].end);
                    continue;
                }
                long limit = gap < raw.gaps.Count ? raw.gaps[gap].start : raw.Length;
                raw.Position = at;
                int n = raw.Read(block, 0, (int)Math.Min(block.Length, limit - at));
                if (n == 0)
                    break;
                for (int k = 0; k + 512 <= n; k += 512)
                {
                    if (block[k + 3] != 78 || block[k + 4] != 84 ||
                        Encoding.ASCII.GetString(block, k + 3, 8) != "NTFS    ")
                        continue;
                    int cluster = block[k + 13];
                    if (cluster == 0 || (cluster & (cluster - 1)) != 0)
                        continue;
                    int bps = BitConverter.ToUInt16(block, k + 11);
                    long sectors = BitConverter.ToInt64(block, k + 40), start = at + k;
                    if ((bps != 512 && bps != 4096) || sectors <= 0 || sectors > (raw.Length - start) / bps ||
                        starts.Contains(start))
                        continue;
                    Stream s = new SubStream(raw, start, sectors * bps);
                    try
                    {
                        if (Add(s, "Found at " + Format.Size(start)))
                        {
                            starts.Add(start);
                            s = null;
                        }
                    }
                    catch (IOException)
                    {
                    }
                    catch (ArgumentException)
                    {
                    }
                    catch (InvalidDataException)
                    {
                    }
                    finally
                    {
                        if (s != null)
                            s.Dispose();
                    }
                }
                at += n;
                if (timer.ElapsedMilliseconds > 250)
                {
                    progress("Looking for NTFS folders by disk offset", (int)(100.0 * at / raw.Length));
                    timer.Restart();
                }
            }
        }
    }
    public static class Export
    {
        public static string Folder(string image)
        {
            string dir = Path.Combine(Path.GetDirectoryName(image),
                                      "Recovered files " + Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(dir);
            return dir;
        }
        public static string SafeName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            name = name.TrimEnd(' ', '.');
            if (name.Length == 0)
                name = "_";
            if (System.Text.RegularExpressions.Regex.IsMatch(
                    name, @"^(CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])\s*(\.|$)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                name = "_" + name;
            return name;
        }
        public static void FileTo(DiscFileSystem fs, string path, string dir, CancellationToken stop)
        {
            string target = Path.Combine(dir, SafeName(Path.GetFileName(path)));
            string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".partial");
            try
            {
                using (var src = fs.OpenFile(path, FileMode.Open, FileAccess.Read)) using (
                    var dst = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                {
                    long size = src.Length;
                    byte[] b = new byte[131072];
                    while (dst.Position < size)
                    {
                        stop.ThrowIfCancellationRequested();
                        int n = src.Read(b, 0, (int)Math.Min(size - dst.Position, b.Length));
                        if (n == 0)
                            throw new EndOfStreamException();
                        dst.Write(b, 0, n);
                    }
                }
                File.Move(tmp, target);
            }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }
        public static void Tree(DiscFileSystem fs, string entry, string dir, int depth, CancellationToken stop,
                                Action<string> status, List<string> errors)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                if (depth > 80)
                    throw new IOException("Folder depth limit reached.");
                var attr = fs.GetAttributes(entry);
                if ((attr & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Skipped a filesystem link.");
                if ((attr & FileAttributes.Directory) == 0)
                {
                    status(Path.GetFileName(entry));
                    FileTo(fs, entry, dir, stop);
                    return;
                }
                string child = Path.Combine(dir, SafeName(Path.GetFileName(entry)));
                if (Directory.Exists(child) || File.Exists(child))
                    throw new IOException("Duplicate output name.");
                Directory.CreateDirectory(child);
                foreach (var item in fs.GetFileSystemEntries(entry))
                    Tree(fs, item, child, depth + 1, stop, status, errors);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add(entry + "  —  " + ex.Message);
            }
        }
    }
}
