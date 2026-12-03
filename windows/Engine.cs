using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Recovery
{
    public class Disk
    {
        public int number, sector;
        public long size;
        public string name, id, bus, path;
        public override string ToString()
        {
            return name + "   ·   " + Format.Size(size) + "   ·   " + bus + "   ·   Disk " + number;
        }
    }
    public class Volume
    {
        public int part;
        public long offset;
        public string uid, label, letter, fs;
        public override string ToString()
        {
            return (String.IsNullOrEmpty(label) ? "Unnamed volume" : label) + "   ·   " + fs + "   ·   " +
                   (String.IsNullOrEmpty(letter) ? "No drive letter" : letter + ":");
        }
    }
    public static class Format
    {
        public static string Size(long n)
        {
            string[] unit = { "B", "KiB", "MiB", "GiB", "TiB" };
            int i = 0;
            double v = n;
            while (v >= 1024 && i < 4)
            {
                v /= 1024;
                i++;
            }
            return v.ToString(i == 0 ? "0" : "0.#") + " " + unit[i];
        }
        public static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = 128 * 1024 * 1024 };
        }
    }
    public static class Storage
    {
        static readonly string script = Convert.ToBase64String(Encoding.UTF8.GetBytes(ReadScript("health") + "\n" + ReadScript("storage")));
        static string ReadScript(string resource)
        {
            using (var r = new StreamReader(
                       typeof(Storage).Assembly.GetManifestResourceStream(resource))) return r.ReadToEnd();
        }
        public static string Run(string action, Disk disk = null, string value = "", Volume volume = null)
        {
            var p = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -Command \"& ([scriptblock]::Create([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Console]::In.ReadToEnd()))))\"");
            p.UseShellExecute = false;
            p.CreateNoWindow = true;
            p.RedirectStandardInput = true;
            p.RedirectStandardOutput = true;
            p.RedirectStandardError = true;
            p.StandardOutputEncoding = Encoding.UTF8;
            var e = p.EnvironmentVariables;
            e["FHR_APPDIR"] = AppDomain.CurrentDomain.BaseDirectory;
            e["FHR_ACTION"] = action;
            e["FHR_VALUE"] = value;
            e["FHR_LETTER"] = value;
            if (disk != null)
            {
                e["FHR_NUMBER"] = disk.number.ToString();
                e["FHR_SIZE"] = disk.size.ToString();
                e["FHR_ID"] = disk.id;
            }
            if (volume != null)
            {
                e["FHR_PART"] = volume.part.ToString();
                e["FHR_VOLUME"] = volume.uid;
                e["FHR_OFFSET"] = volume.offset.ToString();
            }
            using (var proc = Process.Start(p))
            {
                var err = proc.StandardError.ReadToEndAsync();
                proc.StandardInput.Write(script);
                proc.StandardInput.Close();
                var result = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit();
                if (proc.ExitCode != 0)
                {
                    string msg = err.Result;
                    if (msg.Contains("#< CLIXML"))
                    {
                        try
                        {
                            var xml = new System.Xml.XmlDocument();
                            xml.LoadXml(msg.Substring(msg.IndexOf("<Objs")));
                            msg = xml.DocumentElement.InnerText.Replace("_x000D__x000A_", "\n");
                        }
                        catch
                        {
                        }
                    }
                    throw new IOException(msg.Split('\n')[0]);
                }
                return result;
            }
        }
        public static void CheckFolder(string folder, Disk disk)
        {
            string root = Path.GetPathRoot(folder);
            if (root.Length != 3 || root[1] != ':')
                throw new IOException("Choose a local drive with a drive letter.");
            for (var d = new DirectoryInfo(folder); d != null; d = d.Parent)
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Choose a folder outside links and mounted folders.");
            Storage.Run("destination", disk, root.Substring(0, 1));
        }
    }
    public class Area
    {
        public long start, end;
    }
    public class Map
    {
        public int version = 1, sector;
        public string source, fileKey;
        public long size, next;
        public List<Area> pending = new List<Area>(), missing = new List<Area>();
        public bool complete;
        public static Map Load(string image)
        {
            var m = Format.Json().Deserialize<Map>(File.ReadAllText(image + ".json"));
            if (m == null || m.version != 1 || m.sector < 512 || m.sector > 4096 ||
                Engine.Block % m.sector != 0 || m.size <= 0 || m.next < 0 || m.next > m.size ||
                m.next % m.sector != 0 || m.size % m.sector != 0 || m.pending == null || m.missing == null)
                throw new IOException("The recovery map is invalid.");
            long end = 0;
            foreach (var a in m.missing.Concat(m.pending).OrderBy(x => x.start))
            {
                if (a.start < end || a.end <= a.start || a.end > m.next || a.start % m.sector != 0 ||
                    a.end % m.sector != 0)
                    throw new IOException("The recovery map contains invalid sector ranges.");
                end = a.end;
            }
            if (m.complete && (m.pending.Count != 0 || m.next != m.size))
                throw new IOException("The recovery map is incomplete.");
            return m;
        }
        public void Save(string image, FileStream output)
        {
            output.Flush(true);
            string path = image + ".json", tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(Format.Json().Serialize(this));
                f.Write(bytes, 0, bytes.Length);
                f.Flush(true);
            }
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }
        public static void Add(List<Area> list, long a, long b)
        {
            if (list.Count > 0 && list[list.Count - 1].end == a)
                list[list.Count - 1].end = b;
            else
                list.Add(new Area { start = a, end = b });
        }
    }
    public interface IReader
    {
        bool Read(long offset, byte[] buffer, int count);
    }
    public sealed class PhysicalReader : IReader, IDisposable
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr sa, uint mode,
                                                uint flags, IntPtr template);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool SetFilePointerEx(SafeFileHandle h, long pos, out long result, int origin);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool ReadFile(SafeFileHandle h, IntPtr ptr, int n, out int read, IntPtr overlapped);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr input, int il, out long output,
                                           int ol, out int returned, IntPtr ov);
        [DllImport("kernel32", SetLastError = true)]
        static extern IntPtr VirtualAlloc(IntPtr p, UIntPtr len, uint mode, uint protect);
        [DllImport("kernel32")]
        static extern bool VirtualFree(IntPtr p, UIntPtr len, uint mode);
        SafeFileHandle handle;
        IntPtr aligned;
        public PhysicalReader(Disk disk)
        {
            handle = CreateFile(disk.path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            try
            {
                if (handle.IsInvalid)
                    throw new Win32Exception();
                long length;
                int returned;
                if (!DeviceIoControl(handle, 0x7405c, IntPtr.Zero, 0, out length, 8, out returned,
                                     IntPtr.Zero) ||
                    length != disk.size)
                    throw new IOException("Windows could not confirm the selected disk capacity.");
                aligned = VirtualAlloc(IntPtr.Zero, (UIntPtr)Engine.Block, 0x3000, 4);
                if (aligned == IntPtr.Zero)
                    throw new Win32Exception();
            }
            catch
            {
                Dispose();
                throw;
            }
        }
        public bool Read(long offset, byte[] b, int count)
        {
            long pos;
            int read;
            if (!SetFilePointerEx(handle, offset, out pos, 0))
                throw new Win32Exception();
            if (!ReadFile(handle, aligned, count, out read, IntPtr.Zero))
            {
                int e = Marshal.GetLastWin32Error();
                if (e == 23 || e == 27 || e == 1117 || e == 30)
                    return false;
                throw new Win32Exception(e);
            }
            if (read != count)
                throw new IOException("The drive returned an incomplete read. Reconnect it and resume.");
            Marshal.Copy(aligned, b, 0, count);
            return true;
        }
        public void Dispose()
        {
            if (handle != null)
                handle.Dispose();
            if (aligned != IntPtr.Zero)
            {
                VirtualFree(aligned, UIntPtr.Zero, 0x8000);
                aligned = IntPtr.Zero;
            }
        }
    }
    public static class Engine
    {
        public const int Block = 1024 * 1024;
        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            public uint length, load;
            public ulong total, available, pageTotal, pageAvailable, virtualTotal, virtualAvailable, extended;
        }
        [DllImport("kernel32", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
        public static int Allowance(int requested)
        {
            var s = new MemoryStatus { length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (!GlobalMemoryStatusEx(ref s))
                return Math.Min(requested, 4);
            long reserve = Math.Max(2048, (long)(s.total / Block / 4));
            long spare = (long)(Math.Min(s.available, s.pageAvailable) / Block) - reserve;
            return (int)Math.Max(2, Math.Min(requested, spare));
        }
        sealed class Chunk
        {
            public byte[] bytes;
            public int count;
            public bool readable;
        }
        static void FirstPass(IReader input, FileStream output, Map map, string image, int budget,
                              CancellationToken stop, Action<string, int> progress)
        {
            if (map.next == map.size)
                return;
            int limit = Math.Max(1, Allowance(budget) - 1); // One MiB belongs to the aligned device buffer.
            long start = map.next;
            using (var free = new BlockingCollection<Chunk>()) using (
                var ready = new BlockingCollection<Chunk>()) using (var abort = new CancellationTokenSource())
            {
                var producer =
                    Task.Run(() =>
                             {
                                 int allocated = 0;
                                 try
                                 {
                                     for (long pos = start; pos < map.size;)
                                     {
                                         stop.ThrowIfCancellationRequested();
                                         abort.Token.ThrowIfCancellationRequested();
                                         Chunk chunk;
                                         if (!free.TryTake(out chunk))
                                         {
                                             if (allocated < limit && (allocated == 0 || Allowance(budget) > 2))
                                             {
                                                 chunk = new Chunk { bytes = new byte[Block] };
                                                 allocated++;
                                             }
                                             else
                                                 chunk = free.Take(abort.Token);
                                         }
                                         stop.ThrowIfCancellationRequested();
                                         chunk.count = (int)Math.Min(Block, map.size - pos);
                                         chunk.readable = input.Read(pos, chunk.bytes, chunk.count);
                                         ready.Add(chunk);
                                         pos += chunk.count;
                                     }
                                 }
                                 finally
                                 {
                                     ready.CompleteAdding();
                                 }
                             });
                long checkpoint = start;
                var timer = Stopwatch.StartNew();
                try
                {
                    foreach (var chunk in ready.GetConsumingEnumerable())
                    {
                        if (chunk.readable)
                        {
                            output.Position = map.next;
                            output.Write(chunk.bytes, 0, chunk.count);
                        }
                        else
                            Map.Add(map.pending, map.next, map.next + chunk.count);
                        map.next += chunk.count;
                        free.Add(chunk);
                        if (map.next - checkpoint >= 32L * Block || timer.ElapsedMilliseconds > 1500)
                        {
                            map.Save(image, output);
                            double rate = (map.next - checkpoint) / (double)Block /
                                          Math.Max(.001, timer.Elapsed.TotalSeconds);
                            progress("Copying " + Format.Size(map.next) + " of " + Format.Size(map.size) +
                                         "  ·  " + rate.ToString("0.0") + " MiB/s",
                                     (int)(100.0 * map.next / map.size));
                            timer.Restart();
                            checkpoint = map.next;
                        }
                    }
                }
                finally
                {
                    abort.Cancel();
                    try
                    {
                        producer.GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException)
                    {
                        stop.ThrowIfCancellationRequested();
                    }
                }
            }
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Info
        {
            public uint attrs;
            public System.Runtime.InteropServices.ComTypes.FILETIME created, access, write;
            public uint volume, sizeHi, sizeLo, links, indexHi, indexLo;
        }
        [DllImport("kernel32", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info i);
        public static string Key(FileStream f)
        {
            Info i;
            if (!GetFileInformationByHandle(f.SafeFileHandle, out i))
                throw new Win32Exception();
            return i.volume + "-" + i.indexHi + "-" + i.indexLo + "-" + i.created.dwHighDateTime + "-" +
                   i.created.dwLowDateTime;
        }
        public static void Copy(IReader input, Disk d, string image, bool resume, CancellationToken stop,
                                Action<string, int> progress, int budgetMiB = 32)
        {
            if (d.sector < 512 || d.sector > 4096 || Block % d.sector != 0 || d.size % d.sector != 0)
                throw new IOException("Unsupported disk geometry.");
            using (var output = new FileStream(image, resume ? FileMode.Open : FileMode.CreateNew,
                                               FileAccess.ReadWrite, FileShare.None))
            {
                Map m;
                if (resume)
                {
                    m = Map.Load(image);
                    if (m.version != 1 || m.source != d.id || m.size != d.size || m.sector != d.sector ||
                        m.fileKey != Key(output) || output.Length != m.size)
                        throw new IOException("This recovery session belongs to a different disk or image.");
                }
                else
                {
                    output.SetLength(d.size);
                    m = new Map { source = d.id, size = d.size, sector = d.sector, fileKey = Key(output) };
                    m.Save(image, output);
                }
                var clock = Stopwatch.StartNew();
                try
                {
                    FirstPass(input, output, m, image, budgetMiB, stop, progress);
                    stop.ThrowIfCancellationRequested();
                    byte[] buffer = new byte[64 * 1024];
                    m.Save(image, output);
                    long remaining = m.pending.Sum(a => a.end - a.start), total = remaining;
                    while (m.pending.Count > 0)
                    {
                        stop.ThrowIfCancellationRequested();
                        Area a = m.pending[0];
                        int n = (int)Math.Min(64 * 1024, a.end - a.start);
                        if (input.Read(a.start, buffer, n))
                        {
                            output.Position = a.start;
                            output.Write(buffer, 0, n);
                        }
                        else
                        {
                            for (int k = 0; k < n; k += d.sector)
                            {
                                stop.ThrowIfCancellationRequested();
                                if (input.Read(a.start, buffer, d.sector))
                                {
                                    output.Position = a.start;
                                    output.Write(buffer, 0, d.sector);
                                }
                                else
                                    Map.Add(m.missing, a.start, a.start + d.sector);
                                a.start += d.sector;
                            }
                            n = 0;
                        }
                        a.start += n;
                        if (a.start == a.end)
                            m.pending.RemoveAt(0);
                        if (clock.ElapsedMilliseconds > 1000)
                        {
                            m.Save(image, output);
                            remaining = m.pending.Sum(x => x.end - x.start);
                            progress("Retrying difficult areas  ·  " + Format.Size(remaining) + " remaining",
                                     (int)(100.0 * (total - remaining) / total));
                            clock.Restart();
                        }
                    }
                    m.complete = true;
                }
                finally
                {
                    m.Save(image, output);
                }
                progress("Image ready  ·  " + Format.Size(m.missing.Sum(x => x.end - x.start)) + " unreadable",
                         100);
            }
        }
    }
}
