// EncodeMedia - a small Windows front end for Encode-Media.ps1.
// Pick the video files, pick the output folder, choose quality and encoder, press Start.
// The encoding itself is done by Encode-Media.ps1, which must sit in the same folder as EncodeMedia.exe.
//
// Written in C# 5 so the compiler that ships with Windows can build it (see Build-Exe.bat).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// The installer reads its version number from AssemblyFileVersion, so bump it here for every release.
[assembly: AssemblyTitle("cVa Encoder for Plex")]
[assembly: AssemblyDescription("HEVC batch re-encoder with Dolby Vision and HDR10+ support")]
[assembly: AssemblyProduct("cVa Encoder for Plex")]
[assembly: AssemblyCompany("cVa Encoder for Plex")]
[assembly: AssemblyCopyright("Copyright (c) 2026")]
[assembly: AssemblyVersion("2.5.0.0")]
[assembly: AssemblyFileVersion("2.5.0.0")]

namespace EncodeMediaGui
{
    internal static class Program
    {
        // The installer (AppMutex) checks this name to see whether the app is still open before upgrading or uninstalling.
        internal const string MutexName = "EncodeMediaAppMutex";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            bool created;
            using (Mutex m = new Mutex(false, MutexName, out created))
            {
                try { SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                // files or folders given on the command line (or dropped on the exe / shortcut) are added to the list
                Application.Run(new MainForm(args));
                GC.KeepAlive(m);
            }
        }

        internal static string VersionText()
        {
            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            return v.Major + "." + v.Minor + "." + v.Build;
        }
    }

    internal sealed class MainForm : Form
    {
        private const string ScriptName = "Encode-Media.ps1";
        private static readonly string[] VideoExtensions =
            { ".mkv", ".mp4", ".mov", ".m4v", ".avi", ".ts", ".m2ts", ".wmv", ".webm" };
        // quality presets: the name handed to Encode-Media.ps1 and the text shown in the list (same order as the dropdown)
        private static readonly string[] QualityKeys = { "Low", "Medium", "High", "VeryHigh", "Extreme" };
        private static readonly string[] QualityShort = { "Low 2-3", "Medium 3-5", "High 5-8", "Very High 8-10", "Extreme 10-15" };
        private static readonly string[] ResolutionKeys = { "1080p", "720p" };
        // file list columns
        private const int ColQuality = 2, ColAudio = 3, ColSubs = 4, ColStatus = 5, ColFolder = 6;
        private readonly Dictionary<string, int> fileQuality = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int defaultQuality = 2;     // High
        private const int AvgBitrate = 5;   // the "Average bitrate" item after the presets
        private int bitrateKbps = 9000;
        private readonly Dictionary<string, int> fileKbps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private FieldBox kbpsBox;
        private TextBox txtKbps;
        private bool syncingQuality;
        private ChoiceList cmbResolution;
        private Label lblQualityHint;

        private readonly float scale;
        private readonly Dictionary<string, bool> known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private ListView lv;
        private Label lblTotal;
        private Label lblStatus;
        private TextBox txtOut;
        private CheckBox chkDark;
        private bool dark = true;
        private bool loadingSettings;
        private ChoiceList cmbQuality;
        private ToggleSwitch chkDelete;
        private ToggleSwitch chkTags, chkChapters, chkCover, chkNames;
        private ListView lvAudio, lvSubs;
        private Label lblTracks, lblAudio, lblSubs;
        private FlatBtn btnConvert;
        private bool showing;
        private ListViewItem firstNewItem;
        private readonly Dictionary<string, FileTracks> tracks = new Dictionary<string, FileTracks>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> probeQueue = new Queue<string>();
        private bool probeWorkerRunning;
        private FlatBtn btnAdd, btnAddFolder, btnRemove, btnClear, btnBrowse, btnStart, btnOpen;

        private Process running;
        private string tempList;
        private string lastInputDir = "";

        // progress of the running encode (fed by the @@ lines Encode-Media.ps1 prints with -GuiMode)
        private Label lblNow, lblStep, lblPct, lblDetail;
        private SlimProgress pbFile;
        private TextBox txtLog;
        private FlatBtn btnCancel, btnLogs;
        private bool cancelling;
        private string currentPath, currentJobDir, lastError;
        private int runTotal, cntOk, cntSkip, cntFail;
        private const int StQueued = 1, StRunning = 2, StDone = 3, StFailed = 4, StSkipped = 5, StCancelled = 6;
        private const int StWaiting = 7;     // put in the queue during a run (Add to queue); encoded in a follow-up run that starts by itself
        private const int StPending = 8;     // added during a run, not queued yet: tracks and quality can be chosen first
        private readonly HashSet<string> runFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // files handed to the running script
        private readonly Dictionary<string, int> fileState = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public MainForm(string[] startFiles)
        {
            if (startFiles != null && startFiles.Length > 0)
                Shown += delegate { AddPaths(startFiles); };
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) { scale = g.DpiX / 96f; }
            Ui.Scale = scale;

            Text = "cVa Encoder for Plex " + Program.VersionText();
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterScreen;
            // a roomy window, but never bigger than the screen
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(S(1180), area.Width * 92 / 100), Math.Min(S(820), area.Height * 90 / 100));
            MinimumSize = new Size(Math.Min(S(960), area.Width), Math.Min(S(700), area.Height));
            AllowDrop = true;
            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
            FormClosing += OnFormClosing;

            BuildLayout();
            LoadSettings();
            ApplyTheme(chkDark.Checked);
            Load += delegate { ApplyNativeTheme(); };   // title bar, scroll bars and list headers need window handles
            UpdateTotals();

