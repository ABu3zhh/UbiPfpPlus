using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace UbiPfpPlus
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int processId);

        static Mutex mutex;
        public static EventWaitHandle ShowEvent;

        [STAThread]
        static void Main(string[] args)
        {
            SetProcessDPIAware();
            bool created;
            mutex = new Mutex(true, "UbiPfpPlus_SingleInstance", out created);
            ShowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "UbiPfpPlus_Show");
            if (!created)
            {
                if (args.Length == 0)
                {
                    AllowSetForegroundWindow(-1);
                    ShowEvent.Set();
                    return;
                }
                // An elevated relaunch waits for the previous instance to exit.
                try { if (!mutex.WaitOne(15000)) return; }
                catch (AbandonedMutexException) { }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args));
            GC.KeepAlive(mutex);
        }
    }

    class CropBox : Panel
    {
        public CropBox()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }
    }

    class MainForm : Form
    {
        const string CommunityApi = "https://api.github.com/repos/kran27/ubipfps/contents/pfps";
        static readonly string[] Suffixes = { "-default_256_256.png", "_256.png", "_128.png", "_64.png" };
        static readonly int[] Sizes = { 256, 256, 128, 64 };
        static readonly Regex GuidRx = new Regex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");
        static readonly Regex AvatarFileRx = new Regex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}(-default_256_256|_256|_128|_64)\.png$");

        readonly string appDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UbiPfpPlus");
        string MyPng { get { return Path.Combine(appDir, "my.png"); } }
        string SettingsFile { get { return Path.Combine(appDir, "settings.txt"); } }
        string CommunityDir { get { return Path.Combine(appDir, "community"); } }

        readonly string[] startArgs;
        readonly bool isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        readonly Dictionary<string, string> writtenHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        Bitmap source;
        Bitmap preview;
        float zoom = 1f;
        PointF offset;
        Point dragStart;
        PointF dragOffsetStart;
        bool dragging, dragged, syncing, exiting, trayHintShown;
        string avatarDir;

        CropBox editor;
        Panel[] previewPanels;
        TrackBar zoomBar;
        ComboBox accountBox;
        TextBox folderBox;
        CheckBox keepAppliedBox, syncBox, trayBox;
        Button applyBtn, syncBtn;
        ToolStripStatusLabel statusLabel;
        NotifyIcon tray;
        FileSystemWatcher watcher;
        System.Windows.Forms.Timer debounce, syncTimer;

        public MainForm(string[] args)
        {
            startArgs = args;
            Directory.CreateDirectory(appDir);
            BuildUi();
            LoadSettings();
            if (File.Exists(MyPng))
            {
                try { SetSource(LoadBitmap(MyPng), false); }
                catch (Exception) { Status("Your saved picture couldn't be read. Choose your image again."); }
            }
            ThreadPool.RegisterWaitForSingleObject(Program.ShowEvent, delegate
            {
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)ShowFromTray); }
                catch (InvalidOperationException) { }
            }, null, -1, false);
        }

        // ---------- UI ----------

        void BuildUi()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Ubisoft Profile Picture Tool+" + (isAdmin ? "  (Administrator)" : "");
            ClientSize = new Size(660, 560);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9F);
            KeyPreview = true;
            AllowDrop = true;
            Icon = MakeIcon();

            var acct = new GroupBox { Text = "Account", Location = new Point(12, 8), Size = new Size(636, 84) };
            acct.Controls.Add(new Label { Text = "Ubisoft account ID:", Location = new Point(12, 25), AutoSize = true });
            accountBox = new ComboBox { Location = new Point(140, 21), Width = 300, DropDownStyle = ComboBoxStyle.DropDown };
            var detectBtn = new Button { Text = "Detect", Location = new Point(448, 20), Width = 80 };
            detectBtn.Click += delegate { DetectAccounts(true); };
            acct.Controls.Add(new Label { Text = "Avatar cache folder:", Location = new Point(12, 54), AutoSize = true });
            folderBox = new TextBox { Location = new Point(140, 51), Width = 388, ReadOnly = true };
            var browseBtn = new Button { Text = "Change...", Location = new Point(536, 50), Width = 88 };
            browseBtn.Click += delegate { ChooseFolder(); };
            acct.Controls.AddRange(new Control[] { accountBox, detectBtn, folderBox, browseBtn });
            Controls.Add(acct);

            editor = new CropBox { Location = new Point(12, 104), Size = new Size(320, 320), BackColor = Color.FromArgb(30, 30, 34), Cursor = Cursors.Hand, AllowDrop = true };
            editor.Paint += EditorPaint;
            editor.MouseDown += EditorMouseDown;
            editor.MouseMove += EditorMouseMove;
            editor.MouseUp += EditorMouseUp;
            editor.MouseWheel += EditorMouseWheel;
            editor.MouseEnter += delegate { editor.Focus(); };
            Controls.Add(editor);

            Controls.Add(new Label { Text = "Zoom", Location = new Point(12, 436), AutoSize = true });
            zoomBar = new TrackBar { Location = new Point(52, 430), Width = 280, Minimum = 100, Maximum = 500, TickFrequency = 50, Value = 100 };
            zoomBar.ValueChanged += delegate { zoom = zoomBar.Value / 100f; CropChanged(); };
            Controls.Add(zoomBar);

            var openBtn = new Button { Text = "Open image...", Location = new Point(12, 476), Width = 104 };
            openBtn.Click += delegate { BrowseImage(); };
            var pasteBtn = new Button { Text = "Paste", Location = new Point(122, 476), Width = 100 };
            pasteBtn.Click += delegate { PasteImage(); };
            var resetBtn = new Button { Text = "Reset crop", Location = new Point(228, 476), Width = 104 };
            resetBtn.Click += delegate { offset = PointF.Empty; zoomBar.Value = 100; CropChanged(); };
            Controls.AddRange(new Control[] { openBtn, pasteBtn, resetBtn });

            Controls.Add(new Label { Text = "Preview", Location = new Point(352, 104), AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
            int[] pv = { 128, 64, 32 };
            previewPanels = new Panel[pv.Length];
            int x = 352;
            for (int i = 0; i < pv.Length; i++)
            {
                int s = pv[i];
                var p = new CropBox { Location = new Point(x, 128 + (128 - s) / 2), Size = new Size(s, s), TabStop = false };
                p.Paint += PreviewPaint;
                previewPanels[i] = p;
                Controls.Add(p);
                x += s + 16;
            }

            applyBtn = new Button { Text = "Apply picture", Location = new Point(352, 272), Size = new Size(296, 40), Font = new Font(Font, FontStyle.Bold) };
            applyBtn.Click += delegate { ApplyPicture(true); };
            var restoreBtn = new Button { Text = "Restore original", Location = new Point(352, 318), Width = 145 };
            restoreBtn.Click += delegate { RestoreOriginal(true); };
            var clearBtn = new Button { Text = "Clear avatar cache", Location = new Point(503, 318), Width = 145 };
            clearBtn.Click += delegate { ClearCache(true); };
            Controls.AddRange(new Control[] { applyBtn, restoreBtn, clearBtn });

            keepAppliedBox = new CheckBox { Text = "Re-apply automatically if Ubisoft Connect replaces it", Location = new Point(352, 358), AutoSize = true };
            syncBox = new CheckBox { Text = "Show community pictures (sync every 30 min)", Location = new Point(352, 382), AutoSize = true };
            trayBox = new CheckBox { Text = "Keep running in the tray when closed", Location = new Point(352, 406), AutoSize = true };
            keepAppliedBox.CheckedChanged += delegate { SaveSettings(); SetupWatcher(); };
            syncBox.CheckedChanged += delegate { SaveSettings(); syncTimer.Enabled = syncBox.Checked; };
            trayBox.CheckedChanged += delegate { SaveSettings(); };
            Controls.AddRange(new Control[] { keepAppliedBox, syncBox, trayBox });

            syncBtn = new Button { Text = "Sync community pictures now", Location = new Point(352, 436), Width = 296 };
            syncBtn.Click += async delegate { await SyncCommunityAsync(true); };
            Controls.Add(syncBtn);

            Controls.Add(new Label
            {
                Text = "Local only: no password needed, nothing is uploaded. Only you see your picture. Restart Ubisoft Connect to see changes.",
                Location = new Point(352, 470), Size = new Size(296, 48), ForeColor = Color.DimGray
            });

            var strip = new StatusStrip();
            statusLabel = new ToolStripStatusLabel("Ready") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            strip.Items.Add(statusLabel);
            Controls.Add(strip);

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open", null, delegate { ShowFromTray(); });
            menu.Items.Add("Re-apply my picture", null, delegate { ApplyPicture(false); });
            menu.Items.Add("Sync community pictures", null, async delegate { await SyncCommunityAsync(false); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { exiting = true; Close(); });
            tray = new NotifyIcon { Icon = Icon, Text = "Ubisoft Profile Picture Tool+", ContextMenuStrip = menu };
            tray.DoubleClick += delegate { ShowFromTray(); };

            debounce = new System.Windows.Forms.Timer { Interval = 1500 };
            debounce.Tick += delegate { debounce.Stop(); CheckAndReapply(); };
            syncTimer = new System.Windows.Forms.Timer { Interval = 30 * 60 * 1000 };
            syncTimer.Tick += async delegate { CheckAndReapply(); await SyncCommunityAsync(false); };

            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
            editor.DragEnter += OnDragEnter;
            editor.DragDrop += OnDragDrop;
            KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.V) { PasteImage(); e.Handled = true; } };
            accountBox.TextChanged += delegate { SaveSettings(); SetupWatcher(); };
            Resize += delegate { if (WindowState == FormWindowState.Minimized && trayBox.Checked) HideToTray(); };

            ResumeLayout(false);
            PerformLayout();
        }

        static Icon MakeIcon()
        {
            using (var b = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var br = new LinearGradientBrush(new Rectangle(0, 0, 32, 32), Color.FromArgb(0, 112, 255), Color.FromArgb(120, 60, 255), 45f))
                    g.FillEllipse(br, 1, 1, 30, 30);
                g.FillEllipse(Brushes.White, 11, 6, 10, 10);
                g.FillPie(Brushes.White, 6, 18, 20, 18, 180, 180);
                return Icon.FromHandle(b.GetHicon());
            }
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            syncTimer.Enabled = syncBox.Checked;
            SetupWatcher();

            string arg = startArgs.Length > 0 ? startArgs[0] : "";
            if (arg == "--apply") ApplyPicture(false);
            else if (arg == "--restore") RestoreOriginal(false);
            else if (arg == "--clear") ClearCache(false);
            else if (keepAppliedBox.Checked && File.Exists(MyPng)) CheckAndReapply();

            if (arg == "--sync" || syncBox.Checked) await SyncCommunityAsync(arg == "--sync");
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing && trayBox.Checked)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            if (watcher != null) { watcher.Dispose(); watcher = null; }
            debounce.Stop();
            syncTimer.Stop();
            tray.Visible = false;
            base.OnFormClosing(e);
        }

        void HideToTray()
        {
            Hide();
            tray.Visible = true;
            if (!trayHintShown)
            {
                tray.ShowBalloonTip(3000, "Still running", "The tool keeps your picture applied from the tray. Right-click the icon to exit.", ToolTipIcon.Info);
                trayHintShown = true;
            }
        }

        void ShowFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            tray.Visible = false;
        }

        void Status(string msg)
        {
            statusLabel.Text = DateTime.Now.ToString("HH:mm") + "  " + msg;
        }

        // ---------- Settings ----------

        void LoadSettings()
        {
            var s = new Dictionary<string, string>();
            if (File.Exists(SettingsFile))
                foreach (var line in File.ReadAllLines(SettingsFile))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) s[line.Substring(0, i)] = line.Substring(i + 1);
                }
            string v;
            avatarDir = s.TryGetValue("avatarDir", out v) && v.Length > 0 ? v : Path.Combine(DetectLauncherDir(), "cache", "avatars");
            folderBox.Text = avatarDir;
            // Set the saved ID before detection so the combo box never selects a detected item over it.
            if (s.TryGetValue("userId", out v) && v.Length > 0) accountBox.Text = v;
            DetectAccounts(false);
            keepAppliedBox.Checked = s.TryGetValue("keepApplied", out v) && v == "1";
            syncBox.Checked = s.TryGetValue("sync", out v) && v == "1";
            trayBox.Checked = s.TryGetValue("tray", out v) && v == "1";
        }

        void SaveSettings()
        {
            if (folderBox == null || keepAppliedBox == null || syncBox == null || trayBox == null) return;
            File.WriteAllLines(SettingsFile, new[]
            {
                "userId=" + accountBox.Text.Trim(),
                "avatarDir=" + avatarDir,
                "keepApplied=" + (keepAppliedBox.Checked ? "1" : "0"),
                "sync=" + (syncBox.Checked ? "1" : "0"),
                "tray=" + (trayBox.Checked ? "1" : "0"),
            });
        }

        static string DetectLauncherDir()
        {
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var k = hklm.OpenSubKey(@"SOFTWARE\Ubisoft\Launcher"))
                    {
                        if (k == null) continue;
                        var dir = k.GetValue("InstallDir") as string;
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir.TrimEnd('\\', '/');
                    }
                }
                catch (Exception) { }
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Ubisoft", "Ubisoft Game Launcher");
        }

        void DetectAccounts(bool interactive)
        {
            var ids = new List<string>();
            string saves = null;
            try
            {
                string cache = Path.GetDirectoryName(avatarDir);
                string launcher = cache == null ? null : Path.GetDirectoryName(cache);
                if (launcher != null) saves = Path.Combine(launcher, "savegames");
            }
            catch (ArgumentException) { }
            if (saves != null && Directory.Exists(saves))
                ids.AddRange(Directory.GetDirectories(saves).Select(Path.GetFileName).Where(n => GuidRx.IsMatch(n)));
            string current = accountBox.Text;
            accountBox.Items.Clear();
            accountBox.Items.AddRange(ids.Cast<object>().ToArray());
            if (ids.Count > 0 && (interactive || current.Length == 0)) accountBox.Text = ids[0];
            if (interactive)
                Status(ids.Count == 0 ? "No accounts found. Log in to Ubisoft Connect once, or paste your account ID." :
                       ids.Count == 1 ? "Found your account." : "Found " + ids.Count + " accounts. Pick yours from the list.");
        }

        void ChooseFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Choose the Ubisoft Connect avatar cache folder (usually ...\\Ubisoft Game Launcher\\cache\\avatars)", SelectedPath = Directory.Exists(avatarDir) ? avatarDir : "" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                avatarDir = d.SelectedPath;
                folderBox.Text = avatarDir;
                SaveSettings();
                SetupWatcher();
            }
        }

        // ---------- Image loading ----------

        static Bitmap LoadBitmap(string path)
        {
            using (var fs = File.OpenRead(path))
            using (var img = Image.FromStream(fs))
                return Normalize(img);
        }

        static Bitmap Normalize(Image img)
        {
            var bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, img.Width, img.Height);
            if (img.PropertyIdList.Contains(0x0112))
            {
                switch (img.GetPropertyItem(0x0112).Value[0])
                {
                    case 2: bmp.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                    case 3: bmp.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                    case 4: bmp.RotateFlip(RotateFlipType.Rotate180FlipX); break;
                    case 5: bmp.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                    case 6: bmp.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                    case 7: bmp.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                    case 8: bmp.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
                }
            }
            const int max = 2048;
            if (bmp.Width <= max && bmp.Height <= max) return bmp;
            float f = (float)max / Math.Max(bmp.Width, bmp.Height);
            var small = ResizeImage(bmp, new RectangleF(0, 0, bmp.Width, bmp.Height), Math.Max(1, (int)(bmp.Width * f)), Math.Max(1, (int)(bmp.Height * f)));
            bmp.Dispose();
            return small;
        }

        static Bitmap ResizeImage(Image src, RectangleF from, int w, int h)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            using (var ia = new ImageAttributes())
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, w, h), from.X, from.Y, from.Width, from.Height, GraphicsUnit.Pixel, ia);
            }
            return bmp;
        }

        void BrowseImage()
        {
            using (var d = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*", Title = "Choose a profile picture" })
                if (d.ShowDialog(this) == DialogResult.OK) LoadFromFile(d.FileName);
        }

        void LoadFromFile(string path)
        {
            try { SetSource(LoadBitmap(path), true); Status("Loaded " + Path.GetFileName(path) + ". Drag to move, scroll to zoom."); }
            catch (Exception) { MessageBox.Show(this, "That file couldn't be opened as an image.", "Unsupported image", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void PasteImage()
        {
            if (Clipboard.ContainsImage())
            {
                using (var img = Clipboard.GetImage()) SetSource(Normalize(img), true);
                Status("Pasted image from clipboard.");
            }
            else if (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Count > 0)
                LoadFromFile(Clipboard.GetFileDropList()[0]);
            else
                Status("The clipboard doesn't contain an image.");
        }

        void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0) LoadFromFile(files[0]);
        }

        void SetSource(Bitmap bmp, bool resetCrop)
        {
            if (source != null) source.Dispose();
            source = bmp;
            if (resetCrop) { offset = PointF.Empty; zoomBar.Value = 100; }
            CropChanged();
        }

        // ---------- Cropping ----------

        RectangleF GetCrop()
        {
            float side = Math.Min(source.Width, source.Height) / zoom;
            float half = side / 2f;
            float cx = Math.Max(half, Math.Min(source.Width - half, source.Width / 2f + offset.X));
            float cy = Math.Max(half, Math.Min(source.Height - half, source.Height / 2f + offset.Y));
            offset = new PointF(cx - source.Width / 2f, cy - source.Height / 2f);
            return new RectangleF(cx - half, cy - half, side, side);
        }

        Bitmap RenderCrop(int size)
        {
            return ResizeImage(source, GetCrop(), size, size);
        }

        void CropChanged()
        {
            if (preview != null) preview.Dispose();
            preview = source == null ? null : RenderCrop(128);
            editor.Invalidate();
            foreach (var p in previewPanels) p.Invalidate();
        }

        void EditorPaint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            var rc = editor.ClientRectangle;
            if (source == null)
            {
                TextRenderer.DrawText(g, "Drop an image here\nor click to browse\n\n(Ctrl+V to paste)", Font, rc, Color.Gainsboro,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            g.InterpolationMode = dragging ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var crop = GetCrop();
            g.DrawImage(source, rc, crop.X, crop.Y, crop.Width, crop.Height, GraphicsUnit.Pixel);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = new GraphicsPath(FillMode.Alternate))
            using (var shade = new SolidBrush(Color.FromArgb(140, 0, 0, 0)))
            using (var pen = new Pen(Color.FromArgb(200, 255, 255, 255), 1.5f))
            {
                path.AddRectangle(rc);
                path.AddEllipse(1, 1, rc.Width - 3, rc.Height - 3);
                g.FillPath(shade, path);
                g.DrawEllipse(pen, 1, 1, rc.Width - 3, rc.Height - 3);
            }
        }

        void PreviewPaint(object sender, PaintEventArgs e)
        {
            var p = (Control)sender;
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            int s = p.ClientSize.Width;
            if (preview == null)
            {
                g.FillEllipse(Brushes.Gainsboro, 0, 0, s - 1, s - 1);
                return;
            }
            using (var tb = new TextureBrush(preview, WrapMode.Clamp))
            {
                tb.ScaleTransform((float)s / preview.Width, (float)s / preview.Height);
                g.FillEllipse(tb, 0, 0, s - 1, s - 1);
            }
        }

        void EditorMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            dragged = false;
            dragStart = e.Location;
            dragOffsetStart = offset;
            if (source != null) editor.Cursor = Cursors.SizeAll;
        }

        void EditorMouseMove(object sender, MouseEventArgs e)
        {
            if (!dragging || source == null) return;
            int dx = e.X - dragStart.X, dy = e.Y - dragStart.Y;
            if (Math.Abs(dx) + Math.Abs(dy) > 3) dragged = true;
            if (!dragged) return;
            float scale = GetCrop().Width / editor.ClientSize.Width;
            offset = new PointF(dragOffsetStart.X - dx * scale, dragOffsetStart.Y - dy * scale);
            editor.Invalidate();
        }

        void EditorMouseUp(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            editor.Cursor = Cursors.Hand;
            if (!dragged) BrowseImage();
            else CropChanged();
        }

        void EditorMouseWheel(object sender, MouseEventArgs e)
        {
            if (source == null) return;
            zoomBar.Value = Math.Max(zoomBar.Minimum, Math.Min(zoomBar.Maximum, zoomBar.Value + (e.Delta > 0 ? 20 : -20)));
        }

        // ---------- Writing to the launcher cache ----------

        string UserId
        {
            get { return accountBox.Text.Trim(); }
        }

        static string Hash(byte[] data)
        {
            using (var sha = SHA1.Create()) return BitConverter.ToString(sha.ComputeHash(data));
        }

        void WriteSizes(Bitmap master, string id, bool track)
        {
            Directory.CreateDirectory(avatarDir);
            for (int i = 0; i < Suffixes.Length; i++)
            {
                string path = Path.Combine(avatarDir, id + Suffixes[i]);
                byte[] bytes;
                using (var bmp = ResizeImage(master, new RectangleF(0, 0, master.Width, master.Height), Sizes[i], Sizes[i]))
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    bytes = ms.ToArray();
                }
                File.WriteAllBytes(path, bytes);
                if (track) writtenHashes[path] = Hash(bytes);
            }
        }

        string BackupDir(string id)
        {
            return Path.Combine(appDir, "backup", id);
        }

        void BackupOriginals(string id)
        {
            string dir = BackupDir(id);
            if (Directory.Exists(dir)) return;
            Directory.CreateDirectory(dir);
            foreach (var suf in Suffixes)
            {
                string src = Path.Combine(avatarDir, id + suf);
                if (File.Exists(src)) File.Copy(src, Path.Combine(dir, id + suf));
            }
        }

        bool ValidateAccount()
        {
            if (GuidRx.IsMatch(UserId)) return true;
            MessageBox.Show(this, "Enter your Ubisoft account ID (looks like 1a2b3c4d-...). Click Detect to find it automatically.",
                "Account ID needed", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        // Writes need admin rights when the cache lives under Program Files.
        bool RunPrivileged(Action action, string relaunchArg, bool interactive, string what)
        {
            try
            {
                action();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                if (interactive && !isAdmin &&
                    MessageBox.Show(this, "Windows needs administrator permission to " + what + " in the Ubisoft Connect folder.\n\nRestart this tool as administrator?",
                        "Administrator permission needed", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    RelaunchElevated(relaunchArg);
                else
                    Status("Couldn't " + what + ": access denied. Run the tool as administrator.");
            }
            catch (Exception ex)
            {
                Status("Couldn't " + what + ": " + ex.Message);
            }
            return false;
        }

        void RelaunchElevated(string arg)
        {
            SaveSettings();
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, arg) { Verb = "runas", UseShellExecute = true });
                exiting = true;
                Close();
            }
            catch (Win32Exception)
            {
                Status("Administrator permission was declined.");
            }
        }

        void ApplyPicture(bool interactive)
        {
            if (interactive)
            {
                if (source == null) { MessageBox.Show(this, "Choose an image first.", "No image", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                if (!ValidateAccount()) return;
                using (var master = RenderCrop(512)) master.Save(MyPng, ImageFormat.Png);
            }
            if (!File.Exists(MyPng) || !GuidRx.IsMatch(UserId)) return;

            string id = UserId;
            bool ok = RunPrivileged(() =>
            {
                using (var master = LoadBitmap(MyPng))
                {
                    BackupOriginals(id);
                    WriteSizes(master, id, true);
                }
            }, "--apply", interactive, "write your picture");
            if (!ok) return;
            SetupWatcher();
            Status("Picture applied. Restart Ubisoft Connect to see it.");
            if (interactive) tray.ShowBalloonTip(2500, "Picture applied", "Restart Ubisoft Connect to see your new profile picture.", ToolTipIcon.Info);
        }

        void RestoreOriginal(bool interactive)
        {
            if (!GuidRx.IsMatch(UserId)) { if (interactive) ValidateAccount(); return; }
            string id = UserId;
            string dir = BackupDir(id);
            if (!Directory.Exists(dir)) { Status("Nothing to restore for this account."); return; }
            bool ok = RunPrivileged(() =>
            {
                foreach (var suf in Suffixes)
                {
                    string dst = Path.Combine(avatarDir, id + suf);
                    string bak = Path.Combine(dir, id + suf);
                    if (File.Exists(bak)) File.Copy(bak, dst, true);
                    else if (File.Exists(dst)) File.Delete(dst);
                }
            }, "--restore", interactive, "restore your picture");
            if (!ok) return;
            Directory.Delete(dir, true);
            if (File.Exists(MyPng)) File.Delete(MyPng);
            writtenHashes.Clear();
            keepAppliedBox.Checked = false;
            Status("Original picture restored. Restart Ubisoft Connect to see it.");
        }

        void ClearCache(bool interactive)
        {
            var files = Directory.Exists(avatarDir)
                ? Directory.GetFiles(avatarDir, "*.png").Where(f => AvatarFileRx.IsMatch(Path.GetFileName(f))).ToList()
                : new List<string>();
            if (files.Count == 0) { Status("No Ubisoft avatar files found in that folder."); return; }
            if (interactive && MessageBox.Show(this, "Delete " + files.Count + " cached Ubisoft avatar files in\n" + avatarDir + "?\n\nOnly Ubisoft avatar files are removed. Ubisoft Connect downloads them again as needed. Your backup and chosen picture are kept.",
                    "Clear avatar cache", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            int n = 0;
            bool ok = RunPrivileged(() =>
            {
                foreach (var f in files) { File.Delete(f); n++; }
            }, "--clear", interactive, "clear the avatar cache");
            if (!ok) return;
            writtenHashes.Clear();
            Status("Cleared " + n + " cached avatar files.");
        }

        // ---------- Keep applied ----------

        void SetupWatcher()
        {
            if (watcher != null) { watcher.Dispose(); watcher = null; }
            if (keepAppliedBox == null || !keepAppliedBox.Checked || !GuidRx.IsMatch(UserId) || !Directory.Exists(avatarDir)) return;
            watcher = new FileSystemWatcher(avatarDir, UserId + "*.png")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            FileSystemEventHandler h = (s, e) =>
            {
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { debounce.Stop(); debounce.Start(); })); }
                catch (InvalidOperationException) { }
            };
            watcher.Changed += h;
            watcher.Created += h;
            watcher.Deleted += h;
            watcher.Renamed += (s, e) => h(s, e);
            watcher.EnableRaisingEvents = true;
        }

        void CheckAndReapply()
        {
            if (!keepAppliedBox.Checked || !File.Exists(MyPng) || !GuidRx.IsMatch(UserId)) return;
            bool needed = false;
            foreach (var suf in Suffixes)
            {
                string path = Path.Combine(avatarDir, UserId + suf);
                string expected;
                try
                {
                    if (!File.Exists(path) || !writtenHashes.TryGetValue(path, out expected) || Hash(File.ReadAllBytes(path)) != expected) { needed = true; break; }
                }
                catch (IOException) { needed = true; break; }
            }
            if (!needed) return;
            ApplyPicture(false);
            if (Visible == false) tray.ShowBalloonTip(2000, "Picture re-applied", "Ubisoft Connect replaced your picture, so it was put back.", ToolTipIcon.Info);
        }

        // ---------- Community pictures ----------

        async Task SyncCommunityAsync(bool interactive)
        {
            if (syncing) return;
            syncing = true;
            syncBtn.Enabled = false;
            Status("Syncing community pictures...");
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                Directory.CreateDirectory(CommunityDir);
                string indexFile = Path.Combine(CommunityDir, "index.txt");
                var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(indexFile))
                    foreach (var line in File.ReadAllLines(indexFile))
                    {
                        var parts = line.Split(' ');
                        if (parts.Length == 2) index[parts[0]] = parts[1];
                    }

                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("UbiPfpPlus/1.0");
                    string json = await http.GetStringAsync(CommunityApi);
                    var list = new JavaScriptSerializer().Deserialize<List<Dictionary<string, object>>>(json);
                    int updated = 0, total = 0, failed = 0;
                    string me = UserId;

                    foreach (var item in list)
                    {
                        string name = item.ContainsKey("name") ? item["name"] as string : null;
                        string sha = item.ContainsKey("sha") ? item["sha"] as string : null;
                        string url = item.ContainsKey("download_url") ? item["download_url"] as string : null;
                        if (name == null || sha == null || url == null || !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
                        string id = name.Substring(0, name.Length - 4);
                        Uri uri;
                        if (!GuidRx.IsMatch(id) || !Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                            uri.Scheme != Uri.UriSchemeHttps || uri.Host != "raw.githubusercontent.com") continue;
                        total++;
                        if (string.Equals(id, me, StringComparison.OrdinalIgnoreCase)) continue;

                        string cached = Path.Combine(CommunityDir, id + ".png");
                        string known;
                        bool fresh = File.Exists(cached) && index.TryGetValue(id, out known) && known == sha;
                        bool missing = Suffixes.Any(suf => !File.Exists(Path.Combine(avatarDir, id + suf)));
                        if (fresh && !missing) continue;

                        try
                        {
                            byte[] data = fresh ? null : await http.GetByteArrayAsync(uri);
                            await Task.Run(() =>
                            {
                                // Re-encode instead of copying raw downloaded bytes.
                                Bitmap master;
                                if (data != null)
                                {
                                    if (data.Length > 10 * 1024 * 1024) throw new InvalidDataException("too large");
                                    using (var ms = new MemoryStream(data))
                                    using (var img = Image.FromStream(ms))
                                    using (var norm = Normalize(img))
                                        master = ResizeImage(norm, SquareCenter(norm), 256, 256);
                                    master.Save(cached, ImageFormat.Png);
                                }
                                else master = LoadBitmap(cached);
                                using (master) WriteSizes(master, id, false);
                            });
                            index[id] = sha;
                            updated++;
                        }
                        catch (UnauthorizedAccessException) { throw; }
                        catch (Exception) { failed++; }
                    }

                    File.WriteAllLines(indexFile, index.Select(kv => kv.Key + " " + kv.Value));
                    Status("Community sync done: " + total + " pictures, " + updated + " updated" + (failed > 0 ? ", " + failed + " failed" : "") + ".");
                }
            }
            catch (UnauthorizedAccessException)
            {
                if (interactive && !isAdmin &&
                    MessageBox.Show(this, "Windows needs administrator permission to add community pictures to the Ubisoft Connect folder.\n\nRestart this tool as administrator?",
                        "Administrator permission needed", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    RelaunchElevated("--sync");
                else
                    Status("Community sync needs administrator rights to write to the Ubisoft folder.");
            }
            catch (Exception ex)
            {
                Status("Community sync failed: " + ex.Message);
            }
            finally
            {
                syncing = false;
                syncBtn.Enabled = true;
            }
        }

        static RectangleF SquareCenter(Image img)
        {
            float s = Math.Min(img.Width, img.Height);
            return new RectangleF((img.Width - s) / 2f, (img.Height - s) / 2f, s, s);
        }
    }
}
