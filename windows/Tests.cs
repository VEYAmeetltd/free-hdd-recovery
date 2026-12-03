using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Threading;
using System.Drawing;
using System.Windows.Forms;
using Recovery;
using DiscUtils;
using DiscUtils.Fat;
using DiscUtils.Ntfs;
using DiscUtils.Partitions;

class Tests
{
    static string tmp;
    static void Check(bool ok, string test)
    {
        if (!ok)
            throw new Exception(test);
        Console.WriteLine("PASS " + test);
    }
    class Faults : IReader
    {
        public CancellationTokenSource stop;
        public bool interrupted;
        public byte[] bytes;
        public bool Read(long at, byte[] buffer, int n)
        {
            if (stop != null && at == Engine.Block && !interrupted)
            {
                interrupted = true;
                stop.Cancel();
            }
            long bad = Engine.Block + 512;
            if (at < bad + 512 && at + n > bad)
                return false;
            Buffer.BlockCopy(bytes, (int)at, buffer, 0, n);
            return true;
        }
    }
    static void Imaging()
    {
        string img = Path.Combine(tmp, "faults.img");
        var d = new Disk { id = "fixture", sector = 512, size = 4L * Engine.Block };
        var reader = new Faults { bytes = new byte[d.size], stop = new CancellationTokenSource() };
        new Random(123).NextBytes(reader.bytes);
        try
        {
            Engine.Copy(reader, d, img, false, reader.stop.Token,
                        (s, i) =>
                        {});
            throw new Exception("expected stop");
        }
        catch (OperationCanceledException)
        {
        }
        Check(Map.Load(img).next == 2L * Engine.Block, "pause checkpoint");
        var wrong = new Disk { id = "wrong", sector = 512, size = d.size };
        try
        {
            Engine.Copy(reader, wrong, img, true, CancellationToken.None,
                        (s, i) =>
                        {});
            throw new Exception("expected identity rejection");
        }
        catch (IOException)
        {
        }
        Check(!Map.Load(img).complete, "unrelated source rejected");
        Engine.Copy(reader, d, img, true, CancellationToken.None,
                    (s, i) =>
                    {});
        var m = Map.Load(img);
        var a = m.missing.Single();
        Check(m.complete && a.start == Engine.Block + 512 && a.end - a.start == 512,
              "single unreadable sector isolated");
        Array.Clear(reader.bytes, Engine.Block + 512, 512);
        Check(reader.bytes.SequenceEqual(File.ReadAllBytes(img)), "every readable byte matches");
        using (var s = new ImageStream(img))
        {
            s.Position = a.start;
            try
            {
                s.ReadByte();
                throw new Exception("missing sector passed");
            }
            catch (IOException)
            {
                Console.WriteLine("PASS missing data reported");
            }
        }
    }
    static void Files(bool ntfs, bool partition)
    {
        string name = (ntfs ? "ntfs" : "fat") + (partition ? "-mbr" : "");
        string img = Path.Combine(tmp, name + ".img");
        byte[] expected = Encoding.UTF8.GetBytes("Recovered from " + name);
        using (var raw = File.Create(img))
        {
            raw.SetLength(32L * 1024 * 1024);
            var g = Geometry.FromCapacity(raw.Length);
            Stream v = raw;
            long start = 0;
            if (partition)
            {
                var pt = BiosPartitionTable.Initialize(raw, g);
                pt.Create(WellKnownPartitionType.WindowsNtfs, false);
                var p = pt.Partitions[0];
                v = p.Open();
                start = p.FirstSector;
            }
            using (DiscFileSystem fs =
                       ntfs ? (DiscFileSystem)NtfsFileSystem.Format(v, "TEST", g, start, v.Length / 512)
                            : FatFileSystem.FormatPartition(v, "TEST", g, 0, (int)(v.Length / 512), 1))
            {
                fs.CreateDirectory("family");
                using (var f = fs.OpenFile(@"family\story.txt", FileMode.CreateNew, FileAccess.Write))
                    f.Write(expected, 0, expected.Length);
            }
        }
        using (var opened = new Recovery.Image(img))
        {
            var fs = opened.volumes.Single().fs;
            var dir = Export.Folder(img);
            var errors = new List<string>();
            Export.Tree(fs, "family", dir, 0, CancellationToken.None,
                        s =>
                        {},
                        errors);
            Check(errors.Count == 0 &&
                      File.ReadAllBytes(Path.Combine(dir, @"family\story.txt")).SequenceEqual(expected),
                  name + " browse and recursive export");
        }
        if (partition)
        {
            using (var f = File.OpenWrite(img)) f.Write(new byte[512], 0, 512);
            using (var opened = new Recovery.Image(img))
            {
                opened.FindLostVolumes(CancellationToken.None, (s, p) =>
                                                               {});
                Check(opened.volumes.Single().fs.FileExists(@"family\story.txt"),
                      "lost NTFS partition found after partition table removed");
            }
        }
    }
    static void Carving()
    {
        string img = Path.Combine(tmp, "carve.img");
        byte[] sample = Encoding.ASCII.GetBytes("%PDF-1.5\nfixture\n%%EOF");
        using (var f = File.Create(img))
        {
            f.Position = Engine.Block - 2;
            f.Write(sample, 0, sample.Length);
            f.SetLength(f.Length + 512);
        }
        using (var s = new ImageStream(img))
        {
            string folder = Export.Folder(img);
            Check(Carve.Scan(s, folder, CancellationToken.None,
                             (n, p) =>
                             {}) == 1 &&
                      File.ReadAllBytes(Directory.GetFiles(folder).Single()).SequenceEqual(sample),
                  "signature crosses read-buffer boundary");
        }
    }
    static void AdditionalFormats()
    {
        string path = Path.Combine(tmp, "mixed.img");
        byte[] doc;
        using (var bytes = new MemoryStream())
        {
            using (var archive = new System.IO.Compression.ZipArchive(
                       bytes, System.IO.Compression.ZipArchiveMode.Create, true))
            {
                archive.CreateEntry("[Content_Types].xml");
                archive.CreateEntry("word/document.xml");
            }
            doc = bytes.ToArray();
        }
        byte[] wave = new byte[300];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wave, 0);
        BitConverter.GetBytes(wave.Length - 8).CopyTo(wave, 4);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(wave, 8);
        using (var f = File.Create(path))
        {
            f.Write(new byte[] { 255, 216, 255 }, 0, 3);
            f.Position = Engine.Block - 3;
            f.Write(wave, 0, wave.Length);
            f.Write(doc, 0, doc.Length);
        }
        using (var img = new ImageStream(path))
        {
            string dir = Export.Folder(path);
            int n = Carve.Scan(img, dir, CancellationToken.None,
                               (s, p) =>
                               {});
            Check(n == 2 && File.ReadAllBytes(Directory.GetFiles(dir, "*.docx").Single()).SequenceEqual(doc) &&
                      File.ReadAllBytes(Directory.GetFiles(dir, "*.wav").Single()).SequenceEqual(wave),
                  "Office and WAV candidates recovered byte-for-byte beyond a damaged JPEG header");
        }
    }
    [STAThread]
    static void Main(string[] args)
    {
        tmp = args[0];
        Directory.CreateDirectory(tmp);
        Imaging();
        Files(true, false);
        Files(false, false);
        Files(true, true);
        Carving();
        AdditionalFormats();
        using (var f = new App())
        {
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-10000, -10000);
            f.Show();
            Check(f.Text == "Free HDD Recovery", "desktop window starts");
            foreach (var size in new[] { f.MinimumSize, new Size(940, 751) })
            {
                f.Size = size;
                Application.DoEvents();
                var controls = Descendants(f).ToArray();
                var ram = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Imaging RAM allowance");
                var caption = controls.OfType<Label>().Single(l => l.Text == ram.AccessibleName);
                var box = ram.RectangleToScreen(ram.ClientRectangle);
                var label = caption.RectangleToScreen(caption.ClientRectangle);
                Check(label.Bottom <= box.Top && ram.Width >= TextRenderer.MeasureText(
                    ram.Items[0].ToString(), ram.Font).Width + SystemInformation.VerticalScrollBarWidth &&
                    ram.Height >= ram.PreferredHeight && Ancestors(ram).All(c => c.RectangleToScreen(c.ClientRectangle).Contains(box)) &&
                    Ancestors(caption).All(c => c.RectangleToScreen(c.ClientRectangle).Contains(label)),
                    "RAM selector and label fit at " + size);
                ram.SelectedIndex = 2;
                Check(ram.Text.StartsWith("Maximum"), "Maximum allowance can be selected");
            }
            f.HealthPage(null, false);
            foreach (var size in new[] { f.MinimumSize, new Size(940, 751) })
            {
                f.Size = size;
                Application.DoEvents();
                var controls = Descendants(f).ToArray();
                var picker = controls.OfType<ComboBox>().Single();
                var refresh = controls.OfType<Button>().Single(c => c.Text == "Refresh readings");
                var grid = controls.OfType<DataGridView>().Single();
                grid.Rows.Clear();
                grid.Rows.Add("Direct SMART read", new string('W', 20) + " some controllers limit detailed SMART data. Read as administrator to try again.");
                Application.DoEvents();
                var box = picker.RectangleToScreen(picker.ClientRectangle);
                var button = refresh.RectangleToScreen(refresh.ClientRectangle);
                var table = grid.RectangleToScreen(grid.ClientRectangle);
                Check(box.Bottom <= button.Top && button.Bottom <= table.Top &&
                      Ancestors(grid).All(c => c.RectangleToScreen(c.ClientRectangle).Contains(table)) &&
                      grid.Rows[0].Height >= grid.Font.Height * 2,
                      "Health controls fit and long readings wrap at " + size);
            }
        }
    }
    static IEnumerable<Control> Descendants(Control parent)
    {
        return parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
    }
    static IEnumerable<Control> Ancestors(Control child)
    {
        for (var p = child.Parent; p != null; p = p.Parent) yield return p;
    }
}