            string script = ScriptPath();
            if (!File.Exists(script))
                SetStatus("Cannot find " + ScriptName + " next to this program. Put both files in the same folder.", true);
            else if (txtOut.Text.Trim().Length == 0)
                SetStatus("First choose where to save the encoded files (Save to → Change). It's remembered for next time.", false);
            else
                SetStatus("Add files or drop them on the queue, pick the tracks to keep, then press Start.", false);
        }

        private int S(int v) { return (int)Math.Round(v * scale); }

        // ------------------------------------------------------------------ layout
        // Header bar, then the body (queue + tracks on the left, settings on the right), the log (hidden until asked
        // for) and the footer with the progress and the Start / Cancel buttons.
        private TableLayoutPanel root;
        private Card logCard;
        private FlatBtn btnTheme, btnLog;
        private Label lblEmpty, lblTracksFile;
        private readonly ToolTip tips = new ToolTip();
        private const int LogRow = 2;

        private void BuildLayout()
        {
            root = Grid(1, 4);
            root.Dock = DockStyle.Fill;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(64)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(128)));
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);

            TableLayoutPanel body = Grid(2, 1);
            body.Dock = DockStyle.Fill;
            body.Padding = new Padding(S(14), S(14), S(14), S(12));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(296)));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.Controls.Add(body, 0, 1);

            TableLayoutPanel left = Grid(1, 2);
            left.Dock = DockStyle.Fill;
            left.Margin = new Padding(0, 0, S(12), 0);
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            left.Controls.Add(BuildQueueCard(), 0, 0);
            left.Controls.Add(BuildTracksCard(), 0, 1);
            body.Controls.Add(left, 0, 0);
            body.Controls.Add(BuildSettingsCard(), 1, 0);

            logCard = new Card();
            logCard.Dock = DockStyle.Fill;
            logCard.Margin = new Padding(S(14), 0, S(14), S(12));
            logCard.Padding = new Padding(S(12), S(10), S(4), S(6));
            logCard.Visible = false;
            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.WordWrap = false;
            txtLog.ScrollBars = ScrollBars.Both;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.Dock = DockStyle.Fill;
            txtLog.Font = new Font("Consolas", 8.5f);
            logCard.Controls.Add(txtLog);
            root.Controls.Add(logCard, 0, LogRow);

            root.Controls.Add(BuildFooter(), 0, 3);
            AcceptButton = null;
            FitFolderColumn();
        }

        private Control BuildHeader()
        {
            Bar header = new Bar();
            header.BorderBottom = true;
            header.Dock = DockStyle.Fill;
            header.Margin = new Padding(0);
            header.Padding = new Padding(S(16), 0, S(12), 0);

            TableLayoutPanel g = Grid(3, 1);
            g.Dock = DockStyle.Fill;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(46)));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            header.Controls.Add(g);

            PictureBox logo = new PictureBox();
            logo.Size = new Size(S(34), S(34));
            logo.SizeMode = PictureBoxSizeMode.Zoom;
            logo.Anchor = AnchorStyles.Left;
            logo.Margin = new Padding(0);
            try { if (Icon != null) logo.Image = new Icon(Icon, S(48), S(48)).ToBitmap(); } catch { }
            g.Controls.Add(logo, 0, 0);

            TableLayoutPanel titles = Grid(1, 2);
            titles.AutoSize = true;
            titles.Anchor = AnchorStyles.Left;
            Label title = new Label();
            title.Text = "cVa Encoder for Plex";
            title.AutoSize = true;
            title.Font = new Font(UiFontSemibold, 12f);
            title.Margin = new Padding(0);
            Label sub = new Label();
            sub.Text = "Version " + Program.VersionText() + "  ·  HEVC 10-bit  ·  NVIDIA, else Intel Quick Sync";
            sub.AutoSize = true;
            sub.Tag = "muted";
            sub.Margin = new Padding(S(1), S(1), 0, 0);
            titles.Controls.Add(title, 0, 0);
            titles.Controls.Add(sub, 0, 1);
            g.Controls.Add(titles, 1, 0);

            FlowLayoutPanel icons = new FlowLayoutPanel();
            icons.AutoSize = true;
            icons.WrapContents = false;
            icons.Anchor = AnchorStyles.Right;
            icons.Margin = new Padding(0);
            btnOpen = IconBtn(Glyph.Folder, "Open the output folder");
            btnLogs = IconBtn(Glyph.Document, "Open the log folder");
            btnTheme = IconBtn(Glyph.Moon, "Switch between dark and light");
            btnOpen.Click += delegate { OpenOutput(); };
            btnLogs.Click += delegate { OpenLogs(); };
            btnTheme.Click += delegate { chkDark.Checked = !chkDark.Checked; };
            icons.Controls.Add(btnOpen);
            icons.Controls.Add(btnLogs);
            icons.Controls.Add(btnTheme);
            g.Controls.Add(icons, 2, 0);

            // the theme is still kept in a check box (not shown) so the settings code stays the same
            chkDark = new CheckBox();
            chkDark.Checked = true;
            chkDark.CheckedChanged += delegate { if (loadingSettings) return; ApplyTheme(chkDark.Checked); SaveSettings(); };
            return header;
        }

        private Control BuildQueueCard()
        {
            Card card = new Card();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0, 0, 0, S(12));

            TableLayoutPanel g = Grid(1, 2);
            g.Dock = DockStyle.Fill;
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            card.Controls.Add(g);

            TableLayoutPanel top = Grid(4, 1);
            top.Dock = DockStyle.Fill;
            top.AutoSize = true;
            top.Margin = new Padding(0, 0, 0, S(8));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(CardTitle("Queue"), 0, 0);
            lblTotal = new Label();
            lblTotal.AutoSize = true;
            lblTotal.Tag = "muted";
            lblTotal.Anchor = AnchorStyles.Left;
            lblTotal.Margin = new Padding(S(6), S(1), 0, 0);
            top.Controls.Add(lblTotal, 1, 0);

            FlowLayoutPanel tools = new FlowLayoutPanel();
            tools.AutoSize = true;
            tools.WrapContents = false;
            tools.Anchor = AnchorStyles.Right;
            tools.Margin = new Padding(0);
            btnAdd = Btn("Add files", Glyph.Add, BtnKind.Secondary);
            btnAddFolder = Btn("Add folder", Glyph.NewFolder, BtnKind.Secondary);
            btnRemove = IconBtn(Glyph.Delete, "Remove the selected files from the list (Delete)");
            btnClear = Btn("Clear", null, BtnKind.Ghost);
            tips.SetToolTip(btnClear, "Empty the list");
            btnAdd.Click += delegate { AddFilesDialog(); };
            btnAddFolder.Click += delegate { AddFolderDialog(); };
            btnRemove.Click += delegate { RemoveSelected(); };
            btnClear.Click += delegate { ClearList(); };
            tools.Controls.Add(btnAdd);
            tools.Controls.Add(btnAddFolder);
            tools.Controls.Add(btnRemove);
            tools.Controls.Add(btnClear);
            top.Controls.Add(tools, 3, 0);
            g.Controls.Add(top, 0, 0);

            lv = new FlatListView();
            lv.Dock = DockStyle.Fill;
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.HideSelection = false;
            lv.MultiSelect = true;
            lv.AllowDrop = true;
            lv.Margin = new Padding(0);
            lv.Columns.Add("Name", S(230));
            lv.Columns.Add("Size", S(72), HorizontalAlignment.Right);
            lv.Columns.Add("Quality", S(112));
            lv.Columns.Add("Audio", S(70));
            lv.Columns.Add("Subs", S(62));
            lv.Columns.Add("Status", S(200));
            lv.Columns.Add("Folder", S(80));
            SetupList(lv, 36);
            lv.SelectedIndexChanged += delegate { ShowTracks(); SyncQualityToSelection(); };
            lv.DragEnter += OnDragEnter;
            lv.DragDrop += OnDragDrop;
            lv.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete) RemoveSelected();   // files in the running encode are kept
            };
            lv.Resize += delegate { FitFolderColumn(); PlaceEmptyLabel(); };
            g.Controls.Add(lv, 0, 1);

            // shown over the empty list
            lblEmpty = new Label();
            lblEmpty.Text = "Drop movies or folders here\r\nor use Add files";
            lblEmpty.TextAlign = ContentAlignment.MiddleCenter;
            lblEmpty.Tag = "muted";
            lblEmpty.AllowDrop = true;
            lblEmpty.DragEnter += OnDragEnter;
            lblEmpty.DragDrop += OnDragDrop;
            lblEmpty.Click += delegate { AddFilesDialog(); };
            lblEmpty.Cursor = Cursors.Hand;
            lv.Controls.Add(lblEmpty);
            return card;
        }

        private Control BuildTracksCard()
        {
            Card card = new Card();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0);

            TableLayoutPanel g = Grid(2, 4);
            g.Dock = DockStyle.Fill;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(g);

            FlowLayoutPanel head = new FlowLayoutPanel();
            head.AutoSize = true;
            head.WrapContents = false;
            head.Margin = new Padding(0);
            head.Controls.Add(CardTitle("Tracks"));
            lblTracksFile = new Label();
            lblTracksFile.AutoSize = true;
            lblTracksFile.Tag = "muted";
            lblTracksFile.Margin = new Padding(S(6), S(1), 0, 0);
            head.Controls.Add(lblTracksFile);
            g.Controls.Add(head, 0, 0);
            g.SetColumnSpan(head, 2);

            lblTracks = new Label();
            lblTracks.AutoSize = false;
            lblTracks.AutoEllipsis = true;
            lblTracks.Dock = DockStyle.Fill;
            lblTracks.Height = S(22);
            lblTracks.Tag = "muted";
            lblTracks.Margin = new Padding(0, S(2), 0, S(6));
            g.Controls.Add(lblTracks, 0, 1);
            g.SetColumnSpan(lblTracks, 2);

            lvAudio = new FlatListView();
            lvAudio.CheckBoxes = true;
            lvAudio.Columns.Add("#", S(52));
            lvAudio.Columns.Add("Format", S(64));
            lvAudio.Columns.Add("Ch.", S(48));
            lvAudio.Columns.Add("Lang", S(56));
            lvAudio.Columns.Add("Output", S(88));
            lvAudio.Columns.Add("Title", S(80));
            SetupList(lvAudio, 30);
            lvAudio.ItemCheck += OnTrackCheck;
            lvAudio.ItemChecked += OnAudioChecked;
            lvAudio.SelectedIndexChanged += delegate { UpdateConvertButton(); };
            lvAudio.Resize += delegate { FitLastColumn(lvAudio); };
            lblAudio = SectionLabel("Audio tracks");
            g.Controls.Add(Stack(lblAudio, lvAudio, new Padding(0, 0, S(8), 0)), 0, 2);

            lvSubs = new FlatListView();
            lvSubs.CheckBoxes = true;
            lvSubs.Columns.Add("#", S(52));
            lvSubs.Columns.Add("Format", S(64));
            lvSubs.Columns.Add("Lang", S(56));
            lvSubs.Columns.Add("Flags", S(90));
            lvSubs.Columns.Add("Title", S(80));
            SetupList(lvSubs, 30);
            lvSubs.ItemCheck += OnTrackCheck;
            lvSubs.ItemChecked += OnSubChecked;
            lvSubs.Resize += delegate { FitLastColumn(lvSubs); };
            lblSubs = SectionLabel("Subtitle tracks");
            g.Controls.Add(Stack(lblSubs, lvSubs, new Padding(S(8), 0, 0, 0)), 1, 2);

            btnConvert = Btn("Convert highlighted audio to E-AC-3 5.1 / copy", Glyph.Switch, BtnKind.Ghost);
            btnConvert.Margin = new Padding(0, S(6), 0, 0);
            btnConvert.Enabled = false;
            btnConvert.Click += delegate { ToggleConvert(); };
            g.Controls.Add(btnConvert, 0, 3);
            g.SetColumnSpan(btnConvert, 2);
            ShowTracks();
            return card;
        }

        private Control BuildSettingsCard()
        {
            Card card = new Card();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0);
            card.AutoScroll = true;

            TableLayoutPanel g = Grid(1, 0);
            g.Dock = DockStyle.Top;
            g.AutoSize = true;
            g.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            card.Controls.Add(g);

            g.Controls.Add(SectionLabel("Save to", true));
            FieldBox field = new FieldBox();
            field.Dock = DockStyle.Fill;
            field.Height = S(38);
            field.Margin = new Padding(0);
            field.Padding = new Padding(S(10), S(4), S(4), S(4));
            TableLayoutPanel fg = Grid(2, 1);
            fg.Dock = DockStyle.Fill;
            fg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            fg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fg.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            txtOut = new TextBox();
            txtOut.BorderStyle = BorderStyle.None;
            txtOut.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtOut.Margin = new Padding(0, 0, S(4), 0);
            btnBrowse = Btn("Change", null, BtnKind.Ghost);
            btnBrowse.Height = S(28);
            btnBrowse.Margin = new Padding(0);
            btnBrowse.Anchor = AnchorStyles.Right;
            btnBrowse.Click += delegate { BrowseOutput(); };
            tips.SetToolTip(btnBrowse, "Choose the folder for the encoded files");
            fg.Controls.Add(txtOut, 0, 0);
            fg.Controls.Add(btnBrowse, 1, 0);
            field.Controls.Add(fg);
            g.Controls.Add(field);

            lblQualityHint = SectionLabel("Quality  ·  all files");
            g.Controls.Add(lblQualityHint);
            cmbQuality = new ChoiceList();
            cmbQuality.SetItems(new string[] { "Low", "Medium", "High", "Very high", "Extreme", "Average bitrate" },
                new string[] { "2–3 Mbps", "3–5 Mbps", "5–8 Mbps", "8–10 Mbps", "10–15 Mbps", "your kbps" });
            cmbQuality.SelectedIndex = 2;
            cmbQuality.Dock = DockStyle.Fill;
            cmbQuality.Margin = new Padding(0);
            cmbQuality.SelectedIndexChanged += delegate { kbpsBox.Visible = cmbQuality.SelectedIndex == AvgBitrate; OnQualityChosen(); };
            tips.SetToolTip(cmbQuality, "Presets aim at a video bitrate range at constant quality; Average bitrate encodes to the kbps you type. " +
                "Sets the selected files, or every file when none is selected.");
            g.Controls.Add(cmbQuality);

            // average bitrate in kbps, shown when "Average bitrate" is chosen
            kbpsBox = new FieldBox();
            kbpsBox.Dock = DockStyle.Fill;
            kbpsBox.Height = S(38);
            kbpsBox.Margin = new Padding(0, S(6), 0, 0);
            kbpsBox.Padding = new Padding(S(10), S(4), S(10), S(4));
            TableLayoutPanel kg = Grid(2, 1);
            kg.Dock = DockStyle.Fill;
            kg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            kg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            kg.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            txtKbps = new TextBox();
            txtKbps.BorderStyle = BorderStyle.None;
            txtKbps.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtKbps.Margin = new Padding(0);
            txtKbps.MaxLength = 5;
            txtKbps.Text = bitrateKbps.ToString();
            txtKbps.KeyPress += delegate(object s, KeyPressEventArgs e) { if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar)) e.Handled = true; };
            txtKbps.TextChanged += delegate { OnKbpsTyped(); };
            txtKbps.Leave += delegate { txtKbps.Text = bitrateKbps.ToString(); };
            tips.SetToolTip(txtKbps, "Average video bitrate in kbps (500-80000). 9000 = 9 Mbps. Audio comes on top.");
            Label unit = new Label();
            unit.Text = "kbps video";
            unit.Tag = "muted";
            unit.AutoSize = true;
            unit.Anchor = AnchorStyles.Right;
            unit.Margin = new Padding(S(6), 0, 0, 0);
            kg.Controls.Add(txtKbps, 0, 0);
            kg.Controls.Add(unit, 1, 0);
            kbpsBox.Controls.Add(kg);
            kbpsBox.Visible = false;
            g.Controls.Add(kbpsBox);

            g.Controls.Add(SectionLabel("Resolution"));
            cmbResolution = new ChoiceList();
            cmbResolution.Segmented = true;
            cmbResolution.SetItems(new string[] { "1080p", "720p" }, null);
            cmbResolution.SelectedIndex = 0;
            cmbResolution.Dock = DockStyle.Fill;
            cmbResolution.Margin = new Padding(0);
            tips.SetToolTip(cmbResolution, "Larger pictures are scaled down to fit; smaller ones are never scaled up.");
            g.Controls.Add(cmbResolution);

            g.Controls.Add(SectionLabel("Remove from the encoded files"));
            chkTags = Toggle("Tags");
            chkChapters = Toggle("Chapters");
            chkCover = Toggle("Cover art and attachments");
            chkNames = Toggle("Track names");
            g.Controls.Add(chkTags);
            g.Controls.Add(chkChapters);
            g.Controls.Add(chkCover);
            g.Controls.Add(chkNames);

            Panel line = new Panel();
            line.Tag = "divider";
            line.Height = Math.Max(1, S(1));
            line.Dock = DockStyle.Fill;
            line.Margin = new Padding(0, S(12), 0, S(6));
            g.Controls.Add(line);

            chkDelete = Toggle("Delete the source files");
            chkDelete.Checked = false;
            chkDelete.Danger = true;
            g.Controls.Add(chkDelete);
            Label delHint = new Label();
            delHint.Text = "Permanent (no Recycle Bin), only after the encode is verified. Off again after each run.";
            delHint.Tag = "faint";
            delHint.AutoSize = true;
            delHint.MaximumSize = new Size(S(250), 0);
            delHint.Margin = new Padding(0, 0, 0, S(4));
            g.Controls.Add(delHint);
            return card;
        }

        private Control BuildFooter()
        {
            Bar footer = new Bar();
            footer.BorderTop = true;
            footer.Dock = DockStyle.Fill;
            footer.Margin = new Padding(0);
            footer.Padding = new Padding(S(18), S(12), S(16), S(8));

            TableLayoutPanel g = Grid(2, 1);
            g.Dock = DockStyle.Fill;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            footer.Controls.Add(g);

            TableLayoutPanel info = Grid(3, 4);
            info.Dock = DockStyle.Fill;
            info.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            info.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            info.RowStyles.Add(new RowStyle(SizeType.Absolute, S(22)));
            info.RowStyles.Add(new RowStyle(SizeType.Absolute, S(20)));
            info.RowStyles.Add(new RowStyle(SizeType.Absolute, S(26)));
            info.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            g.Controls.Add(info, 0, 0);

            lblNow = new Label();
            lblNow.AutoSize = true;
            lblNow.AutoEllipsis = true;
            lblNow.MaximumSize = new Size(S(440), 0);
            lblNow.Anchor = AnchorStyles.Left;
            lblNow.Font = new Font(UiFontSemibold, 9.5f);
            lblNow.Text = "Ready";
            lblNow.Margin = new Padding(0, 0, S(8), 0);
            info.Controls.Add(lblNow, 0, 0);
            lblStep = new Label();
            lblStep.AutoSize = false;
            lblStep.AutoEllipsis = true;
            lblStep.Dock = DockStyle.Fill;
            lblStep.TextAlign = ContentAlignment.MiddleLeft;
            lblStep.Tag = "muted";
            lblStep.Text = "Not running";
            lblStep.Margin = new Padding(0);
            info.Controls.Add(lblStep, 1, 0);
            lblPct = new Label();
            lblPct.AutoSize = true;
            lblPct.Anchor = AnchorStyles.Right;
            lblPct.Font = new Font(UiFontSemibold, 9.5f);
            lblPct.Margin = new Padding(S(8), 0, 0, 0);
            info.Controls.Add(lblPct, 2, 0);

            pbFile = new SlimProgress();
            pbFile.Dock = DockStyle.Fill;
            pbFile.Margin = new Padding(0, S(7), 0, S(7));
            pbFile.Maximum = 1000;
            info.Controls.Add(pbFile, 0, 1);
            info.SetColumnSpan(pbFile, 3);

            lblDetail = new Label();
            lblDetail.AutoSize = false;
            lblDetail.AutoEllipsis = true;
            lblDetail.Dock = DockStyle.Fill;
            lblDetail.TextAlign = ContentAlignment.MiddleLeft;
            lblDetail.Tag = "muted";
            lblDetail.Margin = new Padding(0);
            info.Controls.Add(lblDetail, 0, 2);
            info.SetColumnSpan(lblDetail, 2);
            btnLog = Btn("Show log", Glyph.ChevronUp, BtnKind.Ghost);
            btnLog.Height = S(26);
            btnLog.Anchor = AnchorStyles.Right;
            btnLog.Margin = new Padding(0);
            btnLog.Click += delegate { ShowLog(!logCard.Visible); };
            info.Controls.Add(btnLog, 2, 2);

            lblStatus = new Label();
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.AutoSize = false;
            lblStatus.AutoEllipsis = true;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Margin = new Padding(0, S(2), 0, 0);
            info.Controls.Add(lblStatus, 0, 3);
            info.SetColumnSpan(lblStatus, 3);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.AutoSize = true;
            buttons.WrapContents = false;
            buttons.Anchor = AnchorStyles.Right;
            buttons.Margin = new Padding(S(20), 0, 0, 0);
            btnCancel = Btn("Cancel", Glyph.Stop, BtnKind.Secondary);
            btnCancel.Size = new Size(Math.Max(btnCancel.Width, S(104)), S(40));
            btnCancel.Enabled = false;
            btnStart = Btn("Start", Glyph.Play, BtnKind.Primary);
            btnStart.Size = new Size(Math.Max(btnStart.Width, S(128)), S(40));
            btnStart.Font = new Font(UiFontSemibold, 9.5f);
            btnStart.Margin = new Padding(0);
            btnStart.Click += delegate { if (IsRunning()) AddToQueue(); else StartEncoding(); };
            btnCancel.Click += delegate { CancelEncoding(); };
            buttons.Controls.Add(btnCancel);
            buttons.Controls.Add(btnStart);
            g.Controls.Add(buttons, 1, 0);
            return footer;
        }

        private bool tracksEditable;

        // while encoding (or before the tracks are read) the tick boxes cannot be changed
        private void OnTrackCheck(object sender, ItemCheckEventArgs e)
        {
            if (!showing && !tracksEditable) e.NewValue = e.CurrentValue;
        }

        private void ShowLog(bool show)
        {
            if (logCard == null || logCard.Visible == show) return;
            root.SuspendLayout();
            logCard.Visible = show;
            root.RowStyles[LogRow].Height = show ? S(190) : 0;
            root.ResumeLayout(true);
            btnLog.Text = show ? "Hide log" : "Show log";
            btnLog.Glyph = show ? Glyph.ChevronDown : Glyph.ChevronUp;
            btnLog.Invalidate();
            if (show) { txtLog.SelectionStart = txtLog.TextLength; txtLog.ScrollToCaret(); }
        }

        // the "Drop movies here" text sits over the list while it is empty
        private void PlaceEmptyLabel()
        {
            if (lblEmpty == null || lv == null) return;
            int top = S(30);
            lblEmpty.Bounds = new Rectangle(0, top, lv.ClientSize.Width, Math.Max(0, lv.ClientSize.Height - top));
            lblEmpty.Visible = lv.Items.Count == 0;
        }

        // ---- small builders
        private static TableLayoutPanel Grid(int cols, int rows)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.ColumnCount = cols;
            t.RowCount = rows;
            t.Margin = new Padding(0);
            t.Padding = new Padding(0);
            if (cols == 1) t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            return t;
        }

        private Label CardTitle(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Font = new Font(UiFontSemibold, 10.5f);
            l.Margin = new Padding(0);
            l.Anchor = AnchorStyles.Left;
            return l;
        }

        private Label SectionLabel(string text) { return SectionLabel(text, false); }

        private Label SectionLabel(string text, bool first)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Tag = "muted";
            l.Font = new Font(UiFontSemibold, 8.5f);
            l.Margin = new Padding(0, first ? 0 : S(12), 0, S(5));
            return l;
        }

        // a section label with a list under it, filling its cell
        private Control Stack(Label head, ListView list, Padding margin)
        {
            TableLayoutPanel t = Grid(1, 2);
            t.Dock = DockStyle.Fill;
            t.Margin = margin;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            head.Margin = new Padding(0, 0, 0, S(4));
            list.Dock = DockStyle.Fill;
            list.Margin = new Padding(0);
            t.Controls.Add(head, 0, 0);
            t.Controls.Add(list, 0, 1);
            return t;
        }

        private FlatBtn Btn(string text, string glyph, BtnKind kind)
        {
            FlatBtn b = new FlatBtn();
            b.Kind = kind;
            b.Glyph = glyph;
            b.Text = text;
            b.Font = Font;
            b.Height = S(32);
            b.Width = b.PreferredWidth();
            b.Margin = new Padding(S(6), 0, 0, 0);
            return b;
        }

        private FlatBtn IconBtn(string glyph, string tip)
        {
            FlatBtn b = new FlatBtn();
            b.Kind = BtnKind.Icon;
            b.Glyph = glyph;
            b.Size = new Size(S(34), S(34));
            b.Margin = new Padding(S(4), 0, 0, 0);
            tips.SetToolTip(b, tip);
            return b;
        }

        private ToggleSwitch Toggle(string text)
        {
            ToggleSwitch t = new ToggleSwitch();
            t.Text = text;
            t.Checked = true;
            t.Dock = DockStyle.Fill;
            t.Margin = new Padding(0);
            return t;
        }

        // Owner-drawn list: taller rows, flat header, rounded tick boxes and coloured labels (drawn in DrawCell).
        private void SetupList(ListView l, int rowHeight)
        {
            l.View = View.Details;
            l.FullRowSelect = true;
            l.HideSelection = false;
            l.BorderStyle = BorderStyle.None;
            l.OwnerDraw = true;
            ImageList rows = new ImageList();
            rows.ImageSize = new Size(1, S(rowHeight));
            l.SmallImageList = rows;
            l.DrawColumnHeader += DrawHeader;
            l.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { e.DrawDefault = false; };
            l.DrawSubItem += DrawCell;
            try
            {
                typeof(Control).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(l, true, null);
            }
            catch { }
        }

        private void FitFolderColumn()
        {
            if (lv == null || lv.Columns.Count <= ColFolder) return;
            int w = lv.ClientSize.Width;
            for (int i = 0; i < ColFolder; i++) w -= lv.Columns[i].Width;
            lv.Columns[ColFolder].Width = Math.Max(S(60), w - SystemInformation.VerticalScrollBarWidth);
        }

        private void FitLastColumn(ListView l)
        {
            if (l == null || l.Columns.Count == 0) return;
            int w = l.ClientSize.Width;
            for (int i = 0; i < l.Columns.Count - 1; i++) w -= l.Columns[i].Width;
            l.Columns[l.Columns.Count - 1].Width = Math.Max(S(50), w - 1);
        }

        // ------------------------------------------------------------------ file list
        private static bool IsVideo(string path)
        {
            string ext = Path.GetExtension(path);
            foreach (string v in VideoExtensions)
                if (string.Equals(ext, v, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string FormatSize(long bytes)
        {
            double gb = bytes / 1073741824.0;
            if (gb >= 1.0) return gb.ToString("0.00") + " GB";
            return (bytes / 1048576.0).ToString("0.0") + " MB";
        }

        private int AddPaths(IEnumerable<string> paths)
        {
            int added = 0;
            firstNewItem = null;
            foreach (string raw in paths)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                try
                {
                    if (Directory.Exists(raw))
                    {
                        string[] inside = Directory.GetFiles(raw);
                        Array.Sort(inside, StringComparer.OrdinalIgnoreCase);
                        foreach (string f in inside)
                            if (IsVideo(f) && AddOne(f)) added++;
                    }
                    else if (File.Exists(raw))
                    {
                        if (AddOne(raw)) added++;
                    }
                }
                catch (Exception ex)
                {
                    SetStatus("Could not add " + raw + ": " + ex.Message, true);
                }
            }
            UpdateTotals();
            if (firstNewItem != null)
            {
                // show the tracks of the first new file straight away
                lv.SelectedItems.Clear();
                firstNewItem.Selected = true;
                firstNewItem.EnsureVisible();
            }
            UpdateQueueButton();
            return added;
        }

        private bool AddOne(string path)
        {
            string full = Path.GetFullPath(path);
            if (known.ContainsKey(full)) return false;
            FileInfo fi = new FileInfo(full);
            ListViewItem item = new ListViewItem(fi.Name);
            item.SubItems.Add(FormatSize(fi.Length));
            item.SubItems.Add(QualityText(defaultQuality, bitrateKbps));
            item.SubItems.Add("reading...");
            item.SubItems.Add("reading...");
            item.SubItems.Add("");
            item.SubItems.Add(fi.DirectoryName);
            fileQuality[full] = defaultQuality;
            fileKbps[full] = bitrateKbps;
            item.UseItemStyleForSubItems = false;   // lets the Status cell have its own colour
            item.Tag = full;
            lv.Items.Add(item);
            known[full] = true;
            lastInputDir = fi.DirectoryName;
            FileTracks ft = new FileTracks();
            ft.Item = item;
            tracks[full] = ft;
            if (firstNewItem == null) firstNewItem = item;
            if (File.Exists(ScriptPath())) QueueProbe(full);
            else { ft.State = 2; ft.Error = ScriptName + " not found"; RefreshRow(ft); }
            if (IsRunning())
            {
                SetRowStatus(full, StPending, "New · not queued");
                SetStatus("Added during the run: choose the tracks and quality of the new file(s), then press Add to queue.", false);
            }
            return true;
        }

        private void AddFilesDialog()
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "Choose the video files to encode";
                dlg.Multiselect = true;
                dlg.CheckFileExists = true;
                dlg.Filter = "Video files|*.mkv;*.mp4;*.mov;*.m4v;*.avi;*.ts;*.m2ts;*.wmv;*.webm|All files|*.*";
                if (lastInputDir.Length > 0 && Directory.Exists(lastInputDir)) dlg.InitialDirectory = lastInputDir;
                if (dlg.ShowDialog(this) == DialogResult.OK) AddPaths(dlg.FileNames);
            }
        }

        private void AddFolderDialog()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Add every video file in this folder (subfolders are not included).";
                dlg.ShowNewFolderButton = false;
                if (lastInputDir.Length > 0 && Directory.Exists(lastInputDir)) dlg.SelectedPath = lastInputDir;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    int n = AddPaths(new string[] { dlg.SelectedPath });
                    if (n == 0) SetStatus("No new video files were found in that folder.", false);
                }
            }
        }

        private void RemoveSelected()
        {
            int locked = 0;
            for (int i = lv.SelectedItems.Count - 1; i >= 0; i--)
            {
                ListViewItem it = lv.SelectedItems[i];
                if (IsLocked((string)it.Tag)) { locked++; continue; }   // part of the running encode
                known.Remove((string)it.Tag);
                tracks.Remove((string)it.Tag);
                fileState.Remove((string)it.Tag);
                fileQuality.Remove((string)it.Tag);
                fileKbps.Remove((string)it.Tag);
                lv.Items.Remove(it);
            }
            UpdateTotals();
            UpdateQueueButton();
            if (locked > 0) SetStatus(locked + " file(s) are part of the running encode and stay in the list (Cancel stops it).", false);
        }

        private void ClearList()
        {
            lv.Items.Clear();
            known.Clear();
            tracks.Clear();
            fileState.Clear();
            fileQuality.Clear();
            fileKbps.Clear();
            UpdateTotals();
            ShowTracks();
            SyncQualityToSelection();
        }

        private void UpdateTotals()
        {
            long total = 0;
            foreach (ListViewItem it in lv.Items)
            {
                try { if (File.Exists((string)it.Tag)) total += new FileInfo((string)it.Tag).Length; } catch { }
            }
            if (lv.Items.Count == 0) lblTotal.Text = "";
            else lblTotal.Text = "·  " + lv.Items.Count + (lv.Items.Count == 1 ? " file" : " files") + "  ·  " + FormatSize(total);
            PlaceEmptyLabel();
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            // also allowed during a run: new files wait and start in a follow-up run
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            else e.Effect = DragDropEffects.None;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            string[] dropped = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (dropped != null) AddPaths(dropped);
        }

        // ------------------------------------------------------------------ output folder
        private void BrowseOutput()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Choose the folder where the encoded files will be saved.";
                dlg.ShowNewFolderButton = true;
                string cur = txtOut.Text.Trim();
                if (cur.Length > 0 && Directory.Exists(cur)) dlg.SelectedPath = cur;
                if (dlg.ShowDialog(this) == DialogResult.OK) txtOut.Text = dlg.SelectedPath;
            }
        }

        private void OpenOutput()
        {
            string dir = txtOut.Text.Trim();
            if (dir.Length == 0 || !Directory.Exists(dir))
            {
                MessageBox.Show(this, "The output folder does not exist yet.", "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { Process.Start("explorer.exe", Quote(dir)); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        // ------------------------------------------------------------------ running the encoder
        private bool IsRunning()
        {
            return running != null;
        }

        // A file the running script already has: its tracks, quality and place in the list can't change any more.
        private bool IsLocked(string path)
        {
            return IsRunning() && path != null && runFiles.Contains(path);
        }

        private bool IsWaiting(string path)
        {
            int st;
            return fileState.TryGetValue(path, out st) && st == StWaiting;
        }

        private bool IsPending(string path)
        {
            int st;
            return fileState.TryGetValue(path, out st) && st == StPending;
        }

        // During a run the Start button is "Add to queue": it is on while a file added during the run isn't queued yet.
        private void UpdateQueueButton()
        {
            if (!IsRunning()) return;
            bool any = false;
            foreach (ListViewItem it in lv.Items) if (IsPending((string)it.Tag)) { any = true; break; }
            btnStart.Enabled = any;
        }

        // Puts the new files (the selected ones, or all new ones when none is selected) in the queue for the next run.
        // The same checks as Start: tracks read, an audio track ticked, the file still there, nothing overwritten.
        private void AddToQueue()
        {
            if (!IsRunning()) return;
            List<ListViewItem> pick = new List<ListViewItem>();
            foreach (ListViewItem it in lv.SelectedItems) if (IsPending((string)it.Tag)) pick.Add(it);
            if (pick.Count == 0) foreach (ListViewItem it in lv.Items) if (IsPending((string)it.Tag)) pick.Add(it);
            if (pick.Count == 0)
            {
                SetStatus("Add files first (Add files, Add folder or drag them in), then press Add to queue.", false);
                return;
            }
            string outDir = txtOut.Text.Trim().Trim(new char[] { '"' });
            int reading = 0, clash = 0, existing = 0;
            List<string> noAudio = new List<string>();
            foreach (ListViewItem it in pick)
            {
                string src = (string)it.Tag;
                if (!File.Exists(src))
                {
                    MessageBox.Show(this, "This file no longer exists:\n\n" + src + "\n\nRemove it from the list.",
                        "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                FileTracks ft;
                tracks.TryGetValue(src, out ft);
                if (ft != null && ft.State == 0) reading++;
                else if (ft != null && ft.State == 1 && ft.Audio.Count > 0 && CountKept(ft, true) == 0) noAudio.Add(it.Text);
                string target = Path.Combine(outDir, Path.GetFileNameWithoutExtension(src) + ".mkv");
                if (string.Equals(target, src, StringComparison.OrdinalIgnoreCase)) clash++;
                else if (File.Exists(target)) existing++;
            }
            if (reading > 0)
            {
                MessageBox.Show(this, "The audio and subtitle tracks of " + reading + " file(s) are still being read. Wait a moment, check your track choices, and press Add to queue again.",
                    "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (noAudio.Count > 0)
            {
                string names = string.Join("\n", noAudio.GetRange(0, Math.Min(8, noAudio.Count)).ToArray());
                if (noAudio.Count > 8) names += "\n...";
                MessageBox.Show(this, "No audio track is ticked for:\n\n" + names + "\n\nSelect each file and tick the audio track(s) to keep, then press Add to queue.",
                    "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (clash > 0 || existing > 0)
            {
                DialogResult r = MessageBox.Show(this,
                    (clash + existing) + " file(s) already have a file with the same name in the output folder. " +
                    "Those files will be skipped (nothing is overwritten).\n\nAdd to the queue anyway?",
                    "cVa Encoder for Plex", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return;
            }
            if (!IsRunning()) return;   // the run ended while a message was open: Start encodes them
            foreach (ListViewItem it in pick) SetRowStatus((string)it.Tag, StWaiting, "Queued · next run");
            UpdateQueueButton();
            ShowTracks();
            int left = 0;
            foreach (ListViewItem it in lv.Items) if (IsPending((string)it.Tag)) left++;
            SetStatus(pick.Count + " file(s) added to the queue. They start when the current run ends, with the same output folder and options." +
                (left > 0 ? " " + left + " new file(s) are not queued yet." : ""), false);
        }

        // Back to a plain row: a file added during a run that was never queued; Start encodes it later.
        private void ClearRowStatus(string path)
        {
            fileState.Remove(path);
            ListViewItem it = RowOf(path);
            if (it == null) return;
            it.SubItems[ColStatus].Text = "";
            it.SubItems[ColStatus].ForeColor = T.Text;
        }

        private static string ScriptPath()
        {
            return Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), ScriptName);
        }

        // Same folder Encode-Media.ps1 writes to.
        private static string LogFolder()
        {
            return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EncodeMedia"), "Logs");
        }

        // Quotes one command-line argument using the rules the Windows C runtime (and so PowerShell) uses to split it.
        private static string Quote(string s)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in s)
            {
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                    sb.Append(c);
                }
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private void StartEncoding()
        {
            if (IsRunning()) return;

            if (lv.Items.Count == 0)
            {
                MessageBox.Show(this, "Add at least one video file first.", "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string script = ScriptPath();
            if (!File.Exists(script))
            {
                MessageBox.Show(this, ScriptName + " was not found next to EncodeMedia.exe:\n\n" + script +
                    "\n\nPut both files in the same folder.", "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            int reading = CountProbing();
            if (reading > 0)
            {
                MessageBox.Show(this, "The audio and subtitle tracks of " + reading + " file(s) are still being read. Wait a moment, check your track choices, and press Start again.",
                    "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // every file needs at least one audio track ticked (nothing is ticked by default)
            List<string> noAudio = new List<string>();
            foreach (ListViewItem it in lv.Items)
            {
                FileTracks ftc;
                if (IsDone((string)it.Tag)) continue;
                if (tracks.TryGetValue((string)it.Tag, out ftc) && ftc.State == 1 && ftc.Audio.Count > 0 && CountKept(ftc, true) == 0) noAudio.Add(it.Text);
            }
            if (noAudio.Count > 0)
            {
                string names = string.Join("\n", noAudio.GetRange(0, Math.Min(8, noAudio.Count)).ToArray());
                if (noAudio.Count > 8) names += "\n...";
                MessageBox.Show(this, "No audio track is ticked for:\n\n" + names + "\n\nSelect each file and tick the audio track(s) to keep (nothing is ticked by default).",
                    "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string outDir = txtOut.Text.Trim().Trim(new char[] { '"' });
            if (outDir.Length == 0)
            {
                MessageBox.Show(this, "Choose the folder where the encoded files should be saved.", "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
                btnBrowse.Focus();
                return;
            }
            try { outDir = Path.GetFullPath(outDir); }
            catch
            {
                MessageBox.Show(this, "The output folder path is not valid.", "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Directory.Exists(outDir))
            {
                DialogResult mk = MessageBox.Show(this, "The output folder does not exist:\n\n" + outDir + "\n\nCreate it?",
                    "cVa Encoder for Plex", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (mk != DialogResult.Yes) return;
                try { Directory.CreateDirectory(outDir); }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not create the folder:\n\n" + ex.Message, "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
            txtOut.Text = outDir;

            // collect the files and check where the results would land
            List<string> paths = new List<string>();
            List<string> queued = new List<string>();
            int clash = 0, existing = 0;
            foreach (ListViewItem it in lv.Items)
            {
                string src = (string)it.Tag;
                if (IsDone(src)) continue;   // already encoded in this session
                queued.Add(src);
                if (!File.Exists(src))
                {
                    MessageBox.Show(this, "This file no longer exists:\n\n" + src + "\n\nRemove it from the list and try again.",
                        "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                string target = Path.Combine(outDir, Path.GetFileNameWithoutExtension(src) + ".mkv");
                if (string.Equals(target, src, StringComparison.OrdinalIgnoreCase)) clash++;
                else if (File.Exists(target)) existing++;
                FileTracks ft;
                string aSpec = "", sSpec = "";
                string cSpec = "";
                if (tracks.TryGetValue(src, out ft) && ft.State == 1) { aSpec = AudioSpec(ft); sSpec = SubSpec(ft); cSpec = ConvertSpec(ft); }
                // path <TAB> audio <TAB> subtitles <TAB> audio to convert <TAB> quality preset
                paths.Add(src + "\t" + aSpec + "\t" + sSpec + "\t" + cSpec + "\t" + QualitySpecOf(src));
            }
            if (queued.Count == 0)
            {
                MessageBox.Show(this, "Every file in the list has already been encoded. Add more files, or remove the finished ones.",
                    "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (clash > 0)
            {
                DialogResult r = MessageBox.Show(this,
                    clash + " file(s) are already .mkv files in the output folder, so the result would have the same name as the source. " +
                    "Those files will be skipped (nothing is overwritten).\n\nTip: choose a different output folder.\n\nContinue?",
                    "cVa Encoder for Plex", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) return;
            }
            if (existing > 0)
            {
                DialogResult r = MessageBox.Show(this,
                    existing + " file(s) already have an encoded version with the same name in the output folder. " +
                    "Those files will be skipped (nothing is overwritten).\n\nContinue?",
                    "cVa Encoder for Plex", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return;
            }
            if (chkDelete.Checked)
            {
                DialogResult r = MessageBox.Show(this,
                    "Each source file will be deleted PERMANENTLY (not moved to the Recycle Bin) once its encode has been verified.\n\n" +
                    "Are you sure?", "Delete source files", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes) return;
            }

            LaunchRun(queued, paths, outDir, false);
        }

        // Writes the file list and starts Encode-Media.ps1 hidden. followUp = a run started by itself for files added
        // during the previous run: the log and the counts carry on, and Start's questions are not asked again.
        private bool LaunchRun(List<string> queued, List<string> paths, string outDir, bool followUp)
        {
            string script = ScriptPath();
            // hand the list over in a text file (one path per line, UTF-8)
            try
            {
                tempList = Path.Combine(Path.GetTempPath(), "EncodeMedia_" + Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllLines(tempList, paths.ToArray(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not write the file list:\n\n" + ex.Message, "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            StringBuilder args = new StringBuilder();
            args.Append("-NoProfile -ExecutionPolicy Bypass -File ").Append(Quote(script));
            args.Append(" -FileList ").Append(Quote(tempList));
            args.Append(" -OutputFolder ").Append(Quote(outDir));
            args.Append(" -Quality ").Append(QualitySpec(defaultQuality, bitrateKbps));
            args.Append(" -Resolution ").Append(ResolutionKeys[Math.Max(0, cmbResolution.SelectedIndex)]);
            if (!chkDelete.Checked) args.Append(" -KeepSource");
            if (!chkTags.Checked) args.Append(" -KeepTags");
            if (!chkChapters.Checked) args.Append(" -KeepChapters");
            if (!chkCover.Checked) args.Append(" -KeepCover");
            if (!chkNames.Checked) args.Append(" -KeepTrackNames");
            args.Append(" -GuiMode");

            // PowerShell runs hidden; its output is read line by line and shown in this window
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = "powershell.exe";
            psi.Arguments = args.ToString();
            psi.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            SaveSettings();
            if (followUp) ContinueProgress(queued); else ResetProgress(queued);
            runFiles.Clear();
            foreach (string q in queued) runFiles.Add(q);
            try
            {
                Process p = new Process();
                p.StartInfo = psi;
                p.EnableRaisingEvents = true;
                p.OutputDataReceived += OnEncoderOutput;
                p.ErrorDataReceived += OnEncoderOutput;
                p.Exited += OnEncoderExited;
                running = p;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                running = null;
                DeleteTempList();
                MessageBox.Show(this, "Could not start PowerShell:\n\n" + ex.Message, "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            SetBusy(true);
            SetStatus((followUp ? "Next run: encoding " : "Encoding ") + queued.Count + " file(s). You can add more files and press Add to queue; closing the window stops the encode.", false);
            return true;
        }

        // ------------------------------------------------------------------ progress from Encode-Media.ps1
        private bool IsDone(string path)
        {
            int st;
            return fileState.TryGetValue(path, out st) && st == StDone;
        }

        private ListViewItem RowOf(string path)
        {
            foreach (ListViewItem it in lv.Items)
                if (string.Equals((string)it.Tag, path, StringComparison.OrdinalIgnoreCase)) return it;
            return null;
        }

        private void SetRowStatus(string path, int st, string text)
        {
            fileState[path] = st;
            ListViewItem it = RowOf(path);
            if (it == null) return;
            ListViewItem.ListViewSubItem cell = it.SubItems[ColStatus];
            cell.Text = text;
            cell.ForeColor = StatusColor(st);
        }

        private void ResetProgress(List<string> queued)
        {
            cancelling = false;
            currentPath = null;
            currentJobDir = null;
            lastError = null;
            runTotal = queued.Count;
            cntOk = cntSkip = cntFail = 0;
            foreach (string p in queued) SetRowStatus(p, StQueued, "Queued");
            txtLog.Clear();
            lblNow.Text = "Starting...";
            lblStep.Text = "Checking the encoder";
            lblDetail.Text = "";
            lblPct.Text = "";
            pbFile.Style = ProgressBarStyle.Marquee;
        }

        // A follow-up run: the log and the counts of the earlier run(s) are kept.
        private void ContinueProgress(List<string> queued)
        {
            cancelling = false;
            currentPath = null;
            currentJobDir = null;
            lastError = null;
            runTotal = queued.Count;
            foreach (string p in queued) SetRowStatus(p, StQueued, "Queued");
            AppendLog("");
            AppendLog("===== Next run: " + queued.Count + " file(s) queued during the previous run =====");
            lblNow.Text = "Starting the next run...";
            lblStep.Text = "Checking the encoder";
            lblDetail.Text = "";
            lblPct.Text = "";
            pbFile.Style = ProgressBarStyle.Marquee;
        }

        // Starts a run for the files queued (Add to queue) during the one that just ended, with the same output folder
        // and options. Files added but not queued stay in the list for later.
        private bool StartFollowUp()
        {
            List<string> queued = new List<string>();
            List<string> paths = new List<string>();
            foreach (ListViewItem it in lv.Items)
            {
                string src = (string)it.Tag;
                if (!IsWaiting(src)) continue;
                if (!File.Exists(src)) { cntFail++; SetRowStatus(src, StFailed, "Failed: the file no longer exists"); continue; }
                FileTracks ft;
                tracks.TryGetValue(src, out ft);
                // changed after it was queued (audio unticked): back to "not queued" until it is checked again
                if (ft != null && ft.State == 1 && ft.Audio.Count > 0 && CountKept(ft, true) == 0) { SetRowStatus(src, StPending, "New · not queued"); continue; }
                string aSpec = "", sSpec = "", cSpec = "";
                if (ft != null && ft.State == 1) { aSpec = AudioSpec(ft); sSpec = SubSpec(ft); cSpec = ConvertSpec(ft); }
                queued.Add(src);
                paths.Add(src + "\t" + aSpec + "\t" + sSpec + "\t" + cSpec + "\t" + QualitySpecOf(src));
            }
            if (queued.Count == 0) return false;
            string outDir = txtOut.Text.Trim().Trim(new char[] { '"' });
            try { Directory.CreateDirectory(outDir); } catch { return false; }
            return LaunchRun(queued, paths, outDir, true);
        }

        private void OnEncoderOutput(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null || !IsHandleCreated || IsDisposed) return;
            string line = e.Data;
            try { BeginInvoke(new MethodInvoker(delegate { HandleLine(line); })); } catch { }
        }

        private static double ParsePct(string s)
        {
            double v;
            if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
            return -1;
        }

        private void HandleLine(string line)
        {
            if (!line.StartsWith("@@")) { AppendLog(line); return; }
            string body = line.Substring(2);
            string kind = body.Split('|')[0];
            if (kind == "RUN")
            {
                string[] f = body.Split(new char[] { '|' }, 2);
                int.TryParse(f.Length > 1 ? f[1] : "", out runTotal);
            }
            else if (kind == "FILE")
            {
                string[] f = body.Split(new char[] { '|' }, 5);
                if (f.Length < 5) return;
                currentPath = f[3];
                currentJobDir = f[4];
                lblNow.Text = "Encoding " + f[1] + " of " + f[2] + "  ·  " + Path.GetFileNameWithoutExtension(currentPath);
                lblDetail.Text = "";
                SetRowStatus(currentPath, StRunning, "Starting...");
            }
            else if (kind == "STEP")
            {
                string[] f = body.Split(new char[] { '|' }, 2);
                lblStep.Text = f.Length > 1 ? f[1] : "";
                pbFile.Style = ProgressBarStyle.Marquee;
                lblPct.Text = "";
                lblDetail.Text = "";
                if (currentPath != null) SetRowStatus(currentPath, StRunning, lblStep.Text);
            }
            else if (kind == "PROGRESS")
            {
                string[] f = body.Split(new char[] { '|' }, 3);
                double pct = f.Length > 1 ? ParsePct(f[1]) : -1;
                string detail = f.Length > 2 ? f[2] : "";
                if (pct < 0) { pbFile.Style = ProgressBarStyle.Marquee; lblPct.Text = ""; }
                else
                {
                    if (pbFile.Style != ProgressBarStyle.Continuous) pbFile.Style = ProgressBarStyle.Continuous;
                    pbFile.Value = Math.Max(0, Math.Min(1000, (int)Math.Round(pct * 10)));
                    lblPct.Text = pct.ToString("0.0") + "%";
                    if (currentPath != null) SetRowStatus(currentPath, StRunning, lblStep.Text + "  " + pct.ToString("0") + "%");
                    Text = pct.ToString("0") + "% - cVa Encoder for Plex " + Program.VersionText();
                }
                lblDetail.Text = detail;
            }
            else if (kind == "RESULT")
            {
                string[] f = body.Split(new char[] { '|' }, 4);
                if (f.Length < 4) return;
                string summary = f[3];
                if (f[1] == "ok") { cntOk++; SetRowStatus(f[2], StDone, "Done: " + summary); }
                else if (f[1] == "skipped") { cntSkip++; SetRowStatus(f[2], StSkipped, "Skipped: " + summary); }
                else { cntFail++; SetRowStatus(f[2], StFailed, "Failed: " + summary.Replace("failed during: ", "")); }
                AppendLog(">>> " + Path.GetFileName(f[2]) + ": " + f[1].ToUpperInvariant() + "  " + summary);
            }
            else if (kind == "ERROR")
            {
                string[] f = body.Split(new char[] { '|' }, 2);
                lastError = f.Length > 1 ? f[1] : "unknown error";
                AppendLog("ERROR: " + lastError);
            }
        }

        private void AppendLog(string text)
        {
            if (text == null) return;
            if (txtLog.TextLength > 300000) txtLog.Text = txtLog.Text.Substring(txtLog.TextLength - 150000);
            txtLog.AppendText(text + Environment.NewLine);
        }

        // ------------------------------------------------------------------ cancel
        private void CancelEncoding()
        {
            if (!IsRunning() || cancelling) return;
            DialogResult r = MessageBox.Show(this, "Stop encoding now?\n\nThe file being encoded is not finished and its temporary files are removed " +
                "(a Dolby Vision file whose video is already encoded keeps it, so the next run continues from there). Source files are not touched.",
                "cVa Encoder for Plex", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes || !IsRunning()) return;
            StopProcessTree();
        }

        // Ends PowerShell and the ffmpeg / mkvmerge / dovi_tool it started.
        private void StopProcessTree()
        {
            if (running == null) return;
            cancelling = true;
            lblStep.Text = "Stopping...";
            btnCancel.Enabled = false;
            int pid = -1;
            try { pid = running.Id; } catch { }
            if (pid <= 0) return;
            try
            {
                ProcessStartInfo k = new ProcessStartInfo("taskkill.exe", "/PID " + pid + " /T /F");
                k.CreateNoWindow = true;
                k.UseShellExecute = false;
                using (Process kp = Process.Start(k)) { kp.WaitForExit(15000); }
            }
            catch { try { running.Kill(); } catch { } }
        }

        // After a cancel: remove the unfinished file's temp folder (unless it holds a finished Dolby Vision stream),
        // then the EncodeMedia-Temp folder itself if nothing else is in it.
        private void CleanUpAfterCancel()
        {
            if (string.IsNullOrEmpty(currentJobDir)) return;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (Directory.Exists(currentJobDir) && !File.Exists(Path.Combine(currentJobDir, "final.hevc")))
                        Directory.Delete(currentJobDir, true);
                    string temp = Path.GetDirectoryName(currentJobDir);
                    if (Directory.Exists(temp))
                    {
                        bool empty = true;
                        foreach (string e in Directory.GetFileSystemEntries(temp))
                            if (!string.Equals(Path.GetFileName(e), ".plexignore", StringComparison.OrdinalIgnoreCase)) { empty = false; break; }
                        if (empty) Directory.Delete(temp, true);
                    }
                    return;
                }
                catch { Thread.Sleep(300); }   // the killed processes may still hold the files for a moment
            }
        }

        private void OnEncoderExited(object sender, EventArgs e)
        {
            Process p = (Process)sender;
            try { p.WaitForExit(); } catch { }   // lets the last output lines arrive first
            int code = -1;
            try { code = p.ExitCode; } catch { }
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke(new MethodInvoker(delegate { OnFinished(code); })); } catch { }
        }

        private void OnFinished(int code)
        {
            if (running != null) { try { running.Dispose(); } catch { } }
            running = null;
            DeleteTempList();
            bool wasCancelled = cancelling;
            if (wasCancelled) CleanUpAfterCancel();

            // anything still queued or running did not finish
            List<string> keys = new List<string>(fileState.Keys);
            foreach (string k in keys)
            {
                int st = fileState[k];
                if (st == StQueued || st == StRunning)
                    SetRowStatus(k, wasCancelled ? StCancelled : StFailed, wasCancelled ? "Cancelled" : "Not finished");
            }

            // files added during the run: carry on with them, unless the run was cancelled or hit a fatal error
            if (!wasCancelled && lastError == null && StartFollowUp()) return;
            int notStarted = 0;
            keys = new List<string>(fileState.Keys);
            foreach (string k in keys)
            {
                if (fileState[k] != StWaiting) continue;
                notStarted++;
                SetRowStatus(k, StCancelled, wasCancelled ? "Not started" : "Not started: tick an audio track, then Start");
            }
            // added during the run but never queued: plain rows again, for a later Start
            int notQueued = 0;
            keys = new List<string>(fileState.Keys);
            foreach (string k in keys)
            {
                if (fileState[k] != StPending) continue;
                notQueued++;
                ClearRowStatus(k);
            }
            runFiles.Clear();
            SetBusy(false);
            UpdateTotals();
            Text = "cVa Encoder for Plex " + Program.VersionText();
            pbFile.Style = ProgressBarStyle.Continuous;
            lblDetail.Text = "";

            string counts = "Encoded " + cntOk + ", skipped " + cntSkip + ", failed " + cntFail + ".";
            if (notStarted > 0 && !wasCancelled) counts += "\n" + notStarted + " queued file(s) were not started (no audio track ticked). Check them and press Start.";
            if (notQueued > 0) counts += "\n" + notQueued + " file(s) added during the run were not added to the queue. They are still in the list: press Start to encode them.";
            if (wasCancelled)
            {
                pbFile.Value = 0;
                lblPct.Text = "";
                lblNow.Text = "Cancelled";
                lblStep.Text = counts;
                SetStatus("Encoding was cancelled. " + counts, false);
            }
            else if (code == 0 && cntFail == 0)   // counts cover follow-up runs too
            {
                pbFile.Value = 1000;
                lblPct.Text = "100%";
                lblNow.Text = "Finished";
                lblStep.Text = counts;
                SetStatus("Finished. " + counts + " Logs: " + LogFolder(), false);
                MessageBox.Show(this, "Encoding finished.\n\n" + counts, "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                lblNow.Text = "Finished with problems";
                lblStep.Text = counts;
                ShowLog(true);
                string why = lastError != null ? lastError : "At least one file failed.";
                SetStatus(why, true);
                MessageBox.Show(this, why + "\n\n" + counts + "\n\nThe details are in the log shown above and in the log files (log button at the top).",
                    "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Activate();
        }

        private void OpenLogs()
        {
            string dir = LogFolder();
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", Quote(dir));
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void DeleteTempList()
        {
            try { if (tempList != null && File.Exists(tempList)) File.Delete(tempList); } catch { }
            tempList = null;
        }

        private void SetBusy(bool busy)
        {
            // adding, removing waiting files, tracks and quality stay available during a run (for the next run);
            // the output folder and the options apply to the whole session, so they are locked
            btnClear.Enabled = !busy;
            btnBrowse.Enabled = !busy;
            // during a run Start becomes "Add to queue" for files added meanwhile
            btnStart.Text = busy ? "Add to queue" : "Start";
            btnStart.Glyph = busy ? Glyph.Add : Glyph.Play;
            btnStart.Width = Math.Max(btnStart.PreferredWidth(), S(128));
            tips.SetToolTip(btnStart, busy ? "Queue the new files (the selected ones, or all new ones) for the next run" : "");
            btnStart.Enabled = !busy;
            if (busy) UpdateQueueButton();
            btnStart.Invalidate();
            btnCancel.Enabled = busy;
            txtOut.Enabled = !busy;
            cmbResolution.Enabled = !busy;
            chkDelete.Enabled = !busy;
            chkTags.Enabled = !busy;
            chkChapters.Enabled = !busy;
            chkCover.Enabled = !busy;
            chkNames.Enabled = !busy;
            ShowTracks();
            if (!busy) chkDelete.Checked = false; // never carried over to the next run
        }

        private void SetStatus(string text, bool error)
        {
            lblStatus.Text = text;
            lblStatus.Tag = error ? "error" : null;
            lblStatus.ForeColor = error ? T.Bad : T.Muted;
            tips.SetToolTip(lblStatus, text);
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (IsRunning())
            {
                DialogResult r = MessageBox.Show(this,
                    "Encoding is still running. Closing cVa Encoder for Plex stops it, and the file being encoded is not finished.\n\nStop encoding and close?",
                    "cVa Encoder for Plex", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
                running.Exited -= OnEncoderExited;
                StopProcessTree();
                CleanUpAfterCancel();
            }
            SaveSettings();
        }

        // ------------------------------------------------------------------ audio / subtitle track choice
        private sealed class AudioTrack
        {
            public int Number;
            public string Codec = "";
            public int Channels;
            public string Language = "";
            public string Title = "";
            public bool IsDefault;
            public bool Keep;
            public bool Convert;
        }

        private sealed class SubTrack
        {
            public int Number;
            public string Codec = "";
            public string Language = "";
            public string Title = "";
            public bool IsDefault;
            public bool IsForced;
            public bool Keep;
        }

        // The tracks of one file in the list. State: 0 = being read, 1 = ready, 2 = could not be read (all tracks are kept).
        private sealed class FileTracks
        {
            public int State;
            public string Error = "";
            public ListViewItem Item;
            public List<AudioTrack> Audio = new List<AudioTrack>();
            public List<SubTrack> Subs = new List<SubTrack>();
        }

        private static string ChannelText(int ch)
        {
            if (ch == 8) return "7.1";
            if (ch == 6) return "5.1";
            if (ch == 2) return "stereo";
            if (ch == 1) return "mono";
            return ch + " ch";
        }

        private static string LangOf(string lang)
        {
            return (lang == null || lang.Length == 0) ? "und" : lang.ToLowerInvariant();
        }

        // E-AC-3 is only worth writing when the track is not already E-AC-3 with 6 channels or fewer.
        private static bool CanConvert(AudioTrack t)
        {
            return !(string.Equals(t.Codec, "eac3", StringComparison.OrdinalIgnoreCase) && t.Channels <= 6);
        }

        private static string OutputText(AudioTrack t)
        {
            if (!t.Convert || !CanConvert(t)) return "copy";
            if (t.Channels > 6) return "E-AC-3 5.1";
            if (t.Channels == 6) return "E-AC-3 5.1";
            return "E-AC-3 " + ChannelText(t.Channels);
        }

        // Source numbers of the kept audio tracks that are converted ("" = none).
        private static string ConvertSpec(FileTracks ft)
        {
            if (ft == null || ft.State != 1) return "";
            List<string> nums = new List<string>();
            foreach (AudioTrack t in ft.Audio) if (t.Keep && t.Convert && CanConvert(t)) nums.Add(t.Number.ToString());
            return string.Join(",", nums.ToArray());
        }

        // Spec handed to Encode-Media.ps1. Audio: "" = all, otherwise track numbers.
        private static string AudioSpec(FileTracks ft)
        {
            if (ft == null || ft.State != 1 || ft.Audio.Count == 0) return "";
            List<string> nums = new List<string>();
            foreach (AudioTrack t in ft.Audio) if (t.Keep) nums.Add(t.Number.ToString());
            if (nums.Count == 0 || nums.Count == ft.Audio.Count) return "";
            return string.Join(",", nums.ToArray());
        }

        // Subtitles: "" = all, "none" = no subtitles, otherwise track numbers.
        private static string SubSpec(FileTracks ft)
        {
            if (ft == null || ft.State != 1 || ft.Subs.Count == 0) return "";
            List<string> nums = new List<string>();
            foreach (SubTrack t in ft.Subs) if (t.Keep) nums.Add(t.Number.ToString());
            if (nums.Count == ft.Subs.Count) return "";
            if (nums.Count == 0) return "none";
            return string.Join(",", nums.ToArray());
        }

        private static int CountKept(FileTracks ft, bool audio)
        {
            int n = 0;
            if (audio) { foreach (AudioTrack t in ft.Audio) if (t.Keep) n++; }
            else { foreach (SubTrack t in ft.Subs) if (t.Keep) n++; }
            return n;
        }

        // Updates the "Audio" and "Subtitles" columns of the file list.
        private void RefreshRow(FileTracks ft)
        {
            if (ft == null || ft.Item == null) return;
            if (ft.State == 0) { ft.Item.SubItems[ColAudio].Text = "reading..."; ft.Item.SubItems[ColSubs].Text = "reading..."; }
            else if (ft.State == 2) { ft.Item.SubItems[ColAudio].Text = "all"; ft.Item.SubItems[ColSubs].Text = "all"; }
            else
            {
                int conv = 0;
                foreach (AudioTrack t in ft.Audio) if (t.Keep && t.Convert && CanConvert(t)) conv++;
                ft.Item.SubItems[ColAudio].Text = CountKept(ft, true) + " of " + ft.Audio.Count + (conv > 0 ? ", " + conv + " E-AC-3" : "");
                ft.Item.SubItems[ColSubs].Text = ft.Subs.Count == 0 ? "none" : CountKept(ft, false) + " of " + ft.Subs.Count;
            }
        }

        private FileTracks SelectedTracks()
        {
            if (lv.SelectedItems.Count != 1) return null;
            FileTracks ft;
            if (tracks.TryGetValue((string)lv.SelectedItems[0].Tag, out ft)) return ft;
            return null;
        }

        // Fills the two track lists for the selected file.
        private void ShowTracks()
        {
            showing = true;
            lvAudio.Items.Clear();
            lvSubs.Items.Clear();
            FileTracks ft = SelectedTracks();
            bool ready = false;
            lblTracksFile.Text = lv.SelectedItems.Count == 1 ? "·  " + Path.GetFileNameWithoutExtension(lv.SelectedItems[0].Text) : "";
            if (lv.SelectedItems.Count == 0)
                lblTracks.Text = "Select a file in the queue to choose which audio and subtitle tracks to keep.";
            else if (lv.SelectedItems.Count > 1)
                lblTracks.Text = "Select a single file to see and change its tracks.";
            else if (ft == null || ft.State == 0)
                lblTracks.Text = "Reading the tracks…";
            else if (ft.State == 2)
                lblTracks.Text = "Couldn't read the tracks (" + ft.Error + "). All of them will be kept.";
            else
            {
                ready = true;
                lblTracks.Text = "Tick the tracks to keep. Unticked tracks are left out of the encode.";
                foreach (AudioTrack t in ft.Audio)
                {
                    string title = t.Title;
                    if (t.IsDefault) title = (title.Length > 0 ? title + "  " : "") + "(default)";
                    ListViewItem it = new ListViewItem(t.Number.ToString());
                    it.SubItems.Add(t.Codec);
                    it.SubItems.Add(ChannelText(t.Channels));
                    it.SubItems.Add(LangOf(t.Language));
                    it.SubItems.Add(OutputText(t));
                    it.SubItems.Add(title);
                    it.Tag = t;
                    it.Checked = t.Keep;
                    lvAudio.Items.Add(it);
                }
                foreach (SubTrack t in ft.Subs)
                {
                    string flags = "";
                    if (t.IsForced) flags = "forced";
                    if (t.IsDefault) flags = (flags.Length > 0 ? flags + ", " : "") + "default";
                    ListViewItem it = new ListViewItem(t.Number.ToString());
                    it.SubItems.Add(t.Codec);
                    it.SubItems.Add(LangOf(t.Language));
                    it.SubItems.Add(flags);
                    it.SubItems.Add(t.Title);
                    it.Tag = t;
                    it.Checked = t.Keep;
                    lvSubs.Items.Add(it);
                }
                if (ft.Audio.Count == 0) lblAudio.Text = "Audio tracks (this file has none)";
                if (ft.Subs.Count == 0) lblSubs.Text = "Subtitle tracks (this file has none)";
            }
            if (ready)
            {
                if (ft.Audio.Count > 0) lblAudio.Text = "Audio tracks";
                if (ft.Subs.Count > 0) lblSubs.Text = "Subtitle tracks";
            }
            else { lblAudio.Text = "Audio tracks"; lblSubs.Text = "Subtitle tracks"; }
            showing = false;
            UpdateTrackControls(ready);
        }

        private void UpdateTrackControls(bool ready)
        {
            // during a run only the files that are waiting for the next run can be changed
            string sel = lv.SelectedItems.Count == 1 ? (string)lv.SelectedItems[0].Tag : null;
            bool on = ready && !IsLocked(sel);
            if (ready && !on) lblTracks.Text = "This file is in the running encode, so its tracks can't be changed now.";
            // the lists stay enabled (a disabled list turns grey); ticks are refused in OnTrackCheck instead
            tracksEditable = on;
            lvAudio.Invalidate();
            lvSubs.Invalidate();
            UpdateConvertButton();
        }

        private void UpdateConvertButton()
        {
            btnConvert.Enabled = tracksEditable && lvAudio.SelectedItems.Count > 0;
        }

        // Switches the highlighted audio tracks between copy and E-AC-3 (max 5.1; stereo stays stereo, 7.1 is downmixed to 5.1).
        private void ToggleConvert()
        {
            FileTracks ft = SelectedTracks();
            if (ft == null || lvAudio.SelectedItems.Count == 0) return;
            bool allOn = true;
            bool any = false;
            foreach (ListViewItem it in lvAudio.SelectedItems)
            {
                AudioTrack t = it.Tag as AudioTrack;
                if (t == null || !CanConvert(t)) continue;
                any = true;
                if (!t.Convert) allOn = false;
            }
            if (!any) { SetStatus("That track is already E-AC-3 (5.1 or less), so it is copied as it is.", false); return; }
            foreach (ListViewItem it in lvAudio.SelectedItems)
            {
                AudioTrack t = it.Tag as AudioTrack;
                if (t == null || !CanConvert(t)) continue;
                t.Convert = !allOn;
                it.SubItems[4].Text = OutputText(t);
            }
            RefreshRow(ft);
        }

        private void OnAudioChecked(object sender, ItemCheckedEventArgs e)
        {
            if (showing) return;
            FileTracks ft = SelectedTracks();
            AudioTrack t = e.Item.Tag as AudioTrack;
            if (ft == null || t == null) return;
            t.Keep = e.Item.Checked;
            RefreshRow(ft);
        }

        private void OnSubChecked(object sender, ItemCheckedEventArgs e)
        {
            if (showing) return;
            FileTracks ft = SelectedTracks();
            SubTrack t = e.Item.Tag as SubTrack;
            if (ft == null || t == null) return;
            t.Keep = e.Item.Checked;
            RefreshRow(ft);
        }

        // ---- quality per file
        // The Quality dropdown sets the quality of the selected files; with nothing selected it sets every file in the
        // list. Either way the choice also becomes the quality for files added later.
        private int QualityOf(string path)
        {
            int q;
            return fileQuality.TryGetValue(path, out q) ? q : defaultQuality;
        }

        private int KbpsOf(string path)
        {
            int k;
            return fileKbps.TryGetValue(path, out k) ? k : bitrateKbps;
        }

        // Text in the queue's Quality column, and the value passed to the script (preset name, or "9000k").
        private string QualityText(int q, int kbps) { return q == AvgBitrate ? "Avg " + kbps + " kbps" : QualityShort[q]; }
        private string QualitySpec(int q, int kbps) { return q == AvgBitrate ? kbps + "k" : QualityKeys[q]; }
        private string QualitySpecOf(string path) { return QualitySpec(QualityOf(path), KbpsOf(path)); }

        private void SetFileQuality(ListViewItem it, int q)
        {
            string path = (string)it.Tag;
            fileQuality[path] = q;
            if (q == AvgBitrate) fileKbps[path] = bitrateKbps;
            it.SubItems[ColQuality].Text = QualityText(q, KbpsOf(path));
        }

        private void OnQualityChosen()
        {
            if (syncingQuality || loadingSettings) return;
            int q = Math.Max(0, cmbQuality.SelectedIndex);
            defaultQuality = q;
            string name = QualityText(q, bitrateKbps);
            int n = 0;
            // files in the running encode keep the quality they started with
            if (lv.SelectedItems.Count > 0)
            {
                foreach (ListViewItem it in lv.SelectedItems) { if (IsLocked((string)it.Tag)) continue; SetFileQuality(it, q); n++; }
                SetStatus("Quality " + name + " set for " + n + " selected file(s)" + (IsRunning() ? " (files being encoded keep theirs)." : "."), false);
            }
            else
            {
                foreach (ListViewItem it in lv.Items) { if (IsLocked((string)it.Tag)) continue; SetFileQuality(it, q); n++; }
                if (n > 0) SetStatus("Quality " + name + " set for " + (IsRunning() ? n + " file(s) not in the running encode." : "all " + n + " file(s)."), false);
            }
            SaveSettings();
        }

        // Typing in the kbps box: applies to the same files as the quality list (selected, or all).
        private void OnKbpsTyped()
        {
            if (syncingQuality || loadingSettings) return;
            int k;
            if (!int.TryParse(txtKbps.Text.Trim(), out k) || k < 500 || k > 80000) return;
            bitrateKbps = k;
            if (cmbQuality.SelectedIndex == AvgBitrate) OnQualityChosen();
            else SaveSettings();
        }

        // Shows the quality of the selected file(s) in the dropdown without changing anything.
        private void SyncQualityToSelection()
        {
            lblQualityHint.Text = "Quality  ·  " + (lv.SelectedItems.Count > 0 ? lv.SelectedItems.Count + " selected" : "all files");
            if (lv.SelectedItems.Count == 0) return;
            syncingQuality = true;
            try
            {
                string path = (string)lv.SelectedItems[0].Tag;
                cmbQuality.SelectedIndex = QualityOf(path);
                if (QualityOf(path) == AvgBitrate) { bitrateKbps = KbpsOf(path); txtKbps.Text = bitrateKbps.ToString(); }
            }
            finally { syncingQuality = false; }
        }

        // ---- reading the tracks of the files in the background (one file at a time)
        private void QueueProbe(string path)
        {
            lock (probeQueue)
            {
                probeQueue.Enqueue(path);
                if (probeWorkerRunning) return;
                probeWorkerRunning = true;
            }
            Thread t = new Thread(ProbeLoop);
            t.IsBackground = true;
            t.Start();
        }

        private void ProbeLoop()
        {
            while (true)
            {
                string path;
                lock (probeQueue)
                {
                    if (probeQueue.Count == 0) { probeWorkerRunning = false; return; }
                    path = probeQueue.Dequeue();
                }
                string error = null;
                List<AudioTrack> audio = new List<AudioTrack>();
                List<SubTrack> subs = new List<SubTrack>();
                try { ProbeTracks(path, out error, audio, subs); }
                catch (Exception ex) { error = ex.Message; }
                string p = path;
                string err = error;
                try { BeginInvoke(new MethodInvoker(delegate { ApplyProbe(p, audio, subs, err); })); }
                catch { }
            }
        }

        private void ApplyProbe(string path, List<AudioTrack> audio, List<SubTrack> subs, string error)
        {
            FileTracks ft;
            if (!tracks.TryGetValue(path, out ft)) return; // removed from the list meanwhile
            if (error != null)
            {
                ft.State = 2;
                ft.Error = error;
            }
            else
            {
                ft.State = 1;
                ft.Audio = audio;
                ft.Subs = subs;
            }
            RefreshRow(ft);
            if (lv.SelectedItems.Count == 1 && ft.Item == lv.SelectedItems[0]) ShowTracks();
            UpdateTrackControls(SelectedTracks() != null && SelectedTracks().State == 1);
            if (error != null) SetStatus("Could not read the tracks of " + Path.GetFileName(path) + ": " + error, true);
        }

        private int CountProbing()
        {
            int n = 0;
            foreach (KeyValuePair<string, FileTracks> kv in tracks) if (kv.Value.State == 0) n++;
            return n;
        }

        // Asks Encode-Media.ps1 for the audio and subtitle tracks of one file (it knows where ffprobe is).
        private void ProbeTracks(string path, out string error, List<AudioTrack> audio, List<SubTrack> subs)
        {
            error = null;
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = "powershell.exe";
            psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File " + Quote(ScriptPath()) + " -ListAudio -InputFile " + Quote(path);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            string output;
            StringBuilder err = new StringBuilder();
            using (Process p = new Process())
            {
                p.StartInfo = psi;
                p.ErrorDataReceived += delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) err.AppendLine(e.Data); };
                p.Start();
                p.BeginErrorReadLine();
                output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(60000))
                {
                    try { p.Kill(); } catch { }
                    error = "timed out";
                    return;
                }
            }
            foreach (string raw in output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] f = raw.Split(new char[] { '|' });
                if (f[0] == "ERROR") { error = f.Length > 1 ? f[1] : "unknown error"; return; }
                if (f[0] == "TRACK" && f.Length >= 7)
                {
                    AudioTrack t = new AudioTrack();
                    int.TryParse(f[1], out t.Number);
                    t.Codec = f[2];
                    int.TryParse(f[3], out t.Channels);
                    t.Language = f[4];
                    t.Title = f[5];
                    t.IsDefault = (f[6] == "1");
                    audio.Add(t);
                }
                else if (f[0] == "SUB" && f.Length >= 7)
                {
                    SubTrack t = new SubTrack();
                    int.TryParse(f[1], out t.Number);
                    t.Codec = f[2];
                    t.Language = f[3];
                    t.Title = f[4];
                    t.IsDefault = (f[5] == "1");
                    t.IsForced = (f[6] == "1");
                    subs.Add(t);
                }
            }
            if (audio.Count == 0 && subs.Count == 0)
                error = err.Length > 0 ? err.ToString().Trim() : "no audio or subtitle tracks found";
        }

        // ------------------------------------------------------------------ dark / light theme
        private const string UiFontSemibold = "Segoe UI Semibold";

        private Palette T { get { return Ui.P; } }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

        private Color StatusColor(int st)
        {
            if (st == StRunning) return T.Running;
            if (st == StDone) return T.Good;
            if (st == StFailed) return T.Bad;
            if (st == StSkipped || st == StCancelled) return T.Warn;
            if (st == StQueued) return T.Muted;
            if (st == StWaiting) return T.AccentText;
            if (st == StPending) return T.Warn;
            return T.Text;
        }

        // Colours every control for the chosen theme. WinForms has no built-in dark mode, so this is done by hand;
        // the custom controls (cards, buttons, switches, lists) read the palette when they paint.
        private void ApplyTheme(bool useDark)
        {
            dark = useDark;
            Ui.P = useDark ? Palette.Dark : Palette.Light;
            SuspendLayout();
            BackColor = T.Back;
            ForeColor = T.Text;
            StyleTree(this, T.Back);
            foreach (ListViewItem it in lv.Items)
            {
                int st;
                if (fileState.TryGetValue((string)it.Tag, out st)) it.SubItems[ColStatus].ForeColor = StatusColor(st);
            }
            if (btnTheme != null) btnTheme.Glyph = useDark ? Glyph.Sun : Glyph.Moon;
            if (lblStatus != null) lblStatus.ForeColor = (lblStatus.Tag as string) == "error" ? T.Bad : T.Muted;
            ResumeLayout(true);
            if (IsHandleCreated) ApplyNativeTheme();
            Invalidate(true);
        }

        private void StyleTree(Control parent, Color surface)
        {
            foreach (Control c in parent.Controls)
            {
                string tag = c.Tag as string;
                Color inner = surface;
                if (c is Card || c is Bar) { c.BackColor = T.Card; inner = T.Card; }
                else if (c is FieldBox) { c.BackColor = T.Field; inner = T.Field; }
                else if (tag == "divider") c.BackColor = T.Border;
                else if (c is Label)
                {
                    if (tag == "muted") c.ForeColor = T.Muted;
                    else if (tag == "faint") c.ForeColor = T.Faint;
                    else if (tag == "error") c.ForeColor = T.Bad;
                    else c.ForeColor = T.Text;
                    c.BackColor = surface;
                }
                else
                {
                    c.BackColor = surface;
                    c.ForeColor = T.Text;
                }
                c.Invalidate();
                if (c.HasChildren) StyleTree(c, inner);
            }
        }

        private void DrawCell(object sender, DrawListViewSubItemEventArgs e)
        {
            ListView l = (ListView)sender;
            Graphics g = e.Graphics;
            Palette p = T;
            Rectangle r = e.Bounds;
            if (e.ColumnIndex == 0) r = new Rectangle(e.Bounds.X, e.Bounds.Y, e.Header.Width, e.Bounds.Height);
            bool sel = e.Item.Selected;
            Color back = sel ? p.AccentSoft : l.BackColor;
            using (SolidBrush b = new SolidBrush(back)) g.FillRectangle(b, r);
            if (!sel) using (Pen line = new Pen(p.Line)) g.DrawLine(line, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);

            bool trackList = l.CheckBoxes;
            bool locked = trackList && !tracksEditable;
            bool dim = (trackList && !e.Item.Checked) || locked;
            Color fg = dim ? p.Muted : p.Text;
            int pad = Ui.S(10);
            if (e.ColumnIndex == 0 && trackList)
            {
                int box = Ui.S(16);
                Rectangle cb = new Rectangle(r.X + Ui.S(4), r.Y + (r.Height - box) / 2, box, box);
                Ui.DrawCheck(g, cb, e.Item.Checked, !locked);
                pad = Ui.S(4) + box + Ui.S(8);
            }

            string text = e.SubItem.Text;
            if (string.IsNullOrEmpty(text)) return;
            TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

            // coloured labels: quality and status in the queue, output in the audio list
            Color pill = Color.Empty;
            if (l == lv && e.ColumnIndex == ColStatus) pill = e.SubItem.ForeColor;
            else if (l == lv && e.ColumnIndex == ColQuality) pill = p.Muted;
            else if (l == lvAudio && e.ColumnIndex == 4 && !dim) pill = text.StartsWith("copy", StringComparison.OrdinalIgnoreCase) ? p.Muted : p.Running;
            if (!pill.IsEmpty)
            {
                Ui.DrawPill(g, new Rectangle(r.X + Ui.S(6), r.Y, r.Width - Ui.S(10), r.Height), text, l.Font, pill, back);
                return;
            }

            if (l == lv && e.ColumnIndex != 0) fg = p.Muted;
            if (e.Header.TextAlign == HorizontalAlignment.Right) f |= TextFormatFlags.Right;
            Rectangle tr = new Rectangle(r.X + pad, r.Y, Math.Max(0, r.Width - pad - Ui.S(8)), r.Height);
            TextRenderer.DrawText(g, text, l.Font, tr, fg, f);
        }

        private void DrawHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            ListView l = (ListView)sender;
            using (SolidBrush bg = new SolidBrush(l.BackColor)) e.Graphics.FillRectangle(bg, e.Bounds);
            using (Pen line = new Pen(T.Border)) e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            if (e.Header.TextAlign == HorizontalAlignment.Right) f |= TextFormatFlags.Right;
            int left = (l.CheckBoxes && e.ColumnIndex == 0) ? Ui.S(28) : Ui.S(10);
            Rectangle r = new Rectangle(e.Bounds.X + left, e.Bounds.Y, e.Bounds.Width - left - Ui.S(8), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, l.Font, r, T.Muted, f);
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, int flags);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetTitleBar();
        }

        // Dark title bar (Windows 10 2004+ uses attribute 20, older 1809 builds 19). The frame is redrawn so it changes at once.
        // On Windows 11 the caption colour also follows the window background (attribute 35).
        private void SetTitleBar()
        {
            try
            {
                int on = dark ? 1 : 0;
                if (DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(Handle, 19, ref on, 4);
                int caption = T.Card.R | (T.Card.G << 8) | (T.Card.B << 16);
                DwmSetWindowAttribute(Handle, 35, ref caption, 4);
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);   // NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED
            }
            catch { }
        }

        // Parts only Windows itself can colour: the title bar, scroll bars and the list headers.
        private void ApplyNativeTheme()
        {
            SetTitleBar();
            ApplyNativeTo(Controls);
        }

        private void ApplyNativeTo(Control.ControlCollection controls)
        {
            foreach (Control c in controls)
            {
                try
                {
                    // null = back to the normal Windows look
                    if (c is ListView || c is Card || (c is TextBox && ((TextBox)c).Multiline))
                    {
                        SetWindowTheme(c.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
                        if (c is ListView)
                        {
                            IntPtr header = SendMessage(c.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);   // LVM_GETHEADER
                            if (header != IntPtr.Zero) SetWindowTheme(header, dark ? "DarkMode_ItemsView" : null, null);
                        }
                        c.Invalidate();
                    }
                }
                catch { }
                if (c.HasChildren) ApplyNativeTo(c.Controls);
            }
        }

        // ------------------------------------------------------------------ settings (output folder, quality, theme, last folder)
        private static string SettingsFile()
        {
            return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EncodeMedia"), "settings.ini");
        }

        private void LoadSettings()
        {
            loadingSettings = true;
            try
            {
                string file = SettingsFile();
                if (!File.Exists(file)) return;
                foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    if (key == "OutputFolder") txtOut.Text = val;
                    else if (key == "LastInputDir") lastInputDir = val;
                    else if (key == "Theme") chkDark.Checked = !string.Equals(val, "light", StringComparison.OrdinalIgnoreCase);
                    else if (key == "RemoveTags") chkTags.Checked = (val != "0");
                    else if (key == "RemoveChapters") chkChapters.Checked = (val != "0");
                    else if (key == "RemoveCover") chkCover.Checked = (val != "0");
                    else if (key == "RemoveTrackNames") chkNames.Checked = (val != "0");
                    else if (key == "Quality")
                    {
                        // presets by name; settings from before 1.4 stored a number, which is ignored (High is used)
                        if (val == "Balanced") val = "Medium";      // renamed in 1.9
                        int idx = Array.IndexOf(QualityKeys, val);
                        if (val == "Bitrate") idx = AvgBitrate;
                        if (idx >= 0) { defaultQuality = idx; cmbQuality.SelectedIndex = idx; }
                    }
                    else if (key == "Bitrate")
                    {
                        int k;
                        if (int.TryParse(val, out k) && k >= 500 && k <= 80000) { bitrateKbps = k; txtKbps.Text = val; }
                    }
                    else if (key == "Resolution")
                    {
                        int idx = Array.IndexOf(ResolutionKeys, val);
                        if (idx >= 0) cmbResolution.SelectedIndex = idx;
                    }
                }
            }
            catch { }
            finally { loadingSettings = false; }
        }

        private void SaveSettings()
        {
            try
            {
                string file = SettingsFile();
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string[] lines = new string[]
                {
                    "OutputFolder=" + txtOut.Text.Trim(),
                    "Theme=" + (chkDark.Checked ? "dark" : "light"),
                    "Quality=" + (defaultQuality == AvgBitrate ? "Bitrate" : QualityKeys[defaultQuality]),
                    "Bitrate=" + bitrateKbps,
                    "Resolution=" + ResolutionKeys[Math.Max(0, cmbResolution.SelectedIndex)],
                    "RemoveTags=" + (chkTags.Checked ? "1" : "0"),
                    "RemoveChapters=" + (chkChapters.Checked ? "1" : "0"),
                    "RemoveCover=" + (chkCover.Checked ? "1" : "0"),
                    "RemoveTrackNames=" + (chkNames.Checked ? "1" : "0"),
                    "LastInputDir=" + lastInputDir
                };
                File.WriteAllLines(file, lines, Encoding.UTF8);
            }
            catch { }
        }
    }

    // =====================================================================================================
    //  Look: colours, drawing helpers and the custom-drawn controls (WinForms has no modern controls built in)
    // =====================================================================================================
    internal sealed class Palette
    {
        public Color Back, Card, Field, Hover, Border, Line, Text, Muted, Faint;
        public Color Accent, AccentHover, AccentSoft, AccentText, OnAccent, Track, Knob;
        public Color Running, Good, Bad, Warn;

        public static readonly Palette Dark = new Palette
        {
            // near-black slate with a violet accent, matching the logo
            Back = Color.FromArgb(9, 10, 15),
            Card = Color.FromArgb(17, 19, 27),
            Field = Color.FromArgb(25, 28, 39),
            Hover = Color.FromArgb(32, 35, 49),
            Border = Color.FromArgb(38, 42, 58),
            Line = Color.FromArgb(27, 30, 41),
            Text = Color.FromArgb(234, 236, 243),
            Muted = Color.FromArgb(150, 155, 175),
            Faint = Color.FromArgb(98, 103, 122),
            Accent = Color.FromArgb(124, 92, 246),
            AccentHover = Color.FromArgb(145, 118, 250),
            AccentSoft = Color.FromArgb(38, 32, 68),
            AccentText = Color.FromArgb(184, 166, 255),
            OnAccent = Color.White,
            Track = Color.FromArgb(46, 50, 68),
            Knob = Color.FromArgb(205, 208, 220),
            Running = Color.FromArgb(167, 139, 250),
            Good = Color.FromArgb(88, 200, 128),
            Bad = Color.FromArgb(240, 112, 112),
            Warn = Color.FromArgb(232, 184, 90)
        };

        public static readonly Palette Light = new Palette
        {
            Back = Color.FromArgb(240, 241, 245),
            Card = Color.White,
            Field = Color.FromArgb(245, 246, 249),
            Hover = Color.FromArgb(234, 236, 241),
            Border = Color.FromArgb(220, 222, 228),
            Line = Color.FromArgb(238, 239, 243),
            Text = Color.FromArgb(26, 27, 31),
            Muted = Color.FromArgb(98, 102, 112),
            Faint = Color.FromArgb(150, 154, 164),
            Accent = Color.FromArgb(37, 99, 235),
            AccentHover = Color.FromArgb(29, 78, 216),
            AccentSoft = Color.FromArgb(226, 234, 253),
            AccentText = Color.FromArgb(29, 78, 216),
            OnAccent = Color.White,
            Track = Color.FromArgb(212, 215, 222),
            Knob = Color.White,
            Running = Color.FromArgb(37, 99, 235),
            Good = Color.FromArgb(20, 135, 70),
            Bad = Color.FromArgb(200, 40, 40),
            Warn = Color.FromArgb(166, 106, 6)
        };
    }

    // Segoe Fluent Icons (Windows 11) / Segoe MDL2 Assets (Windows 10) share these code points.
    internal static class Glyph
    {
        public const string Add = "", NewFolder = "", Delete = "", Folder = "", Document = "";
        public const string Moon = "", Sun = "", Play = "", Stop = "", Switch = "";
        public const string ChevronUp = "", ChevronDown = "";
    }

    internal static class Ui
    {
        internal static Palette P = Palette.Dark;
        internal static float Scale = 1f;
        internal static int S(int v) { return (int)Math.Round(v * Scale); }

        private static string iconFamily;
        private static readonly Dictionary<float, Font> iconFonts = new Dictionary<float, Font>();

        internal static Font IconFont(float size)
        {
            if (iconFamily == null)
            {
                iconFamily = "Segoe MDL2 Assets";
                try
                {
                    using (InstalledFontCollection fc = new InstalledFontCollection())
                        foreach (FontFamily ff in fc.Families)
                            if (ff.Name == "Segoe Fluent Icons") { iconFamily = ff.Name; break; }
                }
                catch { }
            }
            Font f;
            if (!iconFonts.TryGetValue(size, out f)) { f = new Font(iconFamily, size); iconFonts[size] = f; }
            return f;
        }

        internal static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath gp = new GraphicsPath();
            int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        internal static void Fill(Graphics g, Rectangle r, int radius, Color c)
        {
            using (GraphicsPath gp = Round(r, radius)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, gp);
        }

        internal static void Stroke(Graphics g, Rectangle r, int radius, Color c, float width)
        {
            using (GraphicsPath gp = Round(r, radius)) using (Pen pen = new Pen(c, width)) g.DrawPath(pen, gp);
        }

        // colour a over b with the given share of a
        internal static Color Mix(Color a, Color b, float share)
        {
            return Color.FromArgb(
                (int)(a.R * share + b.R * (1 - share)),
                (int)(a.G * share + b.G * (1 - share)),
                (int)(a.B * share + b.B * (1 - share)));
        }

        // a rounded label with a soft tint of its colour, fitted into the cell
        internal static void DrawPill(Graphics g, Rectangle cell, string text, Font font, Color color, Color back)
        {
            TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            Size ts = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            int h = S(22);
            int w = Math.Min(ts.Width + S(20), Math.Max(0, cell.Width - S(2)));
            if (w <= S(10)) return;
            Rectangle pr = new Rectangle(cell.X, cell.Y + (cell.Height - h) / 2, w, h);
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Fill(g, pr, h / 2, Mix(color, back, P == Palette.Dark ? 0.20f : 0.12f));
            g.SmoothingMode = old;
            Rectangle tr = new Rectangle(pr.X + S(10), pr.Y, pr.Width - S(18), pr.Height);
            TextRenderer.DrawText(g, text, font, tr, color, f);
        }

        internal static void DrawCheck(Graphics g, Rectangle box, bool on, bool enabled)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (on)
            {
                Fill(g, box, S(4), enabled ? P.Accent : P.Faint);
                using (Pen pen = new Pen(P.OnAccent, Math.Max(1.6f, Scale * 1.8f)))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                    float x = box.X, y = box.Y, w = box.Width;
                    g.DrawLines(pen, new PointF[] {
                        new PointF(x + w * 0.24f, y + w * 0.52f),
                        new PointF(x + w * 0.43f, y + w * 0.70f),
                        new PointF(x + w * 0.76f, y + w * 0.32f) });
                }
            }
            else
            {
                Fill(g, box, S(4), P.Field);
                Stroke(g, box, S(4), P.Faint, Math.Max(1f, Scale));
            }
            g.SmoothingMode = old;
        }
    }

    // A rounded card: everything inside sits on the card colour.
    internal class Card : Panel
    {
        public Card()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Padding = new Padding(Ui.S(14));
        }

        protected virtual Color Fill { get { return Ui.P.Card; } }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.P.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Ui.Fill(g, r, Ui.S(10), Fill);
            Ui.Stroke(g, r, Ui.S(10), Ui.P.Border, 1f);
        }
    }

    // The rounded field around the output folder box.
    internal sealed class FieldBox : Card
    {
        public FieldBox() { Padding = new Padding(Ui.S(8)); }
        protected override Color Fill { get { return Ui.P.Field; } }
    }

    // Header and footer strips, with a hairline on one side.
    internal sealed class Bar : Panel
    {
        public bool BorderTop, BorderBottom;

        public Bar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Ui.P.Card);
            using (Pen pen = new Pen(Ui.P.Border))
            {
                if (BorderTop) e.Graphics.DrawLine(pen, 0, 0, Width, 0);
                if (BorderBottom) e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
            }
        }
    }

    // A list that paints the empty space under its rows itself: with the Explorer themes Windows draws faint
    // column lines there, which owner drawing cannot switch off.
    internal sealed class FlatListView : ListView
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F || View != View.Details || !IsHandleCreated) return;   // WM_PAINT
            try
            {
                int top;
                if (Items.Count > 0) top = GetItemRect(Items.Count - 1).Bottom;
                else
                {
                    top = 0;
                    IntPtr header = SendMessage(Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);   // LVM_GETHEADER
                    RECT hr;
                    if (header != IntPtr.Zero && GetWindowRect(header, out hr)) top = PointToClient(new Point(hr.Left, hr.Bottom)).Y;
                }
                if (top < 0 || top >= ClientSize.Height) return;
                using (Graphics g = Graphics.FromHwnd(Handle))
                using (SolidBrush b = new SolidBrush(BackColor))
                    g.FillRectangle(b, 0, top, ClientSize.Width, ClientSize.Height - top);
            }
            catch { }
        }
    }

    internal enum BtnKind { Primary, Secondary, Ghost, Icon }

    // Flat rounded button: filled accent (Primary), outlined (Secondary), text only (Ghost) or an icon (Icon).
    internal sealed class FlatBtn : Button
    {
        public BtnKind Kind = BtnKind.Secondary;
        public string Glyph;
        private bool hot, down;

        public FlatBtn()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
        }

        public int PreferredWidth()
        {
            int w = Ui.S(14) * 2;
            if (!string.IsNullOrEmpty(Glyph)) w += Ui.S(16) + (string.IsNullOrEmpty(Text) ? 0 : Ui.S(8));
            if (!string.IsNullOrEmpty(Text)) w += TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            return w;
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { hot = false; down = false; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Palette p = Ui.P;
            Graphics g = e.Graphics;
            Color surface = Parent != null ? Parent.BackColor : p.Card;
            g.Clear(surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool on = Enabled;
            Color bg = Color.Empty, fg = on ? p.Text : p.Faint, border = Color.Empty;
            if (Kind == BtnKind.Primary)
            {
                bg = !on ? p.Track : (hot || down ? p.AccentHover : p.Accent);
                fg = on ? p.OnAccent : p.Faint;
            }
            else if (Kind == BtnKind.Secondary)
            {
                bg = on && (hot || down) ? p.Hover : p.Field;
                border = p.Border;
            }
            else
            {
                if (on && (hot || down)) bg = p.Hover;
                if (Kind == BtnKind.Icon && on && !hot) fg = p.Muted;
            }
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int rad = Ui.S(7);
            if (!bg.IsEmpty) Ui.Fill(g, r, rad, bg);
            if (!border.IsEmpty) Ui.Stroke(g, r, rad, border, 1f);
            if (Focused && ShowFocusCues) Ui.Stroke(g, new Rectangle(1, 1, Width - 3, Height - 3), rad, p.Accent, Math.Max(1.5f, Ui.Scale * 1.5f));

            TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            bool hasText = !string.IsNullOrEmpty(Text);
            bool hasGlyph = !string.IsNullOrEmpty(Glyph);
            Font gf = Ui.IconFont(Kind == BtnKind.Icon ? 11.5f : 9.5f);
            int gw = hasGlyph ? TextRenderer.MeasureText(g, Glyph, gf, Size.Empty, f).Width : 0;
            int tw = hasText ? TextRenderer.MeasureText(g, Text, Font, Size.Empty, f).Width : 0;
            int gap = hasGlyph && hasText ? Ui.S(8) : 0;
            int x = (Width - (gw + gap + tw)) / 2;
            if (hasGlyph) TextRenderer.DrawText(g, Glyph, gf, new Rectangle(x, 0, gw, Height), fg, f);
            if (hasText) TextRenderer.DrawText(g, Text, Font, new Rectangle(x + gw + gap, 0, tw + Ui.S(2), Height), fg, f);
        }
    }

    // On/off switch with its label on the left. Still a CheckBox underneath, so Checked works as before.
    internal sealed class ToggleSwitch : CheckBox
    {
        public bool Danger;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = false;
            Height = Ui.S(28);
            Cursor = Cursors.Hand;
        }

        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Palette p = Ui.P;
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : p.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int sw = Ui.S(36), sh = Ui.S(20);
            Rectangle track = new Rectangle(Width - sw - Ui.S(2), (Height - sh) / 2, sw, sh);
            Color fill = Checked ? (Danger ? p.Bad : p.Accent) : p.Track;
            if (!Enabled) fill = Ui.Mix(fill, Parent != null ? Parent.BackColor : p.Card, 0.45f);
            Ui.Fill(g, track, sh / 2, fill);
            int k = sh - Ui.S(6);
            Rectangle knob = new Rectangle(Checked ? track.Right - k - Ui.S(3) : track.X + Ui.S(3), track.Y + Ui.S(3), k, k);
            using (SolidBrush b = new SolidBrush(Checked ? p.OnAccent : p.Knob)) g.FillEllipse(b, knob);
            if (Focused && ShowFocusCues) Ui.Stroke(g, Rectangle.Inflate(track, Ui.S(2), Ui.S(2)), sh / 2 + Ui.S(2), p.Accent, 1.5f);

            Color fg = !Enabled ? p.Faint : (Danger && Checked ? p.Bad : p.Text);
            Rectangle tr = new Rectangle(0, 0, track.X - Ui.S(8), Height);
            TextRenderer.DrawText(g, Text, Font, tr, fg, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }

    // A pick-one list: a column of rows with a hint on the right (quality), or a segmented strip (resolution).
    internal sealed class ChoiceList : Control
    {
        public bool Segmented;
        public event EventHandler SelectedIndexChanged;
        private string[] texts = new string[0], hints;
        private int sel = -1, hot = -1;

        public ChoiceList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        public void SetItems(string[] items, string[] itemHints)
        {
            texts = items;
            hints = itemHints;
            Height = Segmented ? Ui.S(34) : texts.Length * (Ui.S(29) + Ui.S(2));
            Invalidate();
        }

        public int SelectedIndex
        {
            get { return sel; }
            set
            {
                if (value < -1 || value >= texts.Length || value == sel) return;
                sel = value;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        private Rectangle ItemRect(int i)
        {
            if (Segmented)
            {
                int inset = Ui.S(3);
                int w = (Width - inset * 2) / Math.Max(1, texts.Length);
                return new Rectangle(inset + i * w, inset, w, Height - inset * 2 - 1);
            }
            int h = Ui.S(29);
            return new Rectangle(0, i * (h + Ui.S(2)), Width - 1, h);
        }

        private int HitTest(Point pt)
        {
            for (int i = 0; i < texts.Length; i++) if (ItemRect(i).Contains(pt)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != hot) { hot = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Enabled) { Focus(); int h = HitTest(e.Location); if (h >= 0) SelectedIndex = h; }
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Left || keyData == Keys.Right) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Left) { if (sel > 0) SelectedIndex = sel - 1; e.Handled = true; }
            else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Right) { if (sel < texts.Length - 1) SelectedIndex = sel + 1; e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Palette p = Ui.P;
            Graphics g = e.Graphics;
            Color surface = Parent != null ? Parent.BackColor : p.Card;
            g.Clear(surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int rad = Ui.S(7);
            if (Segmented)
            {
                Rectangle all = new Rectangle(0, 0, Width - 1, Height - 1);
                Ui.Fill(g, all, rad + Ui.S(2), p.Field);
                Ui.Stroke(g, all, rad + Ui.S(2), p.Border, 1f);
            }
            TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            for (int i = 0; i < texts.Length; i++)
            {
                Rectangle r = ItemRect(i);
                bool isSel = i == sel;
                Color fg = Enabled ? p.Text : p.Faint;
                Color hint = Enabled ? p.Muted : p.Faint;
                if (isSel)
                {
                    Ui.Fill(g, r, rad, Enabled ? p.AccentSoft : p.Hover);
                    if (Enabled) { fg = p.AccentText; hint = p.AccentText; }
                    if (Focused && ShowFocusCues) Ui.Stroke(g, r, rad, p.Accent, 1.5f);
                }
                else if (i == hot && Enabled) Ui.Fill(g, r, rad, p.Hover);

                Font tf = isSel ? new Font(Font, FontStyle.Bold) : Font;
                if (Segmented)
                    TextRenderer.DrawText(g, texts[i], tf, r, fg, f | TextFormatFlags.HorizontalCenter);
                else
                {
                    Rectangle tr = new Rectangle(r.X + Ui.S(12), r.Y, r.Width - Ui.S(24), r.Height);
                    TextRenderer.DrawText(g, texts[i], tf, tr, fg, f);
                    if (hints != null && i < hints.Length)
                        TextRenderer.DrawText(g, hints[i], Font, tr, hint, f | TextFormatFlags.Right);
                }
                if (isSel) tf.Dispose();
            }
        }
    }

    // Thin rounded progress bar with a moving segment while the length is unknown.
    internal sealed class SlimProgress : Control
    {
        private int value, maximum = 100, phase;
        private ProgressBarStyle style = ProgressBarStyle.Continuous;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        public SlimProgress()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = Ui.S(6);
            timer.Interval = 30;
            timer.Tick += delegate { phase = (phase + 2) % 140; Invalidate(); };
        }

        public int Maximum { get { return maximum; } set { maximum = Math.Max(1, value); Invalidate(); } }
        public int Value { get { return value; } set { this.value = Math.Max(0, Math.Min(maximum, value)); Invalidate(); } }

        public ProgressBarStyle Style
        {
            get { return style; }
            set { style = value; timer.Enabled = style == ProgressBarStyle.Marquee; Invalidate(); }
        }

        protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Palette p = Ui.P;
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : p.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int h = Math.Min(Height, Ui.S(6));
            Rectangle track = new Rectangle(0, (Height - h) / 2, Width - 1, h);
            Ui.Fill(g, track, h / 2, p.Track);
            Rectangle bar;
            if (style == ProgressBarStyle.Marquee)
            {
                int seg = Math.Max(h, track.Width * 3 / 10);
                int x = (int)((track.Width + seg) * (phase / 140.0)) - seg;
                bar = Rectangle.Intersect(track, new Rectangle(x, track.Y, seg, h));
            }
            else bar = new Rectangle(0, track.Y, (int)(track.Width * (double)value / maximum), h);
            if (bar.Width >= h) Ui.Fill(g, bar, h / 2, p.Accent);
            else if (bar.Width > 0) using (SolidBrush b = new SolidBrush(p.Accent)) g.FillEllipse(b, new Rectangle(bar.X, bar.Y, h, h));
        }
    }
}
