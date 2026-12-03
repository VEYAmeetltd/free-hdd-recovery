using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Security.Principal;

namespace Recovery
{
    public sealed class App : Form
    {
        static readonly Color navy = Color.FromArgb(19, 37, 78), berry = Color.FromArgb(148, 24, 81),
                              ink = Color.FromArgb(25, 41, 73);
        readonly Panel body = new Panel(), nav = new Panel();
        readonly Label status = new Label();
        readonly ProgressBar bar = new ProgressBar();
        readonly Button pause = new Button();
        readonly Panel activeTab = new Panel { Height = 3, BackColor = Color.FromArgb(251, 121, 175) };
        static readonly string Typeface =
            FontFamily.Families.Any(f => String.Equals(f.Name, "Helvetica", StringComparison.OrdinalIgnoreCase))
                ? "Helvetica"
                : "Arial";
        CancellationTokenSource cancel;
        bool busy;
        string lastImage;
        Disk selected;
        Disk[] disks = new Disk[0];
        Image opened;
        string folder = "";
        SourceVolume vol;
        ListView entries;
        ComboBox sources;
        string imagePath;
        int memoryMode;
        readonly int[] memoryBudgets = { 4, 64, Int32.MaxValue };
        public App()
        {
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                int index;
                if (arg.StartsWith("--memory=") && Int32.TryParse(arg.Substring(9), out index) && index >= 0 &&
                    index < memoryBudgets.Length)
                    memoryMode = index;
            }
            Text = "Free HDD Recovery";
            ClientSize = new Size(940, 751);
            MinimumSize = new Size(760, 620);
            Font = new Font(Typeface, 10);
            Icon = Icon.ExtractAssociatedIcon(typeof(App).Assembly.Location);
            ForeColor = ink;
            BackColor = Color.White;
            AutoScaleMode = AutoScaleMode.Dpi;
            nav.Dock = DockStyle.Top;
            nav.Height = 106;
            nav.BackColor = navy;
            var canvas = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(236, 240, 249) };
            Controls.Add(canvas);
            Controls.Add(nav);
            canvas.Controls.Add(body);
            body.BackColor = Color.White;
            Action fit = () =>
            {
                int width = Math.Min(canvas.ClientSize.Width, (int)(724 * CreateScale()));
                body.SetBounds((canvas.ClientSize.Width - width) / 2, 0, width, canvas.ClientSize.Height);
            };
            canvas.Resize += (s, e) => fit();
            fit();
            var mark = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "FHR" };
            using (var image = typeof(App).Assembly.GetManifestResourceStream("logo")) using (
                var original = new Bitmap(image))
            {
                mark.Image = new Bitmap(original);
            }
            mark.Disposed += (s, e) => mark.Image.Dispose();
            mark.SetBounds(19, 11, 105, 43);
            nav.Controls.Add(mark);
            LabelAt(nav, "Free HDD Recovery", 141, 21, 260, 32, 16, true).ForeColor = Color.White;
            Nav("Rescue a drive", 20, Rescue);
            Nav("Recover files", 165, Files);
            Nav("Drive settings", 310, Settings);
            Nav("Disk health", 455, Health);
            nav.Controls.Add(activeTab);
            var donate = Btn(nav, "Donate via Stripe", nav.Width - 173, 14, 151, 36, Donate);
            donate.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            donate.BackColor = navy;
            donate.ForeColor = Color.White;
            donate.FlatAppearance.BorderColor = Color.FromArgb(189, 122, 161);
            var footer =
                new Panel { Dock = DockStyle.Bottom, Height = 78, BackColor = Color.FromArgb(237, 241, 250) };
            Controls.Add(footer);
            footer.SendToBack();
            canvas.BringToFront();
            status.SetBounds(20, 10, 720, 40);
            status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            status.Text = "Ready";
            footer.Controls.Add(status);
            bar.SetBounds(20, 56, 760, 8);
            bar.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            footer.Controls.Add(bar);
            pause.Text = "Stop safely";
            pause.SetBounds(footer.Width - 156, 17, 138, 38);
            pause.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            pause.Enabled = false;
            pause.Click += (s, e) =>
            {
                if (cancel != null)
                {
                    cancel.Cancel();
                    pause.Enabled = false;
                    status.Text = "Stopping after the current read…";
                }
            };
            footer.Controls.Add(pause);
            FormClosing += (s, e) =>
            {
                if (busy)
                {
                    e.Cancel = true;
                    MessageBox.Show("Wait for this operation to finish, or use Stop safely.",
                                    "Operation in progress");
                }
                else
                    CloseImage();
            };
            int healthNumber;
            string healthArg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--health="));
            if (healthArg != null && Int32.TryParse(healthArg.Substring(9), out healthNumber))
                Shown += (sender, e) => HealthPage(healthNumber, true);
            else
                Rescue();
        }
        float CreateScale()
        {
            using (var g = CreateGraphics()) return g.DpiX / 96f;
        }
        void Nav(string text, int x, Action fn)
        {
            var b = Btn(nav, text, x, 62, 140, 41, fn, false);
            b.ForeColor = Color.White;
            b.BackColor = navy;
            b.TextAlign = ContentAlignment.MiddleCenter;
            b.FlatAppearance.BorderSize = 0;
        }
        static Label LabelAt(Control host, string t, int x, int y, int w, int h, int size, bool bold = false)
        {
            var l = new Label { Text = t,
                                Font = new Font(Typeface, size, bold ? FontStyle.Bold : FontStyle.Regular) };
            l.SetBounds(x, y, w, h);
            host.Controls.Add(l);
            return l;
        }
        static Button Btn(Control host, string t, int x, int y, int w, int h, Action action,
                          bool primary = false)
        {
            var b =
                new Button { Text = t, FlatStyle = FlatStyle.Flat, BackColor = primary ? berry : Color.White,
                             ForeColor = primary ? Color.White : ink, Cursor = Cursors.Hand };
            b.FlatAppearance.BorderColor = primary ? berry : Color.FromArgb(165, 179, 206);
            b.SetBounds(x, y, w, h);
            b.Click += (s, e) =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Error(ex);
                }
            };
            host.Controls.Add(b);
            return b;
        }
        static void Error(Exception ex)
        {
            MessageBox.Show(ex.Message, "Free HDD Recovery", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        void CloseImage()
        {
            if (opened != null)
                opened.Dispose();
            opened = null;
            vol = null;
        }
        void ClearPage(string title)
        {
            foreach (var tab in nav.Controls.OfType<Button>().Where(b => b.Top >= 55 * CreateScale()))
            {
                bool current = tab.Text == title;
                tab.BackColor = current ? Color.FromArgb(43, 66, 120) : navy;
                if (current)
                    activeTab.SetBounds(tab.Left, tab.Bottom, tab.Width, 3);
            }
            CloseImage();
            while (body.Controls.Count > 0)
                body.Controls[0].Dispose();
            body.AutoScroll = true;
            body.AutoScrollPosition = Point.Empty;
        }
        void Page(string title, string hint)
        {
            ClearPage(title);
            LabelAt(body, title, 28, 24, 630, 52, 24, true);
            LabelAt(body, hint, 30, 83, 635, 69, 11);
        }
        void Donate()
        {
            string f = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "donation-url.txt");
            Uri u;
            if (File.Exists(f) && Uri.TryCreate(File.ReadAllText(f).Trim(), UriKind.Absolute, out u) &&
                u.Scheme == "https")
                Process.Start(u.AbsoluteUri);
            else
                MessageBox.Show(
                    "The publisher has not added a donation link yet. All recovery features are free.",
                    "Donate");
        }
        const string FindingDrives = "Finding drives…";
        void ShowStatus(string message)
        {
            status.Text = message;
            status.Refresh();
        }
        async Task Job(Func<CancellationToken, Task> work, bool stoppable = false, string startingStatus = "Working…")
        {
            if (busy)
                return;
            busy = true;
            ShowStatus(startingStatus);
            body.Enabled = false;
            nav.Enabled = false;
            cancel = new CancellationTokenSource();
            pause.Enabled = stoppable;
            bar.Value = 0;
            try
            {
                await work(cancel.Token);
            }
            catch (OperationCanceledException)
            {
                status.Text = "Stopped. Completed work has been saved.";
            }
            catch (Exception ex)
            {
                status.Text = "Operation stopped";
                Error(ex);
            }
            finally
            {
                busy = false;
                pause.Enabled = false;
                body.Enabled = true;
                nav.Enabled = true;
                cancel.Dispose();
                cancel = null;
            }
        }
        void Report(string text, int percent)
        {
            Invoke((Action)(() =>
                            {
                                status.Text = text;
                                bar.Value = Math.Max(0, Math.Min(100, percent));
                            }));
        }
        void DiskPicker()
        {
            LabelAt(body, "Source disk", 30, 155, 180, 30, 11, true);
            sources = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            sources.SetBounds(30, 190, 464, 34);
            body.Controls.Add(sources);
            foreach (var d in disks)
                sources.Items.Add(d);
            if (selected != null)
                sources.SelectedItem = selected;
            sources.SelectedIndexChanged += (s, e) => selected = sources.SelectedItem as Disk;
            Btn(body, "Find drives", 508, 186, 126, 36, RefreshDisks);
        }
        async void RefreshDisks()
        {
            await Job(async token =>
                      {
                          var list =
                              await Task.Run(() => Format.Json().Deserialize<Disk[]>(Storage.Run("list")));
                          selected = null;
                          disks = list;
                          sources.Items.Clear();
                          sources.Items.AddRange(list);
                          if (list.Length == 1)
                              sources.SelectedIndex = 0;
                          status.Text =
                              list.Length == 0
                                  ? "No non-system disks detected. Check the cable, enclosure and power."
                                  : list.Length + " disks found. Check the model and capacity.";
                      }, startingStatus: FindingDrives);
        }
        Disk Current()
        {
            if (selected == null)
                throw new IOException("Use Find drives, then choose the external disk by model and size.");
            return selected;
        }
        bool Admin()
        {
            using (var identity = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(identity).IsInRole(
                WindowsBuiltInRole.Administrator);
        }
        void AdminHint(int top = 437, Control host = null)
        {
            if (!Admin())
            {
                Btn(host ?? body, "Restart as administrator", 30, top, 238, 39,
                    () =>
                    {
                        var p = new ProcessStartInfo(Application.ExecutablePath,
                                                     "--memory=" + memoryMode) { UseShellExecute = true,
                                                                                 Verb = "runas" };
                        Process.Start(p);
                        Close();
                    });
            }
        }
        void Rescue()
        {
            Page("Rescue a drive", "Copy a failing disk to an image on a healthy drive. Windows can often " +
                                       "find an external disk even when it has no drive letter.");
            DiskPicker();
            var options = new TableLayoutPanel {
                Location = new Point(30, 240), Width = Math.Max(300, body.ClientSize.Width - 72),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1
            };
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.Controls.Add(options);
            var caption = new Label { Text = "Imaging RAM allowance", AutoSize = true,
                Font = new Font(Typeface, 11, FontStyle.Bold), Margin = new Padding(0, 2, 0, 6) };
            options.Controls.Add(caption);
            var memory = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Top, AccessibleName = caption.Text, Margin = Padding.Empty };
            var names = new[] { "Light · keep using this PC", "Balanced", "Maximum available" };
            for (int i = 0; i < names.Length; i++)
                memory.Items.Add(names[i] + "  ·  up to " +
                                 Format.Size((long)Engine.Allowance(memoryBudgets[i]) * Engine.Block));
            memory.SelectedIndex = memoryMode;
            memory.SelectedIndexChanged += (s, e) => memoryMode = memory.SelectedIndex;
            options.Controls.Add(memory);
            options.Controls.Add(new Label { AutoSize = true, Dock = DockStyle.Fill,
                Margin = new Padding(0, 7, 0, 16), Text = "Maximum leaves at least 2 GiB or 25% of installed RAM for other work, whichever is larger." });
            options.Controls.Add(new Label { AutoSize = true, Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 9), Text = "Save the image on a different physical drive with space for a full copy." });
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
            options.Controls.Add(actions);
            Btn(actions, "Create image…", 0, 0, 175, 42, () => StartCopy(false), true);
            Btn(actions, "Resume image…", 0, 0, 180, 42, () => StartCopy(true));
            AdminHint(0, actions);
        }
        static string PickImage()
        {
            using (var dlg =
                       new OpenFileDialog {
                           Filter = "Disk images (*.img, *.dd, *.raw)|*.img;*.dd;*.raw|All files|*.*"
                       }) return dlg.ShowDialog() == DialogResult.OK
                ? dlg.FileName
                : null;
        }
        async void StartCopy(bool resume)
        {
            try
            {
                var d = Current();
                if (!Admin())
                    throw new IOException("Use Restart as administrator to read a physical disk.");
                string path;
                if (resume)
                    path = PickImage();
                else
                    using (var f = new FolderBrowserDialog {
                        Description = "Choose a folder on a different healthy physical disk"
                    })
                    {
                        if (f.ShowDialog() != DialogResult.OK)
                            return;
                        path = Path.Combine(f.SelectedPath,
                                            "Recovery-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".img");
                    }
                if (path == null)
                    return;
                await Job(
                    async token =>
                    {
                        await Task.Run(
                            () =>
                            {
                                Storage.CheckFolder(Path.GetDirectoryName(path), d);
                                if (!resume)
                                {
                                    var drive = new DriveInfo(Path.GetPathRoot(path));
                                    if (drive.AvailableFreeSpace < d.size ||
                                        (drive.DriveFormat == "FAT32" && d.size >= 4294967296L))
                                        throw new IOException(
                                            "This destination cannot hold the full disk image.");
                                }
                                using (var reader = new PhysicalReader(d))
                                {
                                    Engine.Copy(reader, d, path, resume, token, Report,
                                                memoryBudgets[memoryMode]);
                                }
                            },
                            token);
                        lastImage = path;
                        Files();
                        status.Text = "Image saved. Open it to recover your files.";
                    },
                    true);
            }
            catch (Exception ex)
            {
                Error(ex);
            }
        }
        void Files()
        {
            Page("Recover files", "Open a raw disk image to browse its folders or search for lost photos and " +
                                      "PDFs. Recovered files are saved beside the image in a new folder.");
            Btn(body, "Open disk image…", 30, 156, 190, 40, () => LoadImage(PickImage()), true);
            if (lastImage != null)
                Btn(body, "Open last image", 235, 156, 176, 40, () => LoadImage(lastImage));
        }
        async void LoadImage(string path)
        {
            if (path == null)
                return;
            await Job(
                async token =>
                {
                    var img = await Task.Run(() => new Image(path));
                    CloseImage();
                    opened = img;
                    lastImage = imagePath = path;
                    var cmb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                    cmb.SetBounds(30, 222, 360, 32);
                    body.Controls.Add(cmb);
                    cmb.Items.AddRange(img.volumes.ToArray());
                    // Replace open controls with a single link back to the picker.
                    foreach (var b in body.Controls.OfType<Button>().ToArray())
                        b.Dispose();
                    Btn(body, "Choose image", 30, 155, 148, 38, Files);
                    Btn(body, "Find lost NTFS folders", 190, 155, 213, 38, () => FindFolders(cmb));
                    Btn(body, "Find files by type…", 415, 155, 203, 38, Scan);
                    Btn(body, "Up one folder", 405, 217, 146, 36,
                        () =>
                        {
                            if (vol != null)
                            {
                                folder = Path.GetDirectoryName(folder.TrimEnd('\\')) ?? "";
                                ListFolder();
                            }
                        });
                    entries = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false };
                    entries.SetBounds(30, 266, 604, 198);
                    entries.Anchor =
                        AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
                    entries.Columns.Add("Name", 380);
                    entries.Columns.Add("Type", 130);
                    body.Controls.Add(entries);
                    entries.DoubleClick += (s, e) =>
                    {
                        if (entries.SelectedItems.Count == 1 &&
                            entries.SelectedItems[0].SubItems[1].Text == "Folder")
                        {
                            folder = (string)entries.SelectedItems[0].Tag;
                            ListFolder();
                        }
                    };
                    var export = Btn(body, "Save selected…", 30, 475, 176, 40, ExportSelected, true);
                    export.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
                    cmb.SelectedIndexChanged += (s, e) =>
                    {
                        vol = (SourceVolume)cmb.SelectedItem;
                        folder = "";
                        ListFolder();
                    };
                    if (cmb.Items.Count > 0)
                        cmb.SelectedIndex = 0;
                    else
                        status.Text =
                            "No readable volumes found. Try Find lost NTFS folders or Find files by type.";
                });
        }
        async void FindFolders(ComboBox cmb)
        {
            await Job(
                async token =>
                {
                    int old = opened.volumes.Count;
                    try
                    {
                        await Task.Run(() => opened.FindLostVolumes(token, Report));
                    }
                    finally
                    {
                        for (int i = cmb.Items.Count; i < opened.volumes.Count; i++)
                            cmb.Items.Add(opened.volumes[i]);
                        if (cmb.Items.Count > old)
                            cmb.SelectedIndex = old;
                    }
                    status.Text = (opened.volumes.Count - old) + " additional NTFS volumes found.";
                    bar.Value = 100;
                },
                true);
        }
        void ListFolder()
        {
            entries.Items.Clear();
            try
            {
                foreach (var path in vol.fs.GetFileSystemEntries(folder))
                {
                    try
                    {
                        var attr = vol.fs.GetAttributes(path);
                        if ((attr & FileAttributes.ReparsePoint) != 0)
                            continue;
                        string type = (attr & FileAttributes.Directory) != 0 ? "Folder" : "File";
                        var item = new ListViewItem(new[] { Path.GetFileName(path), type });
                        item.Tag = path;
                        entries.Items.Add(item);
                    }
                    catch (IOException)
                    {
                    }
                }
                status.Text = Path.GetFileName(imagePath) + "   /   " + folder + "   ·   " +
                              entries.Items.Count + " entries";
            }
            catch (Exception ex)
            {
                Error(ex);
            }
        }
        async void ExportSelected()
        {
            if (vol == null || entries.SelectedItems.Count == 0)
            {
                status.Text = "Select one or more files or folders to save.";
                return;
            }
            string[] paths = entries.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToArray();
            await Job(
                async token =>
                {
                    string dir = Export.Folder(imagePath);
                    var errors = new List<string>();
                    try
                    {
                        await Task.Run(() =>
                                       {
                                           var timer = Stopwatch.StartNew();
                                           for (int i = 0; i < paths.Length; i++)
                                           {
                                               int p = 100 * i / paths.Length;
                                               Export.Tree(vol.fs, paths[i], dir, 0, token,
                                                           n =>
                                                           {
                                                               if (timer.ElapsedMilliseconds > 250)
                                                               {
                                                                   Report("Saving " + n, p);
                                                                   timer.Restart();
                                                               }
                                                           },
                                                           errors);
                                           }
                                       });
                    }
                    finally
                    {
                        if (errors.Count > 0)
                            File.WriteAllLines(
                                Path.Combine(dir, "Recovery-report-" + Guid.NewGuid().ToString("N") + ".txt"),
                                errors);
                    }
                    Finish(dir, errors.Count == 0
                                    ? "Selected items saved."
                                    : errors.Count + " items skipped. See the report in the output folder.");
                },
                true);
        }
        void Finish(string dir, string msg)
        {
            bar.Value = 100;
            status.Text = msg;
            if (MessageBox.Show(msg + "\n\n" + dir + "\n\nOpen the folder?", Text, MessageBoxButtons.YesNo) ==
                DialogResult.Yes)
                Process.Start("explorer.exe", "\"" + dir + "\"");
        }
        async void Scan()
        {
            await Job(
                async token =>
                {
                    string dir = Export.Folder(imagePath);
                    int count = await Task.Run(() => Carve.Scan(opened.raw, dir, token, Report));
                    Finish(dir, count + " candidate files saved. Open them to check their contents.");
                },
                true);
        }
        void Health()
        {
            HealthPage(null, true);
        }
        internal void HealthPage(int? preferredDisk, bool discover)
        {
            if (discover) ShowStatus(FindingDrives);
            ClearPage("Disk health");
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6,
                Padding = new Padding(30, 16, 30, 16) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.Controls.Add(layout);
            layout.Controls.Add(new Label { Text = "Disk health", Font = new Font(Typeface, 24, FontStyle.Bold),
                AutoSize = true, Margin = new Padding(0, 0, 0, 8) });
            layout.Controls.Add(new Label { Text = "Read the drive’s SMART measurements and Windows status.",
                Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 14) });
            layout.Controls.Add(new Label { Text = "Disk to inspect", AutoSize = true,
                Font = new Font(Typeface, 11, FontStyle.Bold), Margin = new Padding(0, 0, 0, 5) });
            var picker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Disk to inspect",
                Dock = DockStyle.Fill, Margin = Padding.Empty };
            layout.Controls.Add(picker);
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 8) };
            layout.Controls.Add(actions);
            var report = new DataGridView { Dock = DockStyle.Fill, Margin = Padding.Empty, ReadOnly = true,
                RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, BackgroundColor = Color.White, BorderStyle = BorderStyle.FixedSingle,
                AccessibleName = "Disk health readings", AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize };
            report.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            report.DefaultCellStyle.Padding = new Padding(4, 3, 4, 3);
            report.Columns.Add("reading", "Reading");
            report.Columns.Add("value", "Reported value");
            report.Columns[0].FillWeight = 41;
            report.Columns[1].FillWeight = 59;
            foreach (DataGridViewColumn column in report.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
            layout.Controls.Add(report);
            Action read = async () => {
                var disk = picker.SelectedItem as Disk;
                if (disk == null) return;
                await Job(async token => {
                    report.Rows.Clear();
                    var json = await Task.Run(() => Storage.Run("health", disk));
                    var rows = Format.Json().Deserialize<string[][]>(json);
                    foreach (var row in rows) report.Rows.Add(row[0], row[1]);
                    report.ClearSelection();
                    status.Text = "Health readings for " + disk.name + " at " + DateTime.Now.ToShortTimeString();
                }, startingStatus: "Reading disk health…");
            };
            picker.SelectedIndexChanged += (s, e) => read();
            Action find = async () => {
                var prior = picker.SelectedItem as Disk;
                await Job(async token => {
                    report.Rows.Clear();
                    picker.Items.Clear();
                    var json = await Task.Run(() => Storage.Run("health-list"));
                    picker.Items.AddRange(Format.Json().Deserialize<Disk[]>(json));
                    status.Text = picker.Items.Count == 0 ? "No disks found." : "Choose a disk to see its health.";
                }, startingStatus: FindingDrives);
                var match = picker.Items.Cast<Disk>().FirstOrDefault(d => prior != null ? d.id == prior.id : d.number == preferredDisk);
                if (match != null) picker.SelectedItem = match;
                else if (picker.Items.Count > 0 && prior == null && !preferredDisk.HasValue) picker.SelectedIndex = 0;
            };
            Btn(actions, "Find drives", 0, 0, 112, 36, find);
            Btn(actions, "Refresh readings", 0, 0, 146, 36, read);
            if (!Admin()) Btn(actions, "Read as administrator", 0, 0, 186, 36, () => {
                var disk = picker.SelectedItem as Disk;
                if (disk == null) return;
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--health=" + disk.number +
                    " --memory=" + memoryMode) { UseShellExecute = true, Verb = "runas" });
            });
            if (discover) find();
        }
        void Settings()
        {
            Page("Drive settings",
                 "For a healthy volume missing from File Explorer, assign an unused drive letter. If the " +
                     "disk is failing, rescue an image before changing its settings.");
            DiskPicker();
            Btn(body, "Show volumes", 30, 246, 173, 40, Volumes, true);
            AdminHint();
        }
        async void Volumes()
        {
            try
            {
                var d = Current();
                await Job(
                    async token =>
                    {
                        Volume[] list = await Task.Run(
                            () => Format.Json().Deserialize<Volume[]>(Storage.Run("volumes", d)));
                        if (list.Length == 0)
                        {
                            status.Text = "No healthy, supported data volumes found.";
                            return;
                        }
                        using (var form = new Form { Text = "Manage a volume", ClientSize = new Size(540, 320),
                                                     StartPosition = FormStartPosition.CenterParent,
                                                     Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog,
                                                     MaximizeBox = false, MinimizeBox = false })
                        {
                            LabelAt(form, d.ToString(), 20, 16, 505, 48, 11, true);
                            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                            cb.SetBounds(20, 72, 478, 35);
                            form.Controls.Add(cb);
                            cb.Items.AddRange(list);
                            cb.SelectedIndex = 0;
                            var letters = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                            letters.SetBounds(20, 141, 145, 32);
                            form.Controls.Add(letters);
                            var used = DriveInfo.GetDrives().Select(x => x.Name[0]).ToArray();
                            for (char c = 'D'; c <= 'Z'; c++)
                                if (!used.Contains(c))
                                    letters.Items.Add(c);
                            if (letters.Items.Count > 0)
                                letters.SelectedIndex = 0;
                            var name = new TextBox { MaxLength = 32 };
                            name.SetBounds(20, 209, 230, 32);
                            form.Controls.Add(name);
                            cb.SelectedIndexChanged += (s, e) => name.Text = ((Volume)cb.SelectedItem).label;
                            name.Text = list[0].label;
                            string action = null, val = null;
                            Btn(form, "Assign letter", 267, 134, 192, 38,
                                () =>
                                {
                                    if (letters.SelectedItem != null)
                                    {
                                        action = "letter";
                                        val = letters.Text;
                                        form.DialogResult = DialogResult.OK;
                                    }
                                });
                            Btn(form, "Rename volume", 267, 202, 192, 38,
                                () =>
                                {
                                    if (name.Text.Trim().Length > 0)
                                    {
                                        action = "label";
                                        val = name.Text.Trim();
                                        form.DialogResult = DialogResult.OK;
                                    }
                                });
                            if (form.ShowDialog(this) != DialogResult.OK)
                                return;
                            Volume v = (Volume)cb.SelectedItem;
                            if (!Admin())
                                throw new IOException("Restart as administrator to change a volume setting.");
                            if (MessageBox.Show(
                                    "Change the " + (action == "letter" ? "drive letter" : "volume label") +
                                        " for " + v + " on " + d.name + " to " + val + "?",
                                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                                return;
                            await Task.Run(() => Storage.Run(action, d, val, v));
                            status.Text = "Volume setting updated.";
                        }
                    });
            }
            catch (Exception ex)
            {
                Error(ex);
            }
        }
        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new App());
        }
    }
}
