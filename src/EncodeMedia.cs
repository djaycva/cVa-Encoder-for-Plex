// EncodeMedia - a small Windows front end for Encode-Media.ps1.
// Pick the video files, pick the output folder, choose quality and encoder, press Encode.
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
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// The installer reads its version number from AssemblyFileVersion, so bump it here for every release.
[assembly: AssemblyTitle("cVa Encoder for Plex")]
[assembly: AssemblyDescription("HEVC batch re-encoder with Dolby Vision and HDR10+ support")]
[assembly: AssemblyProduct("cVa Encoder for Plex")]
[assembly: AssemblyCompany("cVa Encoder for Plex")]
[assembly: AssemblyCopyright("Copyright (c) 2026")]
[assembly: AssemblyVersion("2.7.0.0")]
[assembly: AssemblyFileVersion("2.7.0.0")]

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
            { ".mkv", ".mp4", ".mov", ".m4v", ".avi", ".ts", ".m2ts", ".wmv", ".webm", ".iso" };
        // quality presets: the name handed to Encode-Media.ps1 and the text shown in the list (same order as the dropdown)
        private static readonly string[] QualityKeys = { "Low", "Medium", "High", "VeryHigh" };
        private static readonly string[] QualityShort = { "Low 2-3", "Medium 3-5", "High 5-8", "Very High 8-10" };
        private static readonly string[] ResolutionKeys = { "1080p", "720p" };
        private static readonly string[] HdrKeys = { "keep", "hdr10", "sdr" };           // the file list's HDR field
        private static readonly string[] HdrRunKeys = { "Keep", "HDR10", "SDR" };        // Encode-Media.ps1 -Hdr
        private static readonly string[] HdrNames = { "Keep all", "HDR10", "SDR" };
        // file list columns
        private const int ColQuality = 2, ColAudio = 3, ColSubs = 4, ColStatus = 5, ColFolder = 6;
        private readonly Dictionary<string, int> fileQuality = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> fileRes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // index into ResolutionKeys
        private readonly Dictionary<string, int> fileHdr = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // index into HdrKeys
        private FlatBtn btnAllAudio, btnAllSubs;
        private readonly HashSet<string> fileDelete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // queued during a run with "Delete the source files" on
        private readonly HashSet<string> fileReplace = new HashSet<string>(StringComparer.OrdinalIgnoreCase);  // queued during a run with "Replace the original files" on
        private readonly Dictionary<string, int> fileTitle = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // Blu-ray / DVD: chosen title (0 = main)
        private FlatBtn btnTitle, btnUpdate;
        private ChoiceList cmbWhenDone, cmbEncoder;
        // the encoder handed to Encode-Media.ps1 (-Encoder), in the order of the selector
        private static readonly string[] EncoderKeys = { "Auto", "NVENC", "QSV", "CPU" };
        private static readonly string[] EncoderNames = { "Auto", "NVENC", "QSV", "CPU" };   // NVIDIA NVENC, Intel Quick Sync Video, x265 on the CPU
        private int defEncoder;
        // audio output of a track: 0 = copy (passthrough), 1 = E-AC-3, 2 = AAC
        private static readonly string[] AudioOutNames = { "Copy", "E-AC-3", "AAC" };
        private static readonly string[] AudioOutKeys = { "copy", "eac3", "aac" };
        private int defAudioOut;
        private Label delHint;
        private string updateUrl;
        private int defaultQuality = 2;     // High
        private const int AvgBitrate = 4;   // the "Average bitrate" item after the presets
        private int bitrateKbps = 9000;
        private readonly Dictionary<string, int> fileKbps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private FieldBox kbpsBox;
        private TextBox txtKbps;
        private bool syncingQuality;
        private ChoiceList cmbResolution;
        private ChoiceList cmbHdr;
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
        private ToggleSwitch chkReplace;
        private bool deleteByReplace;   // Delete was switched on by Replace (and goes off with it)
        private ToggleSwitch chkTags, chkChapters, chkCover, chkNames;
        private ListView lvAudio, lvSubs;
        private Label lblTracks, lblAudio, lblSubs;
        private FlatBtn btnAddSub;
        private ChoiceList cmbAudioOut;
        private bool settingAudioOut;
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
        private FlatBtn btnCancel, btnLogs, btnPause;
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
            Shown += delegate { if (defUpdateCheck) CheckForUpdates(false); DeleteOldLogs(); StartUsageMonitor(); };
            UpdateTotals();

            string script = ScriptPath();
            if (!File.Exists(script))
                SetStatus("Cannot find " + ScriptName + " next to this program. Put both files in the same folder.", true);
            else if (txtOut.Text.Trim().Length == 0)
                SetStatus("First choose where to save the encoded files (Save to → Change). It's remembered for next time.", false);
            else
                SetStatus("Add movies or drop them on the list, tick the tracks to keep, then press Encode.", false);
        }

        private int S(int v) { return (int)Math.Round(v * scale); }

        // ------------------------------------------------------------------ layout
        // A header with the size summary, the movies (left) beside the "Encode with" pane (right), the tracks of the
        // selected movie across the full width, and the footer with the progress and the Encode / Cancel buttons.
        // The log has its own window (Show log), so the main window never changes size.
        private TableLayoutPanel root;
        private Card logCard;
        private FlatBtn btnTheme, btnLog;
        private Label lblEmpty, lblTracksFile, lblAudioCount, lblSubsCount;
        private SummaryLine lblSummary;
        private readonly ToolTip tips = new ToolTip();

        private void BuildLayout()
        {
            root = Grid(1, 4);
            root.Dock = DockStyle.Fill;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(92)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(212)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(78)));
            Controls.Add(root);
            // the tracks take about a quarter of the height, so a small window keeps room for the movies
            root.Resize += delegate
            {
                float h = Math.Max(S(184), Math.Min(S(212), root.Height * 26 / 100));
                if (Math.Abs(root.RowStyles[2].Height - h) >= 1) root.RowStyles[2].Height = h;
            };

            root.Controls.Add(BuildHeader(), 0, 0);

            TableLayoutPanel body = Grid(2, 1);
            body.Dock = DockStyle.Fill;
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(320)));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            body.Controls.Add(BuildQueueCard(), 0, 0);
            body.Controls.Add(BuildSettingsCard(), 1, 0);
            root.Controls.Add(body, 0, 1);
            root.Controls.Add(BuildTracksCard(), 0, 2);

            logCard = new Card();
            logCard.Dock = DockStyle.Fill;
            logCard.Margin = new Padding(0);
            logCard.Padding = new Padding(S(12), S(10), S(4), S(6));
            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.WordWrap = false;
            txtLog.ScrollBars = ScrollBars.Both;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.Dock = DockStyle.Fill;
            txtLog.Font = new Font("Consolas", 8.5f);
            logCard.Controls.Add(txtLog);
            BuildLogWindow();

            root.Controls.Add(BuildFooter(), 0, 3);
            AcceptButton = null;
            FitRowColumns();
        }

        private Control BuildHeader()
        {
            Bar header = new Bar();
            header.UseBack = true;
            header.BorderBottom = true;
            header.Dock = DockStyle.Fill;
            header.Margin = new Padding(0);
            header.Padding = new Padding(S(28), S(14), S(18), S(10));

            TableLayoutPanel g = Grid(2, 2);
            g.Dock = DockStyle.Fill;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            header.Controls.Add(g);

            Label app = new Label();
            app.Text = "HEVC 10-bit for Plex, version " + Program.VersionText();
            app.AutoSize = true;
            app.Tag = "muted";
            app.Margin = new Padding(0);
            g.Controls.Add(app, 0, 0);

            // the big line: how much there is and how much it will be after encoding (or what was saved)
            lblSummary = new SummaryLine();
            lblSummary.Dock = DockStyle.Fill;
            lblSummary.Margin = new Padding(0, S(2), S(16), 0);
            tips.SetToolTip(lblSummary, "Sizes after encoding are estimates from the quality and each film's length; finished movies show their real size.");
            g.Controls.Add(lblSummary, 0, 1);

            FlowLayoutPanel links = new FlowLayoutPanel();
            links.AutoSize = true;
            links.WrapContents = false;
            links.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            links.Margin = new Padding(0);
            btnUpdate = Btn("Update available", null, BtnKind.Primary);
            btnUpdate.Height = S(30);
            btnUpdate.Margin = new Padding(0, S(2), S(10), 0);
            btnUpdate.Visible = false;
            btnUpdate.Click += delegate { OpenUpdatePage(); };
            btnOpen = LinkBtn("Output folder", "Open the output folder");
            btnLogs = LinkBtn("Logs", "Open the log folder");
            btnLog = LinkBtn("Show log", "Show what the encoder is doing, in its own window");
            FlatBtn btnSettings = LinkBtn("Settings", "Settings: the defaults used when the app starts and when you add movies");
            btnTheme = IconBtn(Glyph.Moon, "Switch between dark and light");
            btnTheme.Size = new Size(S(32), S(32));
            btnOpen.Click += delegate { OpenOutput(); };
            btnLogs.Click += delegate { OpenLogs(); };
            btnLog.Click += delegate { ShowLog(!logWin.Visible); };
            btnSettings.Click += delegate { ShowSettings(); };
            btnTheme.Click += delegate { chkDark.Checked = !chkDark.Checked; };
            links.Controls.Add(btnUpdate);
            links.Controls.Add(btnOpen);
            links.Controls.Add(btnLogs);
            links.Controls.Add(btnLog);
            links.Controls.Add(btnSettings);
            links.Controls.Add(btnTheme);
            g.Controls.Add(links, 1, 0);
            g.SetRowSpan(links, 2);

            // the theme is still kept in a check box (not shown) so the settings code stays the same
            chkDark = new CheckBox();
            chkDark.Checked = true;
            chkDark.CheckedChanged += delegate { if (loadingSettings) return; ApplyTheme(chkDark.Checked); SaveSettings(); };
            return header;
        }

        private Control BuildQueueCard()
        {
            Bar card = new Bar();
            card.UseBack = true;
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0);

            TableLayoutPanel g = Grid(1, 2);
            g.Dock = DockStyle.Fill;
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            card.Controls.Add(g);

            TableLayoutPanel top = Grid(4, 1);
            top.Dock = DockStyle.Fill;
            top.AutoSize = true;
            top.Margin = new Padding(S(28), S(12), S(24), S(10));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(CardTitle("Movies"), 0, 0);
            lblTotal = new Label();
            lblTotal.AutoSize = true;
            lblTotal.Tag = "muted";
            lblTotal.Anchor = AnchorStyles.Left;
            lblTotal.Margin = new Padding(S(8), S(1), 0, 0);
            top.Controls.Add(lblTotal, 1, 0);

            FlowLayoutPanel tools = new FlowLayoutPanel();
            tools.AutoSize = true;
            tools.WrapContents = false;
            tools.Anchor = AnchorStyles.Right;
            tools.Margin = new Padding(0);
            btnAdd = Btn("Add files", Glyph.Add, BtnKind.Secondary);
            btnAddFolder = Btn("Add folder", Glyph.NewFolder, BtnKind.Secondary);
            btnRemove = IconBtn(Glyph.Delete, "Remove the selected movies from the list (Delete)");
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

            // one row per movie, drawn whole (DrawMovieRow); the other columns only hold data and are 0 wide
            lv = new FlatListView();
            lv.Dock = DockStyle.Fill;
            lv.MultiSelect = true;
            lv.AllowDrop = true;
            lv.Margin = new Padding(0);
            lv.HeaderStyle = ColumnHeaderStyle.None;
            lv.Columns.Add("Name", S(400));
            lv.Columns.Add("Size", 0);
            lv.Columns.Add("Quality", 0);
            lv.Columns.Add("Audio", 0);
            lv.Columns.Add("Subs", 0);
            lv.Columns.Add("Status", 0);
            lv.Columns.Add("Folder", 0);
            SetupList(lv, 62);
            lv.SelectedIndexChanged += delegate { ShowTracks(); SyncQualityToSelection(); };
            lv.DragEnter += OnDragEnter;
            lv.DragDrop += OnDragDrop;
            lv.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete) RemoveSelected();   // files in the running encode are kept
            };
            lv.Resize += delegate { FitRowColumns(); PlaceEmptyLabel(); };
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
            Bar card = new Bar();
            card.UseBack = true;
            card.BorderTop = true;
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0);
            card.Padding = new Padding(S(28), S(12), S(24), S(6));

            TableLayoutPanel g = Grid(3, 4);
            g.Dock = DockStyle.Fill;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(UsageColW)));   // CPU / RAM / GPU, hidden on a narrow window
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(g);

            // audio: "Audio of <movie>", the title button for discs, "2 of 3 kept", Select all
            lblAudio = HeadLabel("Audio");
            lblAudio.Margin = new Padding(0);
            lblTracksFile = new Label();
            lblTracksFile.AutoSize = true;
            lblTracksFile.AutoEllipsis = true;
            lblTracksFile.MaximumSize = new Size(S(300), 0);
            lblTracksFile.Font = lblAudio.Font;
            lblTracksFile.Margin = new Padding(0);
            lblTracksFile.Padding = new Padding(0);
            btnTitle = SmallBtn("Change title");
            btnTitle.Margin = new Padding(S(8), 0, 0, 0);
            btnTitle.Visible = false;
            btnTitle.Click += delegate { ChooseTitle(); };
            tips.SetToolTip(btnTitle, "Blu-ray / DVD: choose which title (film, extended cut, extra) to encode");
            lblAudioCount = CountLabel();
            btnAllAudio = SmallBtn("Select all");
            btnAllAudio.Click += delegate { TickAll(lvAudio); };
            g.Controls.Add(TrackHead(new Control[] { lblAudio, lblTracksFile, btnTitle }, lblAudioCount, btnAllAudio, new Padding(0, 0, S(20), S(4))), 0, 0);

            lblSubs = HeadLabel("Subtitles");
            lblSubsCount = CountLabel();
            btnAllSubs = SmallBtn("Select all");
            btnAllSubs.Click += delegate { TickAll(lvSubs); };
            g.Controls.Add(TrackHead(new Control[] { lblSubs }, lblSubsCount, btnAllSubs, new Padding(S(20), 0, S(20), S(4))), 1, 0);

            // usage of the whole PC: the heading (with the limit from Settings) and three bars
            usageHead = Grid(2, 1);
            usageHead.AutoSize = true;
            usageHead.Dock = DockStyle.Fill;
            usageHead.Margin = new Padding(0, 0, 0, S(4));
            usageHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            usageHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Label uh = HeadLabel("Usage");
            uh.Anchor = AnchorStyles.Left;
            uh.Margin = new Padding(0, S(4), 0, S(4));
            lblUsageLimit = CountLabel();
            lblUsageLimit.Margin = new Padding(S(8), 0, 0, 0);
            usageHead.Controls.Add(uh, 0, 0);
            usageHead.Controls.Add(lblUsageLimit, 1, 0);
            g.Controls.Add(usageHead, 2, 0);
            usage = new UsageMeter();
            usage.Dock = DockStyle.Top;
            usage.Margin = new Padding(0, S(2), 0, 0);
            g.Controls.Add(usage, 2, 1);
            tips.SetToolTip(usage, "How busy the whole PC is (other programs too). GPU is its busiest part, as in Task Manager. Purple below 70%, yellow up to 90%, red above.");
            card.Resize += delegate
            {
                bool show = ClientSize.Width >= S(UsageMinWindowW);
                g.ColumnStyles[2].Width = show ? S(UsageColW) : 0;
                usageHead.Visible = show;
                usage.Visible = show;
                lvSubs.Margin = new Padding(S(20), 0, show ? S(20) : 0, 0);
            };
            ShowUsageLimit();

            lvAudio = new FlatListView();
            lvAudio.CheckBoxes = true;
            lvAudio.HeaderStyle = ColumnHeaderStyle.None;
            lvAudio.Columns.Add("#", S(300));
            lvAudio.Columns.Add("Format", 0);
            lvAudio.Columns.Add("Ch.", 0);
            lvAudio.Columns.Add("Lang", 0);
            lvAudio.Columns.Add("Output", 0);
            lvAudio.Columns.Add("Title", 0);
            SetupList(lvAudio, 32);
            lvAudio.Dock = DockStyle.Fill;
            lvAudio.Margin = new Padding(0, 0, S(20), 0);
            lvAudio.ItemCheck += OnTrackCheck;
            lvAudio.ItemChecked += OnAudioChecked;
            lvAudio.SelectedIndexChanged += delegate { UpdateAudioOut(); };
            lvAudio.Resize += delegate { FitRowColumns(); };
            g.Controls.Add(lvAudio, 0, 1);

            lvSubs = new FlatListView();
            lvSubs.CheckBoxes = true;
            lvSubs.HeaderStyle = ColumnHeaderStyle.None;
            lvSubs.Columns.Add("#", S(300));
            lvSubs.Columns.Add("Format", 0);
            lvSubs.Columns.Add("Lang", 0);
            lvSubs.Columns.Add("Flags", 0);
            lvSubs.Columns.Add("Title", 0);
            SetupList(lvSubs, 32);
            lvSubs.Dock = DockStyle.Fill;
            lvSubs.Margin = new Padding(S(20), 0, S(20), 0);
            lvSubs.ItemCheck += OnTrackCheck;
            lvSubs.ItemChecked += OnSubChecked;
            lvSubs.Resize += delegate { FitRowColumns(); };
            lvSubs.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) RemoveSubFiles(); };
            g.Controls.Add(lvSubs, 1, 1);

            // under the audio list: the output of the highlighted audio tracks
            TableLayoutPanel ao = Grid(2, 1);
            ao.AutoSize = true;
            ao.Dock = DockStyle.Fill;
            ao.Margin = new Padding(0, S(6), S(20), 0);
            ao.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ao.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            Label aoLbl = new Label();
            aoLbl.Text = "Highlighted audio";
            aoLbl.Tag = "muted";
            aoLbl.AutoSize = true;
            aoLbl.Anchor = AnchorStyles.Left;
            aoLbl.Margin = new Padding(0, 0, S(10), 0);
            cmbAudioOut = new ChoiceList();
            cmbAudioOut.Segmented = true;
            cmbAudioOut.SetItems(AudioOutNames, null);
            cmbAudioOut.Width = S(220);
            cmbAudioOut.Height = S(30);
            cmbAudioOut.Anchor = AnchorStyles.Left;
            cmbAudioOut.Margin = new Padding(0);
            cmbAudioOut.Enabled = false;
            cmbAudioOut.SelectedIndexChanged += delegate { if (!settingAudioOut) SetAudioOut(cmbAudioOut.SelectedIndex); };
            tips.SetToolTip(cmbAudioOut, "Copy keeps the highlighted tracks as they are; E-AC-3 or AAC converts them (7.1 becomes 5.1). Highlight tracks by clicking their names.");
            ao.Controls.Add(aoLbl, 0, 0);
            ao.Controls.Add(cmbAudioOut, 1, 0);
            g.Controls.Add(ao, 0, 2);
            // under the subtitle list: add a subtitle file (.srt and others) to the movie
            btnAddSub = Btn("Add subtitle file", Glyph.Add, BtnKind.Ghost);
            btnAddSub.Tone = 2;
            btnAddSub.Height = S(30);
            btnAddSub.Margin = new Padding(S(14), S(6), 0, 0);
            btnAddSub.Anchor = AnchorStyles.Left;
            btnAddSub.Enabled = false;
            btnAddSub.Click += delegate { AddSubtitleFile(); };
            g.Controls.Add(btnAddSub, 1, 2);

            lblTracks = new Label();
            lblTracks.AutoSize = false;
            lblTracks.AutoEllipsis = true;
            lblTracks.Dock = DockStyle.Fill;
            lblTracks.Height = S(20);
            lblTracks.Tag = "faint";
            lblTracks.TextAlign = ContentAlignment.MiddleLeft;
            lblTracks.Margin = new Padding(0, S(2), 0, 0);
            g.Controls.Add(lblTracks, 0, 3);
            g.SetColumnSpan(lblTracks, 2);
            ShowTracks();
            return card;
        }

        private Label HeadLabel(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Font = new Font(UiFontSemibold, 9.75f);
            l.Margin = new Padding(0, 0, S(5), 0);
            return l;
        }

        private Label CountLabel()
        {
            Label l = new Label();
            l.AutoSize = true;
            l.Tag = "muted";
            l.Anchor = AnchorStyles.Right;
            l.Margin = new Padding(S(8), 0, S(4), 0);
            return l;
        }

        // the line above a track list: the title on the left, the count and Select all on the right
        private Control TrackHead(Control[] left, Label count, FlatBtn btn, Padding margin)
        {
            TableLayoutPanel t = Grid(3, 1);
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.AutoSize = true;
            t.Dock = DockStyle.Fill;
            t.Margin = margin;
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.AutoSize = true;
            f.WrapContents = false;
            f.Anchor = AnchorStyles.Left;
            f.Margin = new Padding(0);
            foreach (Control c in left) { if (c is Label) c.Margin = new Padding(c.Margin.Left, S(4), c.Margin.Right, 0); f.Controls.Add(c); }
            btn.Anchor = AnchorStyles.Right;
            t.Controls.Add(f, 0, 0);
            t.Controls.Add(count, 1, 0);
            t.Controls.Add(btn, 2, 0);
            return t;
        }

        // ---- the "Encode with" pane: one line per choice, the name on the left
        private Label KeyLabel(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Tag = "muted";
            l.Anchor = AnchorStyles.Left;
            l.Margin = new Padding(0);
            return l;
        }

        private Label TopKey(string text)
        {
            Label l = KeyLabel(text);
            l.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            l.Margin = new Padding(0, S(5), 0, 0);
            return l;
        }

        private int paneRow;

        private void PaneRow(TableLayoutPanel g, Control key, Control value, int gap)
        {
            if (key != null) g.Controls.Add(key, 0, paneRow);
            if (value != null)
            {
                g.Controls.Add(value, key == null ? 0 : 1, paneRow);
                if (key == null) g.SetColumnSpan(value, 2);
                value.Margin = new Padding(value.Margin.Left, value.Margin.Top, value.Margin.Right, gap);
            }
            paneRow++;
        }

        private TableLayoutPanel Stack(params Control[] items)
        {
            TableLayoutPanel t = Grid(1, items.Length);
            t.AutoSize = true;
            t.Dock = DockStyle.Fill;
            foreach (Control c in items) t.Controls.Add(c);
            return t;
        }

        private Control BuildSettingsCard()
        {
            Bar card = new Bar();
            card.BorderLeft = true;
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0);
            card.Padding = new Padding(S(22), S(12), S(18), S(6));
            card.AutoScroll = true;

            TableLayoutPanel g = Grid(2, 0);
            g.Dock = DockStyle.Top;
            g.AutoSize = true;
            g.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(82)));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            card.Controls.Add(g);
            paneRow = 0;

            Label head = CardTitle("Encode with");
            head.Margin = new Padding(0);
            PaneRow(g, null, head, S(10));

            // quality: the name and what it means on one line, the choices across the whole pane under it
            lblQualityHint = KeyLabel("");
            lblQualityHint.Anchor = AnchorStyles.Right;
            PaneRow(g, KeyLabel("Quality"), lblQualityHint, S(6));
            cmbQuality = new ChoiceList();
            cmbQuality.Segmented = true;
            cmbQuality.FitText = true;
            cmbQuality.SetItems(new string[] { "Low", "Medium", "High", "Very high", "kbps" }, null);
            cmbQuality.SelectedIndex = 2;
            cmbQuality.Dock = DockStyle.Fill;
            cmbQuality.Margin = new Padding(0);
            cmbQuality.SelectedIndexChanged += delegate { kbpsBox.Visible = cmbQuality.SelectedIndex == AvgBitrate; UpdateQualityHint(); OnQualityChosen(); };
            tips.SetToolTip(cmbQuality, "Low 2–3, Medium 3–5, High 5–8, Very high 8–10 Mbps of video at constant quality; kbps encodes to the average bitrate you type. " +
                "Sets the selected movies, or every movie when none is selected.");
            PaneRow(g, null, cmbQuality, S(8));

            // average bitrate in kbps, shown when "kbps" is chosen
            kbpsBox = new FieldBox();
            kbpsBox.Dock = DockStyle.Fill;
            kbpsBox.Height = S(36);
            kbpsBox.Margin = new Padding(0);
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
            PaneRow(g, null, kbpsBox, S(8));

            cmbResolution = new ChoiceList();
            cmbResolution.Segmented = true;
            cmbResolution.SetItems(new string[] { "1080p", "720p" }, null);
            cmbResolution.Height = S(32);
            cmbResolution.SelectedIndex = 0;
            cmbResolution.SelectedIndexChanged += delegate { OnResolutionChosen(); };
            cmbResolution.Dock = DockStyle.Fill;
            cmbResolution.Margin = new Padding(0);
            tips.SetToolTip(cmbResolution, "Maximum picture size of the selected movies (all movies when none is selected). Larger pictures are scaled down to fit; smaller ones are never scaled up.");
            PaneRow(g, KeyLabel("Resolution"), cmbResolution, S(8));

            cmbHdr = new ChoiceList();
            cmbHdr.Segmented = true;
            cmbHdr.SetItems(HdrNames, null);
            cmbHdr.Height = S(32);
            cmbHdr.SelectedIndex = 0;
            cmbHdr.SelectedIndexChanged += delegate { OnHdrChosen(); };
            cmbHdr.Dock = DockStyle.Fill;
            cmbHdr.Margin = new Padding(0);
            tips.SetToolTip(cmbHdr, "HDR movies of the selection (all movies when none is selected). Keep all: Dolby Vision, HDR10+ and HDR10 stay. HDR10: Dolby Vision and HDR10+ are left out, for players that show Dolby Vision badly. SDR: converted to normal colours for screens without HDR (slower). Movies that aren't HDR are never changed.");
            PaneRow(g, KeyLabel("HDR"), cmbHdr, S(8));

            cmbEncoder = new ChoiceList();
            cmbEncoder.Segmented = true;
            cmbEncoder.FitText = true;
            cmbEncoder.SetItems(EncoderNames, null);
            cmbEncoder.Height = S(32);
            cmbEncoder.SelectedIndex = 0;
            cmbEncoder.Dock = DockStyle.Fill;
            cmbEncoder.Margin = new Padding(0);
            cmbEncoder.SelectedIndexChanged += delegate
            {
                if (loadingSettings) return;
                int e = cmbEncoder.SelectedIndex;
                if (e == 3) SetStatus("CPU (x265): works on any PC, but is many times slower than a graphics card (a film can take several hours) and keeps the CPU busy.", false);
                else if (e == 0) SetStatus("Auto: NVENC (NVIDIA) if it works, else QSV (Intel Quick Sync), else the CPU (x265).", false);
                else SetStatus("Encoder: " + EncoderNames[e] + " for the next run. If it can't be started on this PC, the run stops with a message (choose Auto then).", false);
            };
            tips.SetToolTip(cmbEncoder, "Auto: NVENC if it works, else QSV, else the CPU. NVENC: NVIDIA graphics (hevc_nvenc). QSV: Intel Quick Sync Video (hevc_qsv). CPU: x265 (libx265), slowest but works anywhere. Used for the whole run.");
            PaneRow(g, KeyLabel("Encoder"), cmbEncoder, S(10));

            chkTags = Toggle("Tags");
            chkChapters = Toggle("Chapters");
            chkCover = Toggle("Cover art");
            chkNames = Toggle("Track names");
            tips.SetToolTip(chkCover, "Cover art and other attachments");
            Label rem = TopKey("Remove");
            tips.SetToolTip(rem, "Switched on = left out of the encoded files");
            PaneRow(g, rem, Stack(chkTags, chkChapters, chkCover, chkNames), S(8));

            chkReplace = Toggle("Replace");
            chkReplace.Checked = false;
            chkReplace.Danger = true;
            chkReplace.CheckedChanged += delegate { OnReplaceChanged(); };
            tips.SetToolTip(chkReplace, "Replace the original files: after the result is verified (same video length as the original), it is saved where the original is, as <name>.mkv, and the original is deleted. Turns on Delete. Blu-ray / DVD folders are never replaced.");
            chkDelete = Toggle("Delete");
            chkDelete.Checked = false;
            chkDelete.Danger = true;
            tips.SetToolTip(chkDelete, "Delete the source files after a successful encode");
            chkDelete.CheckedChanged += delegate
            {
                if (!IsRunning()) return;
                SetStatus(chkDelete.Checked
                    ? "Delete the source files is on for the movies you add to the queue from now on. The running encode keeps the choice it started with."
                    : "Delete the source files is off for the movies you add to the queue from now on. The running encode keeps the choice it started with.", false);
            };
            foreach (ToggleSwitch ts in new ToggleSwitch[] { chkTags, chkChapters, chkCover, chkNames, chkReplace, chkDelete }) ts.Height = S(25);
            PaneRow(g, TopKey("Originals"), Stack(chkReplace, chkDelete), S(10));
            // what Delete does (Recycle Bin or permanently), shown while it is on
            delHint = new Label();
            delHint.Text = DeleteHint();
            delHint.Tag = "faint";
            delHint.AutoSize = true;
            delHint.MaximumSize = new Size(S(276), 0);
            delHint.Margin = new Padding(0);
            delHint.Visible = false;
            chkDelete.CheckedChanged += delegate { delHint.Visible = chkDelete.Checked; };
            PaneRow(g, null, delHint, S(10));

            // where the encoded files go
            TableLayoutPanel fg = Grid(2, 1);
            fg.Dock = DockStyle.Fill;
            fg.AutoSize = true;
            fg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            fg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            txtOut = new TextBox();
            txtOut.BorderStyle = BorderStyle.None;
            txtOut.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtOut.Margin = new Padding(0, 0, S(4), 0);
            btnBrowse = Btn("Change", null, BtnKind.Ghost);
            btnBrowse.Tone = 2;
            btnBrowse.Height = S(28);
            btnBrowse.Width = btnBrowse.PreferredWidth() - S(10);
            btnBrowse.Margin = new Padding(0);
            btnBrowse.Anchor = AnchorStyles.Right;
            btnBrowse.Click += delegate { BrowseOutput(); };
            tips.SetToolTip(btnBrowse, "Choose the folder for the encoded files");
            fg.Controls.Add(txtOut, 0, 0);
            fg.Controls.Add(btnBrowse, 1, 0);
            PaneRow(g, KeyLabel("Save to"), fg, 0);
            UpdateQualityHint();
            return card;
        }

        private void UpdateQualityHint()
        {
            if (lblQualityHint == null || cmbQuality == null) return;
            string[] ranges = { "2–3 Mbps", "3–5 Mbps", "5–8 Mbps", "8–10 Mbps", "average kbps" };
            int q = cmbQuality.SelectedIndex;
            string scope = lv != null && lv.SelectedItems.Count > 0 ? lv.SelectedItems.Count + " selected" : "all movies";
            lblQualityHint.Text = (q >= 0 && q < ranges.Length ? ranges[q] + ", " : "") + scope;
        }

        private Control BuildFooter()
        {
            Bar footer = new Bar();
            footer.BorderTop = true;
            footer.Dock = DockStyle.Fill;
            footer.Margin = new Padding(0);
            footer.Padding = new Padding(S(28), S(10), S(18), S(8));

            TableLayoutPanel g = Grid(2, 1);
            g.Dock = DockStyle.Fill;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            footer.Controls.Add(g);

            // what is happening now, a thin bar, then the speed and time left (during a run) and the latest message
            TableLayoutPanel info = Grid(3, 3);
            info.Dock = DockStyle.Fill;
            info.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            info.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            info.RowStyles.Add(new RowStyle(SizeType.Absolute, S(22)));
            info.RowStyles.Add(new RowStyle(SizeType.Absolute, S(12)));
            info.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            g.Controls.Add(info, 0, 0);

            lblNow = new Label();
            lblNow.AutoSize = true;
            lblNow.AutoEllipsis = true;
            lblNow.MaximumSize = new Size(S(300), 0);
            lblNow.Anchor = AnchorStyles.Left;
            lblNow.Font = new Font(UiFontSemibold, 9.5f);
            lblNow.Text = "Ready";
            lblNow.Margin = new Padding(0, 0, S(10), 0);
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
            pbFile.Margin = new Padding(0, S(3), 0, S(3));
            pbFile.Maximum = 1000;
            info.Controls.Add(pbFile, 0, 1);
            info.SetColumnSpan(pbFile, 3);

            TableLayoutPanel last = Grid(2, 1);
            last.Dock = DockStyle.Fill;
            last.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            last.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            last.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            lblDetail = new Label();
            lblDetail.AutoSize = true;
            lblDetail.Anchor = AnchorStyles.Left;
            lblDetail.Tag = "muted";
            lblDetail.Margin = new Padding(0, 0, S(12), 0);
            last.Controls.Add(lblDetail, 0, 0);
            lblStatus = new Label();
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.AutoSize = false;
            lblStatus.AutoEllipsis = true;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Margin = new Padding(0);
            last.Controls.Add(lblStatus, 1, 0);
            info.Controls.Add(last, 0, 2);
            info.SetColumnSpan(last, 3);
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.AutoSize = true;
            buttons.WrapContents = false;
            buttons.Anchor = AnchorStyles.Right;
            buttons.Margin = new Padding(S(24), 0, 0, 0);
            Label wd = new Label();
            wd.Text = "When done";
            wd.Tag = "muted";
            wd.AutoSize = true;
            wd.Margin = new Padding(0, S(12), S(8), 0);
            cmbWhenDone = new ChoiceList();
            cmbWhenDone.Segmented = true;
            cmbWhenDone.FitText = true;
            cmbWhenDone.SetItems(new string[] { "Nothing", "Sleep", "Shut down" }, null);
            cmbWhenDone.Size = new Size(S(214), S(32));
            cmbWhenDone.SelectedIndex = 0;
            cmbWhenDone.Margin = new Padding(0, S(4), S(18), 0);
            cmbWhenDone.SelectedIndexChanged += delegate
            {
                if (cmbWhenDone.SelectedIndex > 0)
                    SetStatus("When the whole queue has finished, the PC will " + (cmbWhenDone.SelectedIndex == 1 ? "sleep" : "shut down") +
                        " after a 60-second countdown you can cancel. This is used once, then goes back to Nothing.", false);
            };
            tips.SetToolTip(cmbWhenDone, "After the whole queue (including movies added to it) has finished: put the PC to sleep or shut it down, after a 60-second countdown you can cancel. Not after a cancelled run.");
            btnPause = Btn("Resume", Glyph.Pause, BtnKind.Secondary);
            btnPause.Size = new Size(Math.Max(btnPause.Width, S(104)), S(40));
            btnPause.Text = "Pause";
            btnPause.Enabled = false;
            btnPause.Margin = new Padding(0, 0, S(8), 0);
            btnPause.Click += delegate { TogglePause(); };
            tips.SetToolTip(btnPause, "Stop the encode where it is and carry on later (the PC can sleep while paused)");
            btnCancel = Btn("Cancel", Glyph.Stop, BtnKind.Secondary);
            btnCancel.Size = new Size(Math.Max(btnCancel.Width, S(104)), S(40));
            btnCancel.Enabled = false;
            btnStart = Btn("Encode", null, BtnKind.Primary);
            btnStart.Font = new Font(UiFontSemibold, 9.75f);
            btnStart.Size = new Size(Math.Max(btnStart.PreferredWidth(), S(160)), S(40));
            btnStart.Margin = new Padding(S(8), 0, 0, 0);
            btnStart.Click += delegate { if (IsRunning()) AddToQueue(); else StartEncoding(); };
            btnCancel.Click += delegate { CancelEncoding(); };
            // in a narrow window the label goes, so the progress text keeps its room (the choice has a tooltip)
            footer.Resize += delegate { wd.Visible = footer.Width >= S(1100); };
            buttons.Controls.Add(wd);
            buttons.Controls.Add(cmbWhenDone);
            buttons.Controls.Add(btnPause);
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

        private Form logWin;
        private bool logPlaced;   // the log window is placed next to the main window the first time it opens; after that it stays where it was put

        // The log window: a separate, resizable window owned by the main one (it stays in front of it and closes with it).
        private void BuildLogWindow()
        {
            logWin = new Form();
            logWin.Text = "Log - cVa Encoder for Plex";
            logWin.Font = Font;
            logWin.FormBorderStyle = FormBorderStyle.Sizable;
            logWin.MinimizeBox = false;
            logWin.ShowInTaskbar = false;
            logWin.ShowIcon = false;
            logWin.StartPosition = FormStartPosition.Manual;
            logWin.AutoScaleMode = AutoScaleMode.None;
            logWin.Padding = new Padding(S(10));
            logWin.MinimumSize = new Size(S(420), S(200));
            logWin.Controls.Add(logCard);
            // the close button hides it, so it opens again with everything written so far
            logWin.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; ShowLog(false); }
            };
            logWin.HandleCreated += delegate { ThemeLogWindow(); };
            ThemeLogWindow();
        }

        private void ThemeLogWindow()
        {
            if (logWin == null) return;
            logWin.BackColor = T.Back;
            logWin.ForeColor = T.Text;
            StyleTree(logWin, T.Back);
            if (!logWin.IsHandleCreated) return;
            try
            {
                int on = dark ? 1 : 0;
                if (DwmSetWindowAttribute(logWin.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(logWin.Handle, 19, ref on, 4);
                int caption = T.Back.R | (T.Back.G << 8) | (T.Back.B << 16);
                DwmSetWindowAttribute(logWin.Handle, 35, ref caption, 4);
                SetWindowTheme(txtLog.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
            }
            catch { }
            logWin.Invalidate(true);
        }

        // Shows or hides the log window. The main window keeps its size and place.
        private void ShowLog(bool show)
        {
            if (logWin == null || logWin.Visible == show) return;
            if (show)
            {
                if (!logPlaced)
                {
                    // below the main window where the screen has room, otherwise over its lower part
                    Rectangle wa = Screen.FromControl(this).WorkingArea;
                    int w = Math.Min(Math.Max(S(700), Width), wa.Width);
                    int h = Math.Min(S(320), wa.Height);
                    int x = Math.Max(wa.Left, Math.Min(Left, wa.Right - w));
                    int y = WindowState == FormWindowState.Normal && Bottom + h <= wa.Bottom ? Bottom : wa.Bottom - h;
                    logWin.Bounds = new Rectangle(x, Math.Max(wa.Top, y), w, h);
                    logPlaced = true;
                }
                logWin.Show(this);
                txtLog.SelectionStart = txtLog.TextLength;
                txtLog.ScrollToCaret();
            }
            else logWin.Hide();
            btnLog.Text = show ? "Hide log" : "Show log";
            btnLog.Invalidate();
        }

        // the "Drop movies here" text sits over the list while it is empty
        private void PlaceEmptyLabel()
        {
            if (lblEmpty == null || lv == null) return;
            int top = 0;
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

        // a section label with an info dot right after it
        private Control HelpHead(string text, string help, bool first)
        {
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.AutoSize = true;
            f.WrapContents = false;
            f.FlowDirection = FlowDirection.LeftToRight;
            Label l = SectionLabel(text, first);
            f.Margin = l.Margin;
            l.Margin = new Padding(0);
            InfoDot d = new InfoDot();
            d.Help = help;
            d.Size = new Size(S(18), Math.Max(S(18), l.PreferredHeight));
            d.Margin = new Padding(S(3), -S(2), 0, 0);
            tips.SetToolTip(d, null);
            f.Controls.Add(l);
            f.Controls.Add(d);
            return f;
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendCueMessage(IntPtr hwnd, int msg, IntPtr w, string l);

        // grey text shown in an empty box (EM_SETCUEBANNER)
        private static void Placeholder(TextBox tb, string text)
        {
            EventHandler set = delegate { SendCueMessage(tb.Handle, 0x1501, IntPtr.Zero, text); };
            if (tb.IsHandleCreated) set(tb, EventArgs.Empty); else tb.HandleCreated += set;
        }

        // a section label with a small button at the right end of the same line
        private Control HeadRow(Label head, FlatBtn btn)
        {
            TableLayoutPanel t = Grid(2, 1);
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.AutoSize = true;
            t.Dock = DockStyle.Fill;
            head.Anchor = AnchorStyles.Left;
            head.Margin = new Padding(0);
            btn.Anchor = AnchorStyles.Right;
            t.Controls.Add(head, 0, 0);
            t.Controls.Add(btn, 1, 0);
            return t;
        }

        private FlatBtn SmallBtn(string text)
        {
            FlatBtn b = Btn(text, null, BtnKind.Ghost);
            b.Font = new Font(UiFontSemibold, 8.5f);
            b.Height = S(24);
            b.Width = Math.Max(b.PreferredWidth(), TextRenderer.MeasureText("Clear all", b.Font).Width + S(28));
            b.Margin = new Padding(0);
            b.Enabled = false;
            return b;
        }

        // a section label with a list under it, filling its cell
        private Control Stack(Control head, ListView list, Padding margin)
        {
            TableLayoutPanel t = Grid(1, 2);
            t.Dock = DockStyle.Fill;
            t.Margin = margin;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            head.Margin = new Padding(0, 0, 0, head is Label ? S(4) : S(2));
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

        // The lists draw each row whole in their first column, which fills the width (less the scroll bar when the rows don't fit).
        private void FitRowColumns()
        {
            foreach (ListView l in new ListView[] { lv, lvAudio, lvSubs })
            {
                if (l == null || l.Columns.Count == 0 || l.Width <= 0) continue;
                // the row height (the image height + 1); asking Windows for a row's rectangle fails while the list is being changed
                int rowH = l.SmallImageList != null ? l.SmallImageList.ImageSize.Height + 1 : S(30);
                // the short track lists always leave room for a scroll bar (they never scroll sideways that way)
                bool scroll = l != lv || l.Items.Count * rowH > l.Height;
                int w = Math.Max(S(100), l.Width - (scroll ? SystemInformation.VerticalScrollBarWidth : 0));
                if (l.Columns[0].Width != w) l.Columns[0].Width = w;
            }
        }

        // a text button in the header (Output folder, Logs, ...)
        private FlatBtn LinkBtn(string text, string tip)
        {
            FlatBtn b = Btn(text, null, BtnKind.Ghost);
            b.Tone = 1;
            b.Height = S(32);
            b.Width = b.PreferredWidth() - S(8);
            b.Margin = new Padding(S(2), 0, 0, 0);
            tips.SetToolTip(b, tip);
            return b;
        }

        // ---- sizes: the original, the estimate after encoding, and the real size of finished movies
        private readonly Dictionary<string, long> fileSize = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> fileActual = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private static readonly int[] PresetKbps = { 2500, 4000, 6500, 9000 };   // the middle of each quality range

        private long SourceBytes(string path)
        {
            long b;
            if (!fileSize.TryGetValue(path, out b)) { b = SizeOf(path); fileSize[path] = b; }
            return b;
        }

        private long ActualBytes(string path)
        {
            long b;
            return fileActual.TryGetValue(path, out b) ? b : -1;
        }

        // video at the middle of the quality range plus the kept audio, for the length of the film; never more than the original
        private long EstimateBytes(string path)
        {
            FileTracks ft;
            if (!tracks.TryGetValue(path, out ft) || ft.Seconds <= 0) return -1;
            int q = QualityOf(path);
            double kbps = q == AvgBitrate ? KbpsOf(path) : PresetKbps[Math.Min(Math.Max(q, 0), PresetKbps.Length - 1)];
            if (ft.State == 1) foreach (AudioTrack t in ft.Audio) if (t.Keep) kbps += AudioKbps(t);
            double bytes = kbps * 125.0 * ft.Seconds * 1.01;
            long src = SourceBytes(path);
            if (src > 0 && bytes > src) bytes = src;
            return (long)bytes;
        }

        private static int AudioKbps(AudioTrack t)
        {
            int ch = t.Channels;
            if (Converted(t))
            {
                if (t.Out == 1) return ch >= 6 ? 640 : ch >= 3 ? 448 : ch == 2 ? 224 : 128;
                return ch >= 6 ? 384 : ch >= 3 ? 320 : ch == 2 ? 192 : 96;
            }
            string c = (t.Codec ?? "").ToLowerInvariant();
            if (c == "truehd" || c == "mlp") return 3500;
            if (c.StartsWith("pcm")) return 1152 * Math.Max(1, ch);
            if (c == "flac") return 500 * Math.Max(1, ch);
            if (c == "dts") return ch >= 6 ? 2500 : 1509;
            if (c == "eac3") return 768;
            if (c == "ac3") return ch >= 6 ? 640 : 192;
            if (c == "aac" || c == "opus" || c == "vorbis" || c == "mp3" || c == "mp2") return ch >= 6 ? 384 : 160;
            return 640;
        }

        // "24.60 GB" / "850 MB" (the script's sizes) in bytes, or -1
        private static long ParseSize(string s)
        {
            s = s.Trim();
            double v;
            int sp = s.LastIndexOf(' ');
            if (sp <= 0 || !double.TryParse(s.Substring(0, sp), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return -1;
            string u = s.Substring(sp + 1).ToUpperInvariant();
            if (u == "GB") return (long)(v * 1073741824.0);
            if (u == "MB") return (long)(v * 1048576.0);
            return -1;
        }

        // short sizes for the summary and the rows: "75.7 GB", "850 MB"
        private static string ShortSize(long bytes)
        {
            double gb = bytes / 1073741824.0;
            if (gb >= 100) return gb.ToString("0") + " GB";
            if (gb >= 1) return gb.ToString("0.0") + " GB";
            return Math.Max(0, bytes / 1048576.0).ToString("0") + " MB";
        }

        // The big line in the header, the Encode button and the rows: called whenever sizes, choices or states change.
        private void RefreshSizes()
        {
            UpdateSummary();
            UpdateStartText();
            if (lv != null) lv.Invalidate();
        }

        private void UpdateSummary()
        {
            if (lblSummary == null || lv == null) return;
            int n = lv.Items.Count;
            if (n == 0)
            {
                lblSummary.Set(new string[] { "Add movies to see how much space they will take" }, new int[] { 0 });
                return;
            }
            long total = 0, after = 0, saved = 0;
            int withEst = 0, done = 0, inRun = 0;
            foreach (ListViewItem it in lv.Items)
            {
                string path = (string)it.Tag;
                long src = SourceBytes(path);
                total += src;
                long a = ActualBytes(path);
                if (a >= 0) { after += a; saved += Math.Max(0, src - a); done++; withEst++; }
                else
                {
                    long e = EstimateBytes(path);
                    if (e >= 0) { after += e; withEst++; } else after += src;
                }
                int st;
                if (fileState.TryGetValue(path, out st) && st != StPending && st != StCancelled) inRun++;
            }
            string movies = n == 1 ? " movie" : " movies";
            if (IsRunning())
                lblSummary.Set(new string[] { ShortSize(saved), " saved so far, " + done + " of " + Math.Max(inRun, done) + (Math.Max(inRun, done) == 1 ? " movie" : " movies") + " done" },
                    new int[] { 2, 0 });
            else if (done > 0 && done == n)
                lblSummary.Set(new string[] { ShortSize(saved), " saved, " + n + movies + " encoded" }, new int[] { 2, 0 });
            else if (withEst > 0)
                lblSummary.Set(new string[] { ShortSize(total), " in " + n + movies + ", about ", ShortSize(after), " after encoding" }, new int[] { 1, 0, 2, 0 });
            else
                lblSummary.Set(new string[] { ShortSize(total), " in " + n + movies }, new int[] { 1, 0 });
        }

        // "Encode 3 movies" (the movies not encoded yet); "Add to queue" during a run (SetBusy)
        private void UpdateStartText()
        {
            if (btnStart == null || IsRunning()) return;
            int n = 0;
            foreach (ListViewItem it in lv.Items) if (!IsDone((string)it.Tag)) n++;
            string text = n > 0 ? "Encode " + n + (n == 1 ? " movie" : " movies") : "Encode";
            if (btnStart.Text == text) return;
            btnStart.Text = text;
            btnStart.Width = Math.Max(btnStart.PreferredWidth(), S(160));
            btnStart.Invalidate();
        }

        // ---- names for the track rows: "English, TrueHD 7.1"
        private static Dictionary<string, string> langNames;

        private static string LangName(string code)
        {
            string c = (code ?? "").Trim().ToLowerInvariant();
            if (c.Length == 0 || c == "und") return "Unknown language";
            if (langNames == null)
            {
                Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (System.Globalization.CultureInfo ci in System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.NeutralCultures))
                    {
                        if (ci.Name.Length == 0) continue;
                        string nm = ci.EnglishName;
                        int p = nm.IndexOf(" (");
                        if (p > 0) nm = nm.Substring(0, p);
                        if (!d.ContainsKey(ci.ThreeLetterISOLanguageName)) d[ci.ThreeLetterISOLanguageName] = nm;
                        if (!d.ContainsKey(ci.TwoLetterISOLanguageName)) d[ci.TwoLetterISOLanguageName] = nm;
                    }
                }
                catch { }
                // the older (bibliographic) codes many files use
                string[,] alias = { { "fre", "fra" }, { "ger", "deu" }, { "dut", "nld" }, { "chi", "zho" }, { "cze", "ces" }, { "gre", "ell" }, { "per", "fas" },
                    { "rum", "ron" }, { "slo", "slk" }, { "ice", "isl" }, { "alb", "sqi" }, { "arm", "hye" }, { "baq", "eus" }, { "geo", "kat" }, { "mac", "mkd" },
                    { "may", "msa" }, { "wel", "cym" }, { "bur", "mya" }, { "tib", "bod" }, { "mao", "mri" } };
                for (int i = 0; i < alias.GetLength(0); i++)
                {
                    string nm;
                    if (d.TryGetValue(alias[i, 1], out nm) && !d.ContainsKey(alias[i, 0])) d[alias[i, 0]] = nm;
                }
                langNames = d;
            }
            string name;
            if (langNames.TryGetValue(c, out name)) return name;
            int dash = c.IndexOf('-');
            if (dash > 0 && langNames.TryGetValue(c.Substring(0, dash), out name)) return name + " (" + c.Substring(dash + 1).ToUpperInvariant() + ")";
            return c;
        }

        private static string CodecName(string codec)
        {
            string c = (codec ?? "").ToLowerInvariant();
            switch (c)
            {
                case "truehd": return "TrueHD";
                case "eac3": return "E-AC-3";
                case "ac3": return "AC-3";
                case "dts": return "DTS";
                case "aac": return "AAC";
                case "flac": return "FLAC";
                case "opus": return "Opus";
                case "vorbis": return "Vorbis";
                case "mp3": return "MP3";
                case "mp2": return "MP2";
                case "hdmv_pgs_subtitle": return "PGS";
                case "subrip": case "srt": return "SRT";
                case "ass": return "ASS";
                case "ssa": return "SSA";
                case "dvd_subtitle": return "VobSub";
                case "mov_text": return "Text";
                case "webvtt": return "WebVTT";
            }
            if (c.StartsWith("pcm")) return "PCM";
            return c.ToUpperInvariant();
        }

        // ------------------------------------------------------------------ file list
        private static bool IsVideo(string path)
        {
            string ext = Path.GetExtension(path);
            foreach (string v in VideoExtensions)
                if (string.Equals(ext, v, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ------------------------------------------------------------------ Blu-ray / DVD
        // The folder that holds BDMV or VIDEO_TS (the BDMV / VIDEO_TS folder itself may be given), or null.
        private static string DiscRoot(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return null;
                string p = Path.GetFullPath(path);
                string leaf = Path.GetFileName(p.TrimEnd('\\'));
                if (string.Equals(leaf, "BDMV", StringComparison.OrdinalIgnoreCase) || string.Equals(leaf, "VIDEO_TS", StringComparison.OrdinalIgnoreCase))
                {
                    p = Path.GetDirectoryName(p.TrimEnd('\\'));
                    if (p == null) return null;
                }
                if (Directory.Exists(Path.Combine(p, Path.Combine("BDMV", "STREAM"))) || Directory.Exists(Path.Combine(p, "VIDEO_TS")))
                    return p.Length > 3 ? p.TrimEnd('\\') : p;
            }
            catch { }
            return null;
        }

        private static string DiscKind(string path)
        {
            if (File.Exists(path)) return "Disc image";
            return Directory.Exists(Path.Combine(path, "BDMV")) ? "Blu-ray" : "DVD";
        }

        // Name of the encoded file (without .mkv), the same rule Encode-Media.ps1 uses.
        private static string OutBase(string src)
        {
            if (!Directory.Exists(src)) return Path.GetFileNameWithoutExtension(src);
            string name = Path.GetFileName(src.TrimEnd('\\'));
            if (string.IsNullOrEmpty(name) || name.Contains(":"))
            {
                name = "";
                try { name = new DriveInfo(src.Substring(0, 1)).VolumeLabel; } catch { }
                if (string.IsNullOrEmpty(name)) name = "Disc";
            }
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        private static bool SourceExists(string src) { return File.Exists(src) || Directory.Exists(src); }

        private static bool IsDiscFolder(string src) { return Directory.Exists(src); }

        // Size of a file, or of the video on a disc (BDMV\STREAM or VIDEO_TS).
        private static long SizeOf(string src)
        {
            try
            {
                if (File.Exists(src)) return new FileInfo(src).Length;
                string d = Path.Combine(src, Path.Combine("BDMV", "STREAM"));
                if (!Directory.Exists(d)) d = Path.Combine(src, "VIDEO_TS");
                long total = 0;
                foreach (string f in Directory.GetFiles(d)) total += new FileInfo(f).Length;
                return total;
            }
            catch { return 0; }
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
            // folders added, with the movies that came from each (their subtitle files are offered afterwards)
            List<KeyValuePair<string, List<string>>> folders = new List<KeyValuePair<string, List<string>>>();
            foreach (string raw in paths)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                try
                {
                    if (Directory.Exists(raw))
                    {
                        string disc = DiscRoot(raw);
                        if (disc != null)
                        {
                            // a Blu-ray / DVD folder is one movie
                            if (AddOne(disc)) added++;
                            continue;
                        }
                        string[] inside = Directory.GetFiles(raw);
                        Array.Sort(inside, StringComparer.OrdinalIgnoreCase);
                        List<string> fromHere = new List<string>();
                        foreach (string f in inside)
                            if (IsVideo(f) && AddOne(f)) { added++; fromHere.Add(Path.GetFullPath(f)); }
                        if (fromHere.Count > 0) folders.Add(new KeyValuePair<string, List<string>>(raw, fromHere));
                        // disc folders one level down (a folder of movies, each a disc)
                        string[] subs = Directory.GetDirectories(raw);
                        Array.Sort(subs, StringComparer.OrdinalIgnoreCase);
                        foreach (string d in subs)
                        {
                            string sd = DiscRoot(d);
                            if (sd != null && AddOne(sd)) added++;
                        }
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
            if (folders.Count > 0) OfferFolderSubs(folders);
            return added;
        }

        // Subtitle files in an added folder (or its Subs / Subtitles folder): offered once for all the movies added.
        // A folder with one movie gives it every file; with several, a file goes to the movie whose name it starts with
        // (or whose name is its folder inside Subs). Each file gets the language from Settings, or the user is asked.
        private void OfferFolderSubs(List<KeyValuePair<string, List<string>>> folders)
        {
            List<KeyValuePair<string, string>> found = FindFolderSubs(folders);
            if (found.Count == 0) return;

            StringBuilder list = new StringBuilder();
            for (int i = 0; i < found.Count && i < 10; i++)
                list.Append("\n  ").Append(Path.GetFileName(found[i].Key)).Append("  >  ").Append(Path.GetFileNameWithoutExtension(found[i].Value));
            if (found.Count > 10) list.Append("\n  ... and ").Append(found.Count - 10).Append(" more");
            string how = defSubLang.Length > 0 ? "They get the language set in Settings (" + LangName(defSubLang) + ")."
                                               : "You'll be asked for the language of each file (no language is set in Settings).";
            DialogResult r = MessageBox.Show(this, (found.Count == 1 ? "A subtitle file was found" : found.Count + " subtitle files were found") +
                " next to the movies you added:" + list + "\n\nAdd " + (found.Count == 1 ? "it" : "them") + " to the movies? " + how,
                "Subtitle files", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r == DialogResult.Yes) AddFolderSubs(found);
        }

        // subtitle file -> movie, for the files of the added folders that aren't added yet
        private List<KeyValuePair<string, string>> FindFolderSubs(List<KeyValuePair<string, List<string>>> folders)
        {
            List<KeyValuePair<string, string>> found = new List<KeyValuePair<string, string>>();   // subtitle file, movie
            foreach (KeyValuePair<string, List<string>> fo in folders)
            {
                List<string> files = new List<string>();
                try
                {
                    files.AddRange(Directory.GetFiles(fo.Key));
                    foreach (string d in Directory.GetDirectories(fo.Key))
                    {
                        string n = Path.GetFileName(d).ToLowerInvariant();
                        if (n != "subs" && n != "sub" && n != "subtitles" && n != "subtitle") continue;
                        files.AddRange(Directory.GetFiles(d));
                        foreach (string dd in Directory.GetDirectories(d)) files.AddRange(Directory.GetFiles(dd));
                    }
                }
                catch { }
                files.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string f in files)
                {
                    if (Array.IndexOf(SubFileTypes, Path.GetExtension(f).ToLowerInvariant()) < 0) continue;
                    string movie = null;
                    if (fo.Value.Count == 1) movie = fo.Value[0];
                    else
                    {
                        string fname = Path.GetFileName(f), parent = Path.GetFileName(Path.GetDirectoryName(f));
                        int best = 0;
                        foreach (string m in fo.Value)
                        {
                            string b = Path.GetFileNameWithoutExtension(m);
                            bool match = fname.StartsWith(b, StringComparison.OrdinalIgnoreCase) || string.Equals(parent, b, StringComparison.OrdinalIgnoreCase);
                            if (match && b.Length > best) { best = b.Length; movie = m; }
                        }
                    }
                    FileTracks ft;
                    if (movie == null || !tracks.TryGetValue(movie, out ft)) continue;
                    bool have = false;
                    foreach (SubTrack x in ft.SubFiles) if (string.Equals(x.File, f, StringComparison.OrdinalIgnoreCase)) have = true;
                    if (!have) found.Add(new KeyValuePair<string, string>(f, movie));
                }
            }
            return found;
        }

        // Adds the subtitle files with the language from Settings, or asks for each (Cancel skips that file).
        private void AddFolderSubs(List<KeyValuePair<string, string>> found)
        {
            int n2 = 0;
            foreach (KeyValuePair<string, string> pr in found)
            {
                FileTracks ft;
                if (!tracks.TryGetValue(pr.Value, out ft)) continue;
                string lang; bool forced;
                GuessSubInfo(pr.Key, out lang, out forced);
                if (defSubLang.Length > 0) lang = defSubLang;
                else if (!AskSubInfo(Path.GetFileName(pr.Key) + "  >  " + Path.GetFileNameWithoutExtension(pr.Value), ref lang, ref forced)) continue;   // Cancel skips this file
                string ext = Path.GetExtension(pr.Key).ToLowerInvariant();
                SubTrack t = new SubTrack();
                t.File = pr.Key;
                t.Codec = ext == ".sup" ? "pgs" : ext.TrimStart('.');
                t.Language = lang;
                t.IsForced = forced;
                t.Keep = true;
                ft.SubFiles.Add(t);
                RefreshRow(ft);
                n2++;
            }
            ShowTracks();
            if (n2 > 0) SetStatus("Added " + (n2 == 1 ? "1 subtitle file" : n2 + " subtitle files") + " from the folder. Untick one or press Delete to leave it out.", false);
        }

        private bool AddOne(string path)
        {
            string full = Path.GetFullPath(path);
            if (known.ContainsKey(full)) return false;
            bool isDir = Directory.Exists(full);
            string parentDir = isDir ? (Path.GetDirectoryName(full.TrimEnd('\\')) ?? full) : Path.GetDirectoryName(full);
            ListViewItem item = new ListViewItem(isDir ? OutBase(full) + "  [" + DiscKind(full) + "]" : Path.GetFileName(full));
            fileSize[full] = SizeOf(full);
            item.SubItems.Add(FormatSize(fileSize[full]));
            item.SubItems.Add(QualityText(defaultQuality, bitrateKbps) + ResSuffix(DefaultRes()) + HdrSuffix(DefaultHdr()));
            item.SubItems.Add("reading...");
            item.SubItems.Add("reading...");
            item.SubItems.Add("");
            item.SubItems.Add(parentDir);
            fileQuality[full] = defaultQuality;
            fileRes[full] = DefaultRes();
            fileHdr[full] = DefaultHdr();
            fileKbps[full] = bitrateKbps;
            item.UseItemStyleForSubItems = false;   // lets the Status cell have its own colour
            item.Tag = full;
            lv.Items.Add(item);
            known[full] = true;
            lastInputDir = parentDir;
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
                dlg.Filter = "Video files and disc images|*.mkv;*.mp4;*.mov;*.m4v;*.avi;*.ts;*.m2ts;*.wmv;*.webm;*.iso|All files|*.*";
                if (lastInputDir.Length > 0 && Directory.Exists(lastInputDir)) dlg.InitialDirectory = lastInputDir;
                if (dlg.ShowDialog(this) == DialogResult.OK) AddPaths(dlg.FileNames);
            }
        }

        private void AddFolderDialog()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Add every video file in this folder (subfolders are not included), or a Blu-ray / DVD folder (holding BDMV or VIDEO_TS).";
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
                fileRes.Remove((string)it.Tag); fileHdr.Remove((string)it.Tag); fileDelete.Remove((string)it.Tag); fileReplace.Remove((string)it.Tag); fileTitle.Remove((string)it.Tag);
                fileKbps.Remove((string)it.Tag);
                fileSize.Remove((string)it.Tag); fileActual.Remove((string)it.Tag);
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
            fileRes.Clear(); fileHdr.Clear(); fileDelete.Clear(); fileReplace.Clear(); fileTitle.Clear();
            fileKbps.Clear();
            fileSize.Clear(); fileActual.Clear();
            UpdateTotals();
            ShowTracks();
            SyncQualityToSelection();
        }

        private void UpdateTotals()
        {
            long total = 0;
            foreach (ListViewItem it in lv.Items) total += SourceBytes((string)it.Tag);
            if (lv.Items.Count == 0) lblTotal.Text = "";
            else lblTotal.Text = lv.Items.Count + ", " + ShortSize(total);
            PlaceEmptyLabel();
            FitRowColumns();
            RefreshSizes();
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
                if (!SourceExists(src))
                {
                    MessageBox.Show(this, "This file no longer exists:\n\n" + src + "\n\nRemove it from the list.",
                        "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                FileTracks ft;
                tracks.TryGetValue(src, out ft);
                if (ft != null && ft.State == 0) reading++;
                else if (ft != null && ft.State == 1 && ft.Audio.Count > 0 && CountKept(ft, true) == 0) noAudio.Add(it.Text);
                string target = TargetOf(src, outDir);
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
            // "Delete the source files" as it is now is stored with each file being queued
            bool del = chkDelete.Checked;
            bool rep = chkReplace.Checked;
            if (rep)
            {
                DialogResult r = MessageBox.Show(this,
                    "Replace the original files is on: once the encode of each of the " + pick.Count + " file(s) you are queuing has been verified, " +
                    "the result is saved where the original is and the original is " + RemoveWords() + ".\n\nAre you sure?",
                    "Replace original files", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes) return;
            }
            else if (del)
            {
                DialogResult r = MessageBox.Show(this,
                    "Delete the source files is on, so the source of the " + pick.Count + " file(s) you are queuing will be " + RemoveWords() + " " +
                    "once its encode has been verified.\n\nAre you sure?",
                    "Delete source files", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes) return;
            }
            if (!IsRunning()) return;   // the run ended while a message was open: Start encodes them
            foreach (ListViewItem it in pick)
            {
                string src = (string)it.Tag;
                if (del) fileDelete.Add(src); else fileDelete.Remove(src);
                if (rep) fileReplace.Add(src); else fileReplace.Remove(src);
                SetRowStatus(src, StWaiting, QueuedNote(del && !IsDiscFolder(src), rep && !IsDiscFolder(src)));   // disc folders are never deleted
            }
            UpdateQueueButton();
            ShowTracks();
            int left = 0;
            foreach (ListViewItem it in lv.Items) if (IsPending((string)it.Tag)) left++;
            SetStatus(pick.Count + " file(s) added to the queue. They start when the current run ends, with the same output folder and options." +
                (left > 0 ? " " + left + " new file(s) are not queued yet." : ""), false);
        }

        // Replace the original needs Delete the source files: ticking Replace ticks Delete and locks it on.
        private void OnReplaceChanged()
        {
            if (chkReplace.Checked)
            {
                if (!chkDelete.Checked) { deleteByReplace = true; chkDelete.Checked = true; }
                chkDelete.Enabled = false;
            }
            else
            {
                chkDelete.Enabled = true;
                if (deleteByReplace) chkDelete.Checked = false;
                deleteByReplace = false;
            }
            if (IsRunning() && !loadingSettings)
                SetStatus(chkReplace.Checked
                    ? "Replace the original files is on for the movies you add to the queue from now on."
                    : "Replace the original files is off for the movies you add to the queue from now on.", false);
        }

        // Where the result of src will be saved: next to the original when replacing it (null when it takes the
        // original's own name, which is the replacement itself), else in the output folder.
        private string TargetOf(string src, string outDir)
        {
            string name = OutBase(src) + ".mkv";
            if (chkReplace.Checked && !IsDiscFolder(src))
            {
                string t = Path.Combine(Path.GetDirectoryName(src), name);
                return string.Equals(t, src, StringComparison.OrdinalIgnoreCase) ? null : t;
            }
            return Path.Combine(outDir, name);
        }

        private static string QueuedNote(bool del, bool rep)
        {
            return "Queued · next run" + (rep ? " · replace original" : del ? " · delete source" : "");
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

        // ---- Blu-ray / DVD titles
        private DiscTitle CurrentTitle(string path, FileTracks ft)
        {
            int t;
            fileTitle.TryGetValue(path, out t);
            foreach (DiscTitle d in ft.Titles) if (t > 0 ? d.Number == t : d.Main) return d;
            return ft.Titles.Count > 0 ? ft.Titles[0] : null;
        }

        private string TitleSpec(string src)
        {
            int t;
            return fileTitle.TryGetValue(src, out t) && t > 0 ? t.ToString() : "";
        }

        // Lets you pick another title of the selected disc; its tracks are then read again (the ticks start over).
        private void ChooseTitle()
        {
            FileTracks ft = SelectedTracks();
            if (ft == null || ft.Titles.Count < 2 || lv.SelectedItems.Count != 1) return;
            string path = (string)lv.SelectedItems[0].Tag;
            if (IsLocked(path)) return;
            DiscTitle cur = CurrentTitle(path, ft);

            Form dlg = ThemedDialog("Choose the title");
            TableLayoutPanel g = Grid(1, 3);
            g.Dock = DockStyle.Fill;
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dlg.Controls.Add(g);
            Label intro = new Label();
            intro.Text = "Titles of " + Path.GetFileNameWithoutExtension(lv.SelectedItems[0].Text) + ", longest first. The main title is picked automatically; choose another for an extended cut or an extra. Its tracks are read again.";
            intro.Tag = "muted";
            intro.AutoSize = true;
            intro.MaximumSize = new Size(S(440), 0);
            intro.Margin = new Padding(0, 0, 0, S(10));
            g.Controls.Add(intro, 0, 0);
            ChoiceList list = new ChoiceList();
            string[] texts = new string[ft.Titles.Count];
            string[] hints = new string[ft.Titles.Count];
            int sel = 0;
            for (int i = 0; i < ft.Titles.Count; i++)
            {
                DiscTitle d = ft.Titles[i];
                texts[i] = d.Number + ".  " + d.Label;
                hints[i] = (d.Main ? "main  ·  " : "") + (d.Bytes > 0 ? FormatSize(d.Bytes) : "");
                if (d == cur) sel = i;
            }
            list.SetItems(texts, hints);
            list.SelectedIndex = sel;
            list.Dock = DockStyle.Top;
            list.Margin = new Padding(0);
            Panel scroller = new Panel();
            scroller.Dock = DockStyle.Fill;
            scroller.AutoScroll = true;
            scroller.Margin = new Padding(0);
            scroller.Controls.Add(list);
            g.Controls.Add(scroller, 0, 1);
            FlatBtn ok = Btn("Use this title", null, BtnKind.Primary);
            FlatBtn cancel = Btn("Cancel", null, BtnKind.Secondary);
            ok.Click += delegate { dlg.DialogResult = DialogResult.OK; };
            cancel.Click += delegate { dlg.DialogResult = DialogResult.Cancel; };
            g.Controls.Add(DialogButtons(ok, cancel), 0, 2);
            dlg.CancelButton = cancel;
            dlg.ClientSize = new Size(S(500), Math.Min(S(150) + list.Height + intro.PreferredHeight, Screen.FromControl(this).WorkingArea.Height - S(80)));
            StyleTree(dlg, T.Back);
            using (dlg)
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
            }
            DiscTitle pick = ft.Titles[Math.Max(0, list.SelectedIndex)];
            if (pick == cur) return;
            if (pick.Main) fileTitle.Remove(path); else fileTitle[path] = pick.Number;
            ft.State = 0;
            ft.Audio = new List<AudioTrack>();
            ft.Subs = new List<SubTrack>();
            RefreshRow(ft);
            ft.Seconds = pick.Seconds;
            if (pick.Bytes > 0) { fileSize[path] = pick.Bytes; ft.Item.SubItems[1].Text = FormatSize(pick.Bytes); }
            UpdateTotals();
            ShowTracks();
            QueueProbe(path);
            SetStatus("Title " + pick.Number + " chosen. Reading its tracks…", false);
        }

        // A small modal window in the app's theme.
        private Form ThemedDialog(string text)
        {
            Form dlg = new Form();
            dlg.Text = text;
            dlg.Font = Font;
            dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
            dlg.MaximizeBox = false;
            dlg.MinimizeBox = false;
            dlg.ShowInTaskbar = false;
            dlg.ShowIcon = false;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.AutoScaleMode = AutoScaleMode.None;
            dlg.BackColor = T.Back;
            dlg.Padding = new Padding(S(16));
            dlg.HandleCreated += delegate
            {
                try
                {
                    int on = dark ? 1 : 0;
                    if (DwmSetWindowAttribute(dlg.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(dlg.Handle, 19, ref on, 4);
                    int caption = T.Back.R | (T.Back.G << 8) | (T.Back.B << 16);
                    DwmSetWindowAttribute(dlg.Handle, 35, ref caption, 4);
                }
                catch { }
            };
            return dlg;
        }

        private FlowLayoutPanel DialogButtons(FlatBtn primary, FlatBtn secondary)
        {
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.AutoSize = true;
            buttons.Dock = DockStyle.Fill;
            buttons.WrapContents = false;
            buttons.Margin = new Padding(0, S(12), 0, 0);
            primary.Size = new Size(Math.Max(primary.Width, S(96)), S(36));
            primary.Margin = new Padding(S(8), 0, 0, 0);
            buttons.Controls.Add(primary);
            if (secondary != null)
            {
                secondary.Size = new Size(Math.Max(secondary.Width, S(96)), S(36));
                secondary.Margin = new Padding(0);
                buttons.Controls.Add(secondary);
            }
            return buttons;
        }

        // ---- Recycle Bin (Settings): how removed originals are described
        private string RemoveWords() { return defRecycle ? "moved to the Recycle Bin" : "deleted PERMANENTLY (not moved to the Recycle Bin)"; }

        private string DeleteHint()
        {
            return (defRecycle ? "Originals go to the Recycle Bin (where it can take them; otherwise they are kept)" : "Permanent (no Recycle Bin)") +
                ", only after the encode is verified. Back to the Settings choice after each run. During a run they apply to the movies you add to the queue.";
        }

        private static string ScriptPath()
        {
            return Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), ScriptName);
        }

        // Same folder Encode-Media.ps1 writes to.
        private static string LogFolder()
        {
            string root = Environment.GetEnvironmentVariable("ENCODEMEDIA_DATA");   // testing, the same as Encode-Media.ps1
            if (string.IsNullOrEmpty(root)) root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EncodeMedia");
            return Path.Combine(root, "Logs");
        }

        private const int LogKeepDays = 30;

        // With "Delete old logs" on: the per-movie .log files not written to for LogKeepDays days are deleted, in the
        // background. encode_summary.csv (and any other file) is kept.
        private void DeleteOldLogs()
        {
            if (!defDeleteOldLogs) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                int n = 0;
                try
                {
                    string dir = LogFolder();
                    if (!Directory.Exists(dir)) return;
                    DateTime cut = DateTime.Now.AddDays(-LogKeepDays);
                    foreach (string f in Directory.GetFiles(dir, "*.log"))
                    {
                        try
                        {
                            if (!string.Equals(Path.GetExtension(f), ".log", StringComparison.OrdinalIgnoreCase)) continue;   // *.log also matches *.logx
                            if (File.GetLastWriteTime(f) >= cut) continue;
                            File.Delete(f);
                            n++;
                        }
                        catch { }   // in use or read-only: kept
                    }
                }
                catch { }
                if (n > 0)
                    try { BeginInvoke((MethodInvoker)delegate { AppendLog("Deleted " + n + " log file(s) older than " + LogKeepDays + " days."); }); } catch { }
            });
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
                MessageBox.Show(this, "The audio and subtitle tracks of " + reading + " file(s) are still being read. Wait a moment, check your track choices, and press Encode again.",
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
                if (!SourceExists(src))
                {
                    MessageBox.Show(this, "This file no longer exists:\n\n" + src + "\n\nRemove it from the list and try again.",
                        "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                string target = TargetOf(src, outDir);
                if (string.Equals(target, src, StringComparison.OrdinalIgnoreCase)) clash++;
                else if (File.Exists(target)) existing++;
                FileTracks ft;
                string aSpec = "", sSpec = "";
                string cSpec = "";
                if (tracks.TryGetValue(src, out ft) && ft.State == 1) { aSpec = AudioSpec(ft); sSpec = SubSpec(ft); cSpec = ConvertSpec(ft); }
                // path <TAB> audio <TAB> subtitles <TAB> audio to convert <TAB> quality preset
                paths.Add(src + "\t" + aSpec + "\t" + sSpec + "\t" + cSpec + "\t" + QualitySpecOf(src) + "\t" + ResolutionKeys[ResOf(src)] + "\t" + (chkDelete.Checked ? "delete" : "keep") + "\t" + (chkReplace.Checked ? "replace" : "") + "\t" + TitleSpec(src) + "\t" + SubFileSpec(ft) + "\t" + HdrKeys[HdrOf(src)]);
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
            if (chkReplace.Checked)
            {
                DialogResult r = MessageBox.Show(this,
                    "Replace the original files is on: once each encode has been verified (same video length), the result is saved where the original is " +
                    "(as <name>.mkv) and the original is " + RemoveWords() + ". If it can't be verified, the original is kept " +
                    "and the result goes to the output folder. Blu-ray / DVD folders are never replaced or deleted.\n\nAre you sure?",
                    "Replace original files", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes) return;
            }
            else if (chkDelete.Checked)
            {
                DialogResult r = MessageBox.Show(this,
                    "Each source file will be " + RemoveWords() + " once its encode has been verified.\n\n" +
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
            args.Append(" -Hdr ").Append(HdrRunKeys[DefaultHdr()]);
            args.Append(" -Encoder ").Append(EncoderKeys[Math.Max(0, cmbEncoder.SelectedIndex)]);
            if (!chkDelete.Checked) args.Append(" -KeepSource");
            if (defRecycle) args.Append(" -RecycleSource");
            if (!defCrop) args.Append(" -NoCrop");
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
            if (defAlwaysLog) ShowLog(true);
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
                StartLimit(p);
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
            bool same = cell.Text == text;
            cell.Text = text;
            cell.ForeColor = StatusColor(st);
            if (st == StRunning) lv.Invalidate(it.Bounds);   // progress: only this row
            else RefreshSizes();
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
                if (!SourceExists(src)) { cntFail++; SetRowStatus(src, StFailed, "Failed: the file no longer exists"); continue; }
                FileTracks ft;
                tracks.TryGetValue(src, out ft);
                // changed after it was queued (audio unticked): back to "not queued" until it is checked again
                if (ft != null && ft.State == 1 && ft.Audio.Count > 0 && CountKept(ft, true) == 0) { SetRowStatus(src, StPending, "New · not queued"); continue; }
                string aSpec = "", sSpec = "", cSpec = "";
                if (ft != null && ft.State == 1) { aSpec = AudioSpec(ft); sSpec = SubSpec(ft); cSpec = ConvertSpec(ft); }
                queued.Add(src);
                paths.Add(src + "\t" + aSpec + "\t" + sSpec + "\t" + cSpec + "\t" + QualitySpecOf(src) + "\t" + ResolutionKeys[ResOf(src)] + "\t" + (fileDelete.Contains(src) ? "delete" : "keep") + "\t" + (fileReplace.Contains(src) ? "replace" : "") + "\t" + TitleSpec(src) + "\t" + SubFileSpec(ft) + "\t" + HdrKeys[HdrOf(src)]);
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

        private double runPct = -1;   // progress of the movie being encoded (-1 = not known)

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
                runPct = -1;
                lblNow.Text = "Encoding " + f[1] + " of " + f[2] + "  ·  " + Path.GetFileNameWithoutExtension(currentPath);
                lblDetail.Text = "";
                SetRowStatus(currentPath, StRunning, "Starting...");
            }
            else if (kind == "STEP")
            {
                string[] f = body.Split(new char[] { '|' }, 2);
                lblStep.Text = f.Length > 1 ? f[1] : "";
                gpuStep = lblStep.Text.IndexOf("Encoding video (", StringComparison.Ordinal) >= 0 && lblStep.Text.IndexOf("CPU x265", StringComparison.Ordinal) < 0;
                pbFile.Style = ProgressBarStyle.Marquee;
                lblPct.Text = "";
                lblDetail.Text = "";
                runPct = -1;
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
                    runPct = pct;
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
                if (f[1] == "ok")
                {
                    // "24.60 GB -> 6.61 GB (-73%), 0:41:00": the real size after encoding
                    int arrow = summary.IndexOf(" -> ");
                    int paren = arrow > 0 ? summary.IndexOf(" (", arrow) : -1;
                    if (paren > arrow)
                    {
                        long outBytes = ParseSize(summary.Substring(arrow + 4, paren - arrow - 4));
                        string key = RowOf(f[2]) != null ? (string)RowOf(f[2]).Tag : f[2];
                        if (outBytes >= 0) fileActual[key] = outBytes;
                    }
                    cntOk++;
                    SetRowStatus(f[2], StDone, "Done: " + summary);
                }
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
            if (paused) { SuspendTree(false); paused = false; }   // a paused encode is resumed first, so it can be ended normally
            StopThrottle();
            UpdatePauseButton();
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
            StopLimit();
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
            runFiles.Clear(); fileDelete.Clear(); fileReplace.Clear();
            SetBusy(false);
            UpdateTotals();
            Text = "cVa Encoder for Plex " + Program.VersionText();
            pbFile.Style = ProgressBarStyle.Continuous;
            lblDetail.Text = "";

            string counts = "Encoded " + cntOk + ", skipped " + cntSkip + ", failed " + cntFail + ".";
            if (notStarted > 0 && !wasCancelled) counts += "\n" + notStarted + " queued file(s) were not started (no audio track ticked). Check them and press Encode.";
            if (notQueued > 0) counts += "\n" + notQueued + " file(s) added during the run were not added to the queue. They are still in the list: press Encode to encode them.";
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
                FinishNotice("Encoding finished.", counts, false);
            }
            else
            {
                lblNow.Text = "Finished with problems";
                lblStep.Text = counts;
                ShowLog(true);
                string why = lastError != null ? lastError : "At least one file failed.";
                SetStatus(why, true);
                FinishNotice(why, counts + "\n\nThe details are in the log shown above and in the log files (log button at the top).", true);
            }
            Activate();
        }

        // ---- the end of the queue: a Windows notification, then the summary or the chosen Sleep / Shut down
        private NotifyIcon notifier;

        private void Notify(string title, string text)
        {
            try
            {
                if (notifier == null)
                {
                    notifier = new NotifyIcon();
                    notifier.Icon = Icon ?? SystemIcons.Application;
                    notifier.Text = "cVa Encoder for Plex";
                    notifier.BalloonTipClicked += delegate { if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); };
                }
                notifier.Visible = true;
                notifier.ShowBalloonTip(15000, title, text.Length > 240 ? text.Substring(0, 240) + "…" : text, ToolTipIcon.Info);
                System.Windows.Forms.Timer hide = new System.Windows.Forms.Timer();
                hide.Interval = 60000;
                hide.Tick += delegate { hide.Stop(); hide.Dispose(); if (notifier != null) notifier.Visible = false; };
                hide.Start();
            }
            catch { }
        }

        private void FinishNotice(string headline, string details, bool problem)
        {
            int action = cmbWhenDone.SelectedIndex;
            // the notification only matters when the window isn't in front (or the PC is about to sleep / shut down)
            if (action > 0 || !ContainsFocus || WindowState == FormWindowState.Minimized)
                Notify(problem ? "Encoding finished with problems" : "Encoding finished", headline + " " + details.Split('\n')[0]);
            if (action > 0)
            {
                cmbWhenDone.SelectedIndex = 0;   // used once
                if (PowerCountdown(action)) return;
            }
            MessageBox.Show(this, headline + "\n\n" + details, "cVa Encoder for Plex", MessageBoxButtons.OK, problem ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        // A 60-second countdown with Cancel; true when the PC was put to sleep / shut down.
        private bool PowerCountdown(int action)
        {
            bool test = Environment.GetEnvironmentVariable("ENCODEMEDIA_TEST_POWER") == "1";   // testing: no real sleep / shut down
            string verb = action == 1 ? "sleep" : "shut down";
            int left = test ? 3 : 60;
            Form dlg = ThemedDialog("cVa Encoder for Plex");
            TableLayoutPanel g = Grid(1, 2);
            g.Dock = DockStyle.Fill;
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dlg.Controls.Add(g);
            Label msg = new Label();
            msg.AutoSize = true;
            msg.MaximumSize = new Size(S(400), 0);
            g.Controls.Add(msg, 0, 0);
            FlatBtn now = Btn(action == 1 ? "Sleep now" : "Shut down now", null, BtnKind.Primary);
            FlatBtn cancel = Btn("Cancel", null, BtnKind.Secondary);
            now.Click += delegate { dlg.DialogResult = DialogResult.OK; };
            cancel.Click += delegate { dlg.DialogResult = DialogResult.Cancel; };
            g.Controls.Add(DialogButtons(now, cancel), 0, 1);
            dlg.CancelButton = cancel;
            MethodInvoker setText = delegate
            {
                msg.Text = "Encoding finished. The PC will " + verb + " in " + left + " second" + (left == 1 ? "" : "s") + ".\n\nPress Cancel to stay on.";
            };
            setText();
            System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
            tick.Interval = 1000;
            tick.Tick += delegate { left--; if (left <= 0) { tick.Stop(); dlg.DialogResult = DialogResult.OK; } else setText(); };
            dlg.ClientSize = new Size(S(440), S(170));
            StyleTree(dlg, T.Back);
            DialogResult r;
            using (dlg)
            {
                tick.Start();
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                r = dlg.ShowDialog(this);
                tick.Stop();
                tick.Dispose();
            }
            if (r != DialogResult.OK) { SetStatus("The " + verb + " was cancelled.", false); return false; }
            SaveSettings();
            if (test) { SetStatus("[test] the PC would " + verb + " now.", false); return true; }
            try
            {
                if (action == 1) Application.SetSuspendState(PowerState.Suspend, false, false);
                else
                {
                    ProcessStartInfo psi = new ProcessStartInfo("shutdown.exe", "/s /t 0");
                    psi.CreateNoWindow = true;
                    psi.UseShellExecute = false;
                    Process.Start(psi);
                }
                return true;
            }
            catch (Exception ex)
            {
                SetStatus("Could not " + verb + " the PC: " + ex.Message, true);
                return false;
            }
        }

        // ---- update check: asks GitHub for the latest release (only when switched on in Settings, or with Check now)
        private const string ReleasesApi = "https://api.github.com/repos/djaycva/cVa-Encoder-for-Plex/releases/latest";
        private const string ReleasesPage = "https://github.com/djaycva/cVa-Encoder-for-Plex/releases/latest";

        private void CheckForUpdates(bool manual)
        {
            Thread t = new Thread(delegate()
            {
                string tag = null, url = null, error = null;
                try
                {
                    ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ReleasesApi);
                    req.UserAgent = "cVa-Encoder-for-Plex/" + Program.VersionText();
                    req.Accept = "application/vnd.github+json";
                    req.Timeout = 15000;
                    req.ReadWriteTimeout = 15000;
                    using (WebResponse resp = req.GetResponse())
                    using (StreamReader rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string json = rd.ReadToEnd();
                        Match m = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?([0-9][0-9.]*)\"");
                        if (m.Success) tag = m.Groups[1].Value;
                        Match u = Regex.Match(json, "\"html_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+/releases/tag/[^\"]+)\"");
                        if (u.Success) url = u.Groups[1].Value;
                    }
                    if (tag == null) error = "the answer from GitHub had no version";
                }
                catch (Exception ex) { error = ex.Message; }
                try { BeginInvoke(new MethodInvoker(delegate { OnUpdateChecked(tag, url, error, manual); })); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OnUpdateChecked(string tag, string url, string error, bool manual)
        {
            if (error != null)
            {
                if (manual) MessageBox.Show(this, "Could not check for updates:\n\n" + error, "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Version latest, mine = Assembly.GetExecutingAssembly().GetName().Version;
            if (!Version.TryParse(tag.Split('.').Length == 2 ? tag + ".0" : tag, out latest)) return;
            Version mine3 = new Version(mine.Major, mine.Minor, Math.Max(0, mine.Build));
            Version latest3 = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
            if (latest3 > mine3)
            {
                updateUrl = url ?? ReleasesPage;
                btnUpdate.Text = "Version " + tag + " available";
                btnUpdate.Width = TextRenderer.MeasureText(btnUpdate.Text, btnUpdate.Font).Width + S(28);
                btnUpdate.Visible = true;
                tips.SetToolTip(btnUpdate, "Open the download page of version " + tag);
                if (manual)
                {
                    DialogResult r = MessageBox.Show(this, "Version " + tag + " is available (you have " + Program.VersionText() + ").\n\nOpen the download page?",
                        "cVa Encoder for Plex", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (r == DialogResult.Yes) OpenUpdatePage();
                }
                else SetStatus("Version " + tag + " is available: click the button at the top right to download it.", false);
            }
            else if (manual)
                MessageBox.Show(this, "You have the latest version (" + Program.VersionText() + ").", "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OpenUpdatePage()
        {
            try { Process.Start(updateUrl ?? ReleasesPage); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "cVa Encoder for Plex", MessageBoxButtons.OK, MessageBoxIcon.Error); }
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
            btnStart.Text = busy ? "Add to queue" : "Encode";
            btnStart.Glyph = busy ? Glyph.Add : null;
            btnStart.Width = Math.Max(btnStart.PreferredWidth(), S(160));
            tips.SetToolTip(btnStart, busy ? "Queue the new files (the selected ones, or all new ones) for the next run" : "");
            btnStart.Enabled = !busy;
            if (busy) UpdateQueueButton();
            btnStart.Invalidate();
            btnCancel.Enabled = busy;
            if (!busy) paused = false;
            KeepAwake(busy && !paused);
            UpdatePauseButton();
            txtOut.Enabled = !busy;
            chkDelete.Enabled = !chkReplace.Checked;   // during a run it applies to the files added to the queue (see AddToQueue)
            chkTags.Enabled = !busy;
            cmbEncoder.Enabled = !busy;   // one encoder per run (movies added to the queue use the same one)
            chkChapters.Enabled = !busy;
            chkCover.Enabled = !busy;
            chkNames.Enabled = !busy;
            ShowTracks();
            if (!busy)
            {
                // never carried over to the next run: back to the Settings choice
                chkReplace.Checked = false;
                chkDelete.Checked = false;
                chkReplace.Checked = defReplace;
            }
            RefreshSizes();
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
                StopLimit();
                CleanUpAfterCancel();
            }
            if (usageTimer != null) usageTimer.Dispose();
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
            public int Out;   // 0 = copy, 1 = E-AC-3, 2 = AAC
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
            public string File;   // a subtitle file added to the movie (null = a track of the movie itself)
        }

        // The tracks of one file in the list. State: 0 = being read, 1 = ready, 2 = could not be read (all tracks are kept).
        private sealed class FileTracks
        {
            public int State;
            public string Error = "";
            public ListViewItem Item;
            public List<AudioTrack> Audio = new List<AudioTrack>();
            public List<SubTrack> Subs = new List<SubTrack>();
            public List<SubTrack> SubFiles = new List<SubTrack>();   // subtitle files added by the user (kept when tracks are read again)
            public List<DiscTitle> Titles = new List<DiscTitle>();   // Blu-ray / DVD only
            public int Seconds;   // length of the film (of the chosen title on a disc), 0 = unknown
        }

        private sealed class DiscTitle
        {
            public int Number;
            public string Label = "";
            public int Seconds;
            public long Bytes;
            public bool Main;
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

        // Converting is only worth it when the track is not already in that format with 6 channels or fewer.
        private static bool CanConvert(AudioTrack t, int mode)
        {
            if (mode <= 0) return false;
            return !(string.Equals(t.Codec, AudioOutKeys[mode], StringComparison.OrdinalIgnoreCase) && t.Channels <= 6);
        }

        private static bool Converted(AudioTrack t) { return t.Out > 0 && CanConvert(t, t.Out); }

        private static string OutputText(AudioTrack t)
        {
            if (!Converted(t)) return "copy";
            return AudioOutNames[t.Out] + " " + (t.Channels >= 6 ? "5.1" : ChannelText(t.Channels));   // 7.1 is downmixed to 5.1
        }

        // The Settings default for a new track. E-AC-3 leaves AC-3 alone (it gains nothing); AAC converts everything that isn't AAC.
        private int DefaultOut(AudioTrack t)
        {
            if (defAudioOut == 1 && string.Equals(t.Codec, "ac3", StringComparison.OrdinalIgnoreCase)) return 0;
            return CanConvert(t, defAudioOut) ? defAudioOut : 0;
        }

        // The kept audio tracks that are converted, e.g. "1:aac,3:eac3" ("" = none).
        private static string ConvertSpec(FileTracks ft)
        {
            if (ft == null || ft.State != 1) return "";
            List<string> nums = new List<string>();
            foreach (AudioTrack t in ft.Audio) if (t.Keep && Converted(t)) nums.Add(t.Number + ":" + AudioOutKeys[t.Out]);
            return string.Join(",", nums.ToArray());
        }

        // The ticked subtitle files: "path*language*forced|..." ("" = none).
        private static string SubFileSpec(FileTracks ft)
        {
            if (ft == null) return "";
            List<string> list = new List<string>();
            foreach (SubTrack t in ft.SubFiles) if (t.Keep) list.Add(t.File + "*" + LangOf(t.Language) + "*" + (t.IsForced ? "1" : "0"));
            return string.Join("|", list.ToArray());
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
            else { foreach (SubTrack t in ft.Subs) if (t.Keep) n++; foreach (SubTrack t in ft.SubFiles) if (t.Keep) n++; }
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
                int nE = 0, nA = 0;
                foreach (AudioTrack t in ft.Audio) if (t.Keep && Converted(t)) { if (t.Out == 1) nE++; else nA++; }
                string conv = (nE > 0 ? ", " + nE + " E-AC-3" : "") + (nA > 0 ? ", " + nA + " AAC" : "");
                ft.Item.SubItems[ColAudio].Text = CountKept(ft, true) + " of " + ft.Audio.Count + conv;
                int nSubs = ft.Subs.Count + ft.SubFiles.Count;
                ft.Item.SubItems[ColSubs].Text = nSubs == 0 ? "none" : CountKept(ft, false) + " of " + nSubs;
            }
            if (ft == SelectedTracks()) UpdateTrackCounts(ft);
            RefreshSizes();
        }

        // "2 of 3 kept" above the track lists
        private void UpdateTrackCounts(FileTracks ft)
        {
            if (lblAudioCount == null) return;
            bool ready = ft != null && ft.State == 1;
            lblAudioCount.Text = ready && ft.Audio.Count > 0 ? CountKept(ft, true) + " of " + ft.Audio.Count + " kept" : "";
            int nSubs = ready ? ft.Subs.Count + ft.SubFiles.Count : 0;
            lblSubsCount.Text = nSubs > 0 ? CountKept(ft, false) + " of " + nSubs + " kept" : "";
        }

        // the name in the list without the "[Blu-ray]" note or the extension
        private static string MovieName(ListViewItem it)
        {
            string name = it.Text;
            int k = name.LastIndexOf("  [");
            if (k > 0 && name.EndsWith("]")) return name.Substring(0, k);
            return Path.GetFileNameWithoutExtension(name);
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
            lblTracksFile.Text = lv.SelectedItems.Count == 1 ? "of " + MovieName(lv.SelectedItems[0]) : "";
            bool hasTitles = ft != null && ft.Titles.Count > 1 && lv.SelectedItems.Count == 1;
            if (btnTitle.Visible != hasTitles) btnTitle.Visible = hasTitles;
            if (hasTitles)
            {
                DiscTitle cur = CurrentTitle((string)lv.SelectedItems[0].Tag, ft);
                if (cur != null) lblTracksFile.Text += ", title " + cur.Number + " of " + ft.Titles.Count + (cur.Main ? " (main)" : "");
                btnTitle.Enabled = ft.State != 0 && !IsLocked((string)lv.SelectedItems[0].Tag);
            }
            if (lv.SelectedItems.Count == 0)
                lblTracks.Text = lv.Items.Count == 0 ? "The audio and subtitle tracks of the selected movie show here." : "Select a movie to choose which audio and subtitle tracks to keep.";
            else if (lv.SelectedItems.Count > 1)
                lblTracks.Text = "Select a single movie to see and change its tracks.";
            else if (ft == null || ft.State == 0)
                lblTracks.Text = "Reading the tracks…";
            else if (ft.State == 2)
                lblTracks.Text = "Couldn't read the tracks (" + ft.Error + "). All of them will be kept.";
            else
            {
                ready = true;
                lblTracks.Text = "Tick the tracks to keep; unticked tracks are left out. Click a track's name to highlight it and choose its audio output.";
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
                for (int i = 0; i < ft.SubFiles.Count; i++)
                {
                    SubTrack t = ft.SubFiles[i];
                    ListViewItem it = new ListViewItem("+");   // an added file (the Flags column says "file")
                    it.SubItems.Add(t.Codec);
                    it.SubItems.Add(LangOf(t.Language));
                    it.SubItems.Add(t.IsForced ? "file, forced" : "file");
                    it.SubItems.Add(Path.GetFileName(t.File));
                    it.Tag = t;
                    it.Checked = t.Keep;
                    lvSubs.Items.Add(it);
                }
            }
            lblAudio.Text = "Audio";
            lblSubs.Text = ready && ft.Subs.Count + ft.SubFiles.Count == 0 ? "Subtitles: none in this movie" : "Subtitles";
            if (ready && ft.Audio.Count == 0) lblTracksFile.Text += " (none in this movie)";
            UpdateTrackCounts(ready ? ft : null);
            FitRowColumns();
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
            UpdateAllButtons();
            lvAudio.Invalidate();
            lvSubs.Invalidate();
            UpdateAudioOut();
        }

        // The Copy / E-AC-3 / AAC selector shows the output of the highlighted audio tracks (none lit when they differ).
        private void UpdateAudioOut()
        {
            cmbAudioOut.Enabled = tracksEditable && lvAudio.SelectedItems.Count > 0;
            btnAddSub.Enabled = tracksEditable;
            int common = -1;
            foreach (ListViewItem it in lvAudio.SelectedItems)
            {
                AudioTrack t = it.Tag as AudioTrack;
                if (t == null) continue;
                int o = Converted(t) ? t.Out : 0;
                if (common == -1) common = o;
                else if (common != o) { common = -2; break; }
            }
            settingAudioOut = true;
            cmbAudioOut.SelectedIndex = Math.Max(-1, common);
            settingAudioOut = false;
        }

        // Sets the output of the highlighted audio tracks: copy, or E-AC-3 / AAC (at most 5.1: 7.1 is downmixed, stereo stays stereo).
        private void SetAudioOut(int mode)
        {
            FileTracks ft = SelectedTracks();
            if (ft == null || mode < 0 || !tracksEditable) return;
            int same = 0;
            foreach (ListViewItem it in lvAudio.SelectedItems)
            {
                AudioTrack t = it.Tag as AudioTrack;
                if (t == null) continue;
                if (mode > 0 && !CanConvert(t, mode)) { t.Out = 0; same++; }
                else t.Out = mode;
                it.SubItems[4].Text = OutputText(t);
            }
            if (same > 0) SetStatus((same == 1 ? "That track is" : same + " tracks are") + " already " + AudioOutNames[mode] + " (5.1 or less), so copied as " + (same == 1 ? "it is." : "they are."), false);
            RefreshRow(ft);
            UpdateAudioOut();
        }

        // ---- subtitle files added to a movie
        private static readonly string[] SubFileTypes = { ".srt", ".ass", ".ssa", ".sup" };
        // ISO 639-2/B codes (used in file names) that differ from the 639-2/T codes Windows knows
        private static readonly string[,] BibCodes = { { "ger", "de" }, { "fre", "fr" }, { "chi", "zh" }, { "dut", "nl" }, { "cze", "cs" }, { "gre", "el" },
            { "per", "fa" }, { "rum", "ro" }, { "slo", "sk" }, { "alb", "sq" }, { "arm", "hy" }, { "baq", "eu" }, { "bur", "my" }, { "geo", "ka" },
            { "ice", "is" }, { "mac", "mk" }, { "may", "ms" }, { "wel", "cy" }, { "tib", "bo" }, { "mao", "mi" } };

        // A language code or name ("en", "eng", "ger", "English", "Deutsch") as a code MKVToolNix accepts; null if unknown.
        private static string NormalizeLang(string s)
        {
            if (s == null) return null;
            s = s.Trim();
            if (s.Length == 0) return null;
            if (s.Equals("und", StringComparison.OrdinalIgnoreCase)) return "und";
            int dash = s.IndexOfAny(new char[] { '-', '_' });
            if (dash == 2 || dash == 3) s = s.Substring(0, dash);   // pt-BR, zh_TW: the language part
            for (int i = 0; i < BibCodes.GetLength(0); i++) if (s.Equals(BibCodes[i, 0], StringComparison.OrdinalIgnoreCase)) return BibCodes[i, 1];
            foreach (System.Globalization.CultureInfo c in System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.NeutralCultures))
            {
                if (c.TwoLetterISOLanguageName.Length != 2 || c.Name.Length == 0) continue;
                if (s.Equals(c.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase) || s.Equals(c.ThreeLetterISOLanguageName, StringComparison.OrdinalIgnoreCase) ||
                    s.Equals(c.EnglishName, StringComparison.OrdinalIgnoreCase) || s.Equals(c.NativeName, StringComparison.OrdinalIgnoreCase))
                    return c.TwoLetterISOLanguageName;
            }
            return null;
        }

        // Language and "forced" from a name such as "Film (2012).en.forced.srt" (the parts after the first dot).
        private static void GuessSubInfo(string file, out string lang, out bool forced)
        {
            lang = ""; forced = false;
            string[] parts = Path.GetFileNameWithoutExtension(file).Split('.');
            for (int i = parts.Length - 1; i >= 1; i--)
            {
                string p = parts[i].Trim();
                if (p.Equals("forced", StringComparison.OrdinalIgnoreCase)) { forced = true; continue; }
                if (lang.Length == 0) { string l = NormalizeLang(p); if (l != null && l != "und") lang = l; }
            }
        }

        private void AddSubtitleFile()
        {
            FileTracks ft = SelectedTracks();
            if (ft == null || !tracksEditable) return;
            string movie = (string)lv.SelectedItems[0].Tag;
            string file;
            using (OpenFileDialog od = new OpenFileDialog())
            {
                od.Title = "Add a subtitle file to " + Path.GetFileNameWithoutExtension(lv.SelectedItems[0].Text);
                od.Filter = "Subtitle files (*.srt;*.ass;*.ssa;*.sup)|*.srt;*.ass;*.ssa;*.sup|All files (*.*)|*.*";
                try { od.InitialDirectory = Directory.Exists(movie) ? movie : Path.GetDirectoryName(movie); } catch { }
                if (od.ShowDialog(this) != DialogResult.OK) return;
                file = od.FileName;
            }
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (Array.IndexOf(SubFileTypes, ext) < 0)
            {
                MessageBox.Show(this, "Choose a subtitle file: .srt, .ass, .ssa or .sup.", "Add subtitle file", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            foreach (SubTrack x in ft.SubFiles)
                if (string.Equals(x.File, file, StringComparison.OrdinalIgnoreCase)) { SetStatus("That subtitle file is already added.", false); return; }
            string lang; bool forced;
            GuessSubInfo(file, out lang, out forced);
            if (defSubLang.Length > 0) lang = defSubLang;   // Settings: every added file gets this language
            else if (!AskSubInfo(Path.GetFileName(file), ref lang, ref forced)) return;
            SubTrack t = new SubTrack();
            t.File = file;
            t.Codec = ext == ".sup" ? "pgs" : ext.TrimStart('.');
            t.Language = lang;
            t.IsForced = forced;
            t.Keep = true;
            ft.SubFiles.Add(t);
            ShowTracks();
            RefreshRow(ft);
            SetStatus("Subtitle file added: " + Path.GetFileName(file) + (lang.Length > 0 ? " (" + LangName(lang) + ")" : "") + ". Untick it or press Delete to leave it out.", false);
        }

        // Asks for the language and the forced flag of a subtitle file.
        private bool AskSubInfo(string name, ref string lang, ref bool forced)
        {
            Form dlg = ThemedDialog("Add subtitle file");
            TableLayoutPanel g = Grid(1, 0);
            g.Dock = DockStyle.Fill;
            dlg.Controls.Add(g);
            Label intro = new Label();
            intro.Text = name;
            intro.AutoSize = true;
            intro.MaximumSize = new Size(S(380), 0);
            intro.Margin = new Padding(0, 0, 0, S(4));
            g.Controls.Add(intro);
            g.Controls.Add(SectionLabel("Language"));
            FieldBox fb = new FieldBox();
            fb.Dock = DockStyle.Fill;
            fb.Height = S(38);
            fb.Margin = new Padding(0);
            fb.Padding = new Padding(S(10), S(4), S(10), S(4));
            TextBox tl = new TextBox();
            tl.BorderStyle = BorderStyle.None;
            tl.Dock = DockStyle.Fill;
            tl.Text = lang;
            fb.Controls.Add(tl);
            g.Controls.Add(fb);
            Label hint = new Label();
            hint.Text = "A code or name, such as en, eng or English. Leave empty if unknown.";
            hint.Tag = "faint";
            hint.AutoSize = true;
            hint.MaximumSize = new Size(S(380), 0);
            hint.Margin = new Padding(0, S(4), 0, S(8));
            g.Controls.Add(hint);
            ToggleSwitch tf = Toggle("Forced (shown only for foreign-language parts)");
            tf.Checked = forced;
            g.Controls.Add(tf);
            FlatBtn ok = Btn("Add", null, BtnKind.Primary);
            FlatBtn cancel = Btn("Cancel", null, BtnKind.Secondary);
            string picked = lang;
            ok.Click += delegate
            {
                string l = NormalizeLang(tl.Text);
                if (tl.Text.Trim().Length > 0 && l == null)
                {
                    MessageBox.Show(dlg, "\"" + tl.Text.Trim() + "\" isn't a language code or name I know. Try a code such as en, fr or deu, or leave it empty.", "Add subtitle file", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    tl.Focus();
                    return;
                }
                picked = l ?? "";
                dlg.DialogResult = DialogResult.OK;
            };
            cancel.Click += delegate { dlg.DialogResult = DialogResult.Cancel; };
            g.Controls.Add(DialogButtons(ok, cancel));
            dlg.CancelButton = cancel;
            dlg.ClientSize = new Size(S(420), g.GetPreferredSize(new Size(S(388), 0)).Height + dlg.Padding.Vertical + S(8));
            StyleTree(dlg, T.Back);
            using (dlg)
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return false;
            }
            lang = picked;
            forced = tf.Checked;
            return true;
        }

        // Delete key in the subtitle list: removes the highlighted subtitle files (tracks of the movie itself stay).
        private void RemoveSubFiles()
        {
            FileTracks ft = SelectedTracks();
            if (ft == null || !tracksEditable) return;
            bool any = false;
            foreach (ListViewItem it in lvSubs.SelectedItems)
            {
                SubTrack t = it.Tag as SubTrack;
                if (t != null && t.File != null) { ft.SubFiles.Remove(t); any = true; }
            }
            if (!any) return;
            ShowTracks();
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
            UpdateAllButtons();
        }

        // "Select all" ticks every track of the list; when all are ticked already it reads "Clear all" and unticks them.
        private void TickAll(ListView list)
        {
            if (!tracksEditable || list.Items.Count == 0) return;
            bool all = true;
            foreach (ListViewItem it in list.Items) if (!it.Checked) { all = false; break; }
            list.BeginUpdate();
            try { foreach (ListViewItem it in list.Items) it.Checked = !all; }
            finally { list.EndUpdate(); }
            UpdateAllButtons();
        }

        private void UpdateAllButtons()
        {
            if (btnAllAudio == null) return;
            UpdateAllButton(btnAllAudio, lvAudio);
            UpdateAllButton(btnAllSubs, lvSubs);
        }

        private void UpdateAllButton(FlatBtn b, ListView list)
        {
            bool all = list.Items.Count > 0;
            foreach (ListViewItem it in list.Items) if (!it.Checked) { all = false; break; }
            string text = all ? "Clear all" : "Select all";
            if (b.Text != text) { b.Text = text; b.Invalidate(); }
            b.Enabled = tracksEditable && list.Items.Count > 0;
        }

        private void OnSubChecked(object sender, ItemCheckedEventArgs e)
        {
            if (showing) return;
            FileTracks ft = SelectedTracks();
            SubTrack t = e.Item.Tag as SubTrack;
            if (ft == null || t == null) return;
            t.Keep = e.Item.Checked;
            RefreshRow(ft);
            UpdateAllButtons();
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
            it.SubItems[ColQuality].Text = QualityText(q, KbpsOf(path)) + ResSuffix(ResOf(path)) + HdrSuffix(HdrOf(path));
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
            RefreshSizes();
            SaveSettings();
        }

        // ---- resolution per file, set like the quality: the selected files, or all files when none is selected.
        // During a run the files in the running encode keep theirs; new and queued files can still be changed.
        private int DefaultRes() { return Math.Max(0, cmbResolution.SelectedIndex); }

        private int ResOf(string path)
        {
            int r;
            return fileRes.TryGetValue(path, out r) ? r : DefaultRes();
        }

        // shown after the quality in the Quality column when it isn't the usual 1080p
        private static string ResSuffix(int r) { return r == 0 ? "" : " · " + ResolutionKeys[r]; }

        private void OnResolutionChosen()
        {
            if (syncingQuality || loadingSettings) return;
            int r = DefaultRes();
            int n = 0;
            bool sel = lv.SelectedItems.Count > 0;
            foreach (ListViewItem it in (sel ? (System.Collections.IEnumerable)lv.SelectedItems : lv.Items))
            {
                string path = (string)it.Tag;
                if (IsLocked(path)) continue;
                fileRes[path] = r;
                it.SubItems[ColQuality].Text = QualityText(QualityOf(path), KbpsOf(path)) + ResSuffix(r) + HdrSuffix(HdrOf(path));
                n++;
            }
            if (n > 0) SetStatus("Resolution " + ResolutionKeys[r] + " set for " + n + (sel ? " selected file(s)" : IsRunning() ? " file(s) not in the running encode" : " file(s)") +
                (IsRunning() && sel ? " (files being encoded keep theirs)." : "."), false);
            RefreshSizes();
            SaveSettings();
        }

        // ---- HDR per file (keep all / HDR10 / SDR), set like the resolution
        private int DefaultHdr() { return cmbHdr == null ? 0 : Math.Max(0, cmbHdr.SelectedIndex); }

        private int HdrOf(string path)
        {
            int h;
            return fileHdr.TryGetValue(path, out h) ? h : DefaultHdr();
        }

        private static string HdrSuffix(int h) { return h == 0 ? "" : " · " + HdrNames[h]; }

        private void OnHdrChosen()
        {
            if (syncingQuality || loadingSettings) return;
            int h = DefaultHdr();
            int n = 0;
            bool sel = lv.SelectedItems.Count > 0;
            foreach (ListViewItem it in (sel ? (System.Collections.IEnumerable)lv.SelectedItems : lv.Items))
            {
                string path = (string)it.Tag;
                if (IsLocked(path)) continue;
                fileHdr[path] = h;
                it.SubItems[ColQuality].Text = QualityText(QualityOf(path), KbpsOf(path)) + ResSuffix(ResOf(path)) + HdrSuffix(h);
                n++;
            }
            if (n > 0) SetStatus("HDR: " + HdrNames[h] + " set for " + n + (sel ? " selected file(s)" : IsRunning() ? " file(s) not in the running encode" : " file(s)") +
                (h == 2 ? ". HDR movies are converted to SDR, which is slower; other movies aren't changed." : h == 1 ? ". Dolby Vision is left out of those movies; the HDR10 picture stays." : "."), false);
            lv.Invalidate();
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
            UpdateQualityHint();
            if (lv.SelectedItems.Count == 0) return;
            syncingQuality = true;
            try
            {
                string path = (string)lv.SelectedItems[0].Tag;
                cmbQuality.SelectedIndex = QualityOf(path);
                cmbResolution.SelectedIndex = ResOf(path);
                cmbHdr.SelectedIndex = HdrOf(path);
                if (QualityOf(path) == AvgBitrate) { bitrateKbps = KbpsOf(path); txtKbps.Text = bitrateKbps.ToString(); }
            }
            finally { syncingQuality = false; }
            UpdateQualityHint();
        }

        // ---- reading the tracks of the files in the background (one file at a time)
        private void QueueProbe(string path)
        {
            int title;
            fileTitle.TryGetValue(path, out title);
            lock (probeQueue)
            {
                probeQueue.Enqueue(path + "\n" + title);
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
                int title = 0;
                int nl = path.IndexOf('\n');
                if (nl >= 0) { int.TryParse(path.Substring(nl + 1), out title); path = path.Substring(0, nl); }
                string error = null;
                int secs = 0;
                List<AudioTrack> audio = new List<AudioTrack>();
                List<SubTrack> subs = new List<SubTrack>();
                List<DiscTitle> titles = new List<DiscTitle>();
                try { ProbeTracks(path, title, out error, out secs, audio, subs, titles); }
                catch (Exception ex) { error = ex.Message; }
                string p = path;
                string err = error;
                int sc = secs;
                try { BeginInvoke(new MethodInvoker(delegate { ApplyProbe(p, audio, subs, titles, sc, err); })); }
                catch { }
            }
        }

        private void ApplyProbe(string path, List<AudioTrack> audio, List<SubTrack> subs, List<DiscTitle> titles, int seconds, string error)
        {
            FileTracks ft;
            if (!tracks.TryGetValue(path, out ft)) return; // removed from the list meanwhile
            if (titles.Count > 0)
            {
                ft.Titles = titles;
                DiscTitle cur = CurrentTitle(path, ft);
                if (cur != null && cur.Bytes > 0 && ft.Item != null) { fileSize[path] = cur.Bytes; ft.Item.SubItems[1].Text = FormatSize(cur.Bytes); UpdateTotals(); }
            }
            if (seconds > 0) ft.Seconds = seconds;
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
                // Settings: tick every audio / subtitle track of new movies (nothing is ticked otherwise)
                foreach (AudioTrack a in audio) { a.Keep = defTickAudio; a.Out = DefaultOut(a); }
                foreach (SubTrack s in subs) s.Keep = defTickSubs;
            }
            RefreshRow(ft);
            if (lv.SelectedItems.Count == 1 && ft.Item == lv.SelectedItems[0]) ShowTracks();
            RefreshSizes();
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
        private void ProbeTracks(string path, int title, out string error, out int seconds, List<AudioTrack> audio, List<SubTrack> subs, List<DiscTitle> titles)
        {
            error = null;
            seconds = 0;
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = "powershell.exe";
            psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File " + Quote(ScriptPath()) + " -ListAudio -InputFile " + Quote(path) +
                (title > 0 ? " -DiscTitle " + title : "");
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
                if (!p.WaitForExit(180000))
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
                if (f[0] == "DUR" && f.Length >= 2) { int.TryParse(f[1], out seconds); continue; }
                if (f[0] == "TITLE" && f.Length >= 6)
                {
                    DiscTitle d = new DiscTitle();
                    int.TryParse(f[1], out d.Number);
                    d.Label = f[2];
                    int.TryParse(f[3], out d.Seconds);
                    long.TryParse(f[4], out d.Bytes);
                    d.Main = f[5] == "1";
                    titles.Add(d);
                    continue;
                }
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

        // ------------------------------------------------------------------ usage monitor and the limit from Settings
        private const int UsageColW = 210;           // the usage column at the right of the tracks pane
        private const int UsageMinWindowW = 1000;    // on a narrower window the column is hidden
        private TableLayoutPanel usageHead;
        private Label lblUsageLimit;
        private UsageMeter usage;
        private int defLimit = 100;                  // Settings: the share of the PC an encode may use (50-100; 100 = no limit)

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CpuRateInfo { public uint ControlFlags, CpuRate; }   // JOBOBJECT_CPU_RATE_CONTROL_INFORMATION

        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx m);
        [DllImport("kernel32.dll")]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref CpuRateInfo info, int size);
        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        private System.Threading.Timer usageTimer;
        private int usageBusy;
        private long cpuLastIdle, cpuLastTotal;
        private PerformanceCounterCategory gpuCat;
        private Dictionary<string, CounterSample> gpuLast;
        private bool gpuFailed;

        private void StartUsageMonitor()
        {
            if (usageTimer == null) usageTimer = new System.Threading.Timer(delegate { SampleUsage(); }, null, 300, 1000);
        }

        // Once a second on a pool thread: the whole PC's CPU, memory and GPU.
        private void SampleUsage()
        {
            if (Interlocked.Exchange(ref usageBusy, 1) == 1) return;
            try
            {
                float cpu = -1;
                long idle, kernel, user;
                if (GetSystemTimes(out idle, out kernel, out user))
                {
                    long total = kernel + user;   // kernel time includes the idle time
                    if (cpuLastTotal > 0 && total > cpuLastTotal)
                        cpu = Math.Max(0f, Math.Min(100f, 100f * (1f - (float)(idle - cpuLastIdle) / (total - cpuLastTotal))));
                    cpuLastIdle = idle;
                    cpuLastTotal = total;
                }
                double used = 0, totalGb = 0;
                MemoryStatusEx m = new MemoryStatusEx();
                m.dwLength = (uint)Marshal.SizeOf(typeof(MemoryStatusEx));
                if (GlobalMemoryStatusEx(ref m))
                {
                    totalGb = m.ullTotalPhys / 1073741824.0;
                    used = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
                }
                float[] gpu = SampleGpu();
                if (!IsHandleCreated || IsDisposed) return;
                string[] names = gpuNames;
                BeginInvoke(new MethodInvoker(delegate
                {
                    if (usage == null) return;
                    usage.SetValues(cpu, used, totalGb, gpu, names);
                    if (!gpuTipSet && gpuFull != null)
                    {
                        gpuTipSet = true;
                        tips.SetToolTip(usage, "How busy the whole PC is (other programs too). A GPU bar shows the busiest part of that graphics card, as in Task Manager" +
                            (gpuFull.Length > 0 ? " (" + string.Join(", ", gpuFull) + ")" : "") + ". Purple below 70%, yellow up to 90%, red above.");
                    }
                }));

            }
            catch { }
            finally { Interlocked.Exchange(ref usageBusy, 0); }
        }

        // ---- graphics cards: their names and adapter ids (LUIDs) from DXGI, so the GPU counters can be split per card
        private sealed class GpuCard { public string Luid, Name, Full; public uint Vendor; }
        private List<GpuCard> gpuCards;
        private string[] gpuNames = { "GPU" }, gpuFull;
        private bool gpuTipSet;

        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out DxgiAdapterDesc1 desc);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DxgiAdapterDesc1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
            public uint Flags;
        }

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

        // The real graphics cards; software and Microsoft adapters (Basic Render, Remote Desktop) are left out. Named by
        // maker ("Intel", "NVIDIA", "AMD"), numbered when two share one; a single card is just "GPU".
        private static List<GpuCard> FindGpuCards()
        {
            List<GpuCard> cards = new List<GpuCard>();
            try
            {
                Guid iid = typeof(IDXGIFactory1).GUID;
                IDXGIFactory1 fac;
                if (CreateDXGIFactory1(ref iid, out fac) != 0 || fac == null) return cards;
                try
                {
                    for (uint i = 0; i < 16; i++)
                    {
                        IDXGIAdapter1 a;
                        if (fac.EnumAdapters1(i, out a) != 0 || a == null) break;   // no more adapters
                        try
                        {
                            DxgiAdapterDesc1 d;
                            if (a.GetDesc1(out d) != 0) continue;
                            if ((d.Flags & 2) != 0 || d.VendorId == 0x1414) continue;   // DXGI_ADAPTER_FLAG_SOFTWARE, Microsoft
                            string luid = "0x" + ((uint)d.LuidHigh).ToString("x8") + "_0x" + d.LuidLow.ToString("x8");
                            bool seen = false;
                            foreach (GpuCard c in cards) if (c.Luid == luid) seen = true;
                            if (seen) continue;
                            GpuCard g = new GpuCard();
                            g.Luid = luid;
                            g.Full = (d.Description ?? "").Trim();
                            g.Vendor = d.VendorId;
                            cards.Add(g);
                        }
                        finally { Marshal.ReleaseComObject(a); }
                    }
                }
                finally { Marshal.ReleaseComObject(fac); }
            }
            catch { }
            NameCards(cards);
            return cards;
        }

        private static void NameCards(List<GpuCard> cards)
        {
            foreach (GpuCard g in cards)
            {
                g.Name = g.Vendor == 0x10DE ? "NVIDIA" : g.Vendor == 0x8086 ? "Intel" : g.Vendor == 0x1002 ? "AMD" : g.Full.Split(' ')[0];
                if (g.Name.Length == 0 || g.Name.Length > 10) g.Name = "GPU";
            }
            Dictionary<string, int> count = new Dictionary<string, int>(), used = new Dictionary<string, int>();
            foreach (GpuCard g in cards) { int n; count.TryGetValue(g.Name, out n); count[g.Name] = n + 1; }
            foreach (GpuCard g in cards)
                if (count[g.Name] > 1) { int n; used.TryGetValue(g.Name, out n); used[g.Name] = ++n; g.Name += " " + n; }
            if (cards.Count == 1) cards[0].Name = "GPU";
        }

        // Per card: its busiest engine (3D, video decode / encode, copy...), all programs added up, as Task Manager
        // shows it. Intel Quick Sync works on the 3D and video engines, NVENC on its own encode engine. Without the
        // DXGI list there is one value, the busiest engine of all. -1: not known yet, -2: no GPU counters on this PC.
        private float[] SampleGpu()
        {
            if (gpuCards == null) gpuCards = FindGpuCards();
            float[] r = new float[gpuNames.Length];
            if (gpuFailed) { for (int i = 0; i < r.Length; i++) r[i] = -2; return r; }
            try
            {
                if (gpuCat == null) gpuCat = new PerformanceCounterCategory("GPU Engine");
                InstanceDataCollection util = gpuCat.ReadCategory()["utilization percentage"];
                if (util == null) { gpuFailed = true; return SampleGpu(); }
                if (gpuFull == null)
                {
                    // DXGI can list a card twice (a copy for Remote Desktop); only cards with engines in the counters count
                    List<GpuCard> real = new List<GpuCard>();
                    foreach (GpuCard g in gpuCards)
                        foreach (InstanceData d in util.Values)
                            if (d.InstanceName.IndexOf("_luid_" + g.Luid + "_", StringComparison.OrdinalIgnoreCase) >= 0) { real.Add(g); break; }
                    gpuCards = real;
                    NameCards(gpuCards);
                    List<string> names = new List<string>(), full = new List<string>();
                    foreach (GpuCard g in gpuCards) { names.Add(g.Name); full.Add(g.Full); }
                    gpuNames = names.Count > 0 ? names.ToArray() : new string[] { "GPU" };
                    gpuFull = full.ToArray();
                    r = new float[gpuNames.Length];
                }
                Dictionary<string, CounterSample> now = new Dictionary<string, CounterSample>();
                Dictionary<string, float> engines = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                foreach (InstanceData d in util.Values)
                {
                    now[d.InstanceName] = d.Sample;
                    CounterSample old;
                    if (gpuLast == null || !gpuLast.TryGetValue(d.InstanceName, out old)) continue;
                    float v = CounterSample.Calculate(old, d.Sample);
                    if (!(v > 0)) continue;
                    // pid_<n>_luid_<high>_<low>_phys_<n>_eng_<n>_engtype_<type>: one engine of one card, used by one program
                    int at = d.InstanceName.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
                    string engine = at >= 0 ? d.InstanceName.Substring(at + 6) : d.InstanceName;
                    float sum;
                    engines.TryGetValue(engine, out sum);
                    engines[engine] = sum + v;
                }
                bool first = gpuLast == null;
                gpuLast = now;
                if (first) { for (int i = 0; i < r.Length; i++) r[i] = -1; return r; }
                foreach (KeyValuePair<string, float> e in engines)
                {
                    int idx = 0;
                    if (gpuCards.Count > 0)
                    {
                        idx = -1;
                        for (int i = 0; i < gpuCards.Count; i++)
                            if (e.Key.StartsWith(gpuCards[i].Luid + "_", StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
                        if (idx < 0) continue;   // a virtual adapter
                    }
                    r[idx] = Math.Max(r[idx], Math.Min(100f, e.Value));
                }
                return r;
            }
            catch { gpuFailed = true; for (int i = 0; i < r.Length; i++) r[i] = -2; return r; }
        }
        private void ShowUsageLimit()
        {
            if (usage == null) return;
            usage.Limit = defLimit;
            lblUsageLimit.Text = defLimit < 100 ? "limit " + defLimit + "%" : "";
            tips.SetToolTip(lblUsageLimit, defLimit < 100 ? "Encodes use at most " + defLimit + "% of the CPU and GPU (Settings, Limit encoding). The white line on the bars marks it." : "");
            usage.Invalidate();
        }

        // ---- the limit while encoding. CPU: Windows holds the script and everything it starts to the share of the
        // processor (a job with a CPU rate cap). A GPU encode barely uses the CPU, so there the encode is paused for
        // short moments instead: of every 200 ms it runs only the limit's share. The same is used for every step if
        // the job can't be made.
        private IntPtr limitJob = IntPtr.Zero;
        private bool jobOk;
        private volatile bool gpuStep;               // the step running is a GPU (NVENC / QSV) video encode
        private volatile int limitNow = 100;
        private volatile bool throttleRun;
        private readonly object throttleLock = new object();
        private readonly List<IntPtr> throttled = new List<IntPtr>();   // processes the pause cycle has suspended now

        private void StartLimit(Process p)
        {
            limitNow = defLimit;
            gpuStep = false;
            jobOk = false;
            try
            {
                limitJob = CreateJobObject(IntPtr.Zero, null);
                if (limitJob != IntPtr.Zero && AssignProcessToJobObject(limitJob, p.Handle)) jobOk = SetCpuCap(limitNow);
            }
            catch { }
            int root;
            try { root = p.Id; } catch { return; }
            throttleRun = true;
            Thread t = new Thread(delegate() { ThrottleLoop(root); });
            t.IsBackground = true;
            t.Priority = ThreadPriority.AboveNormal;
            t.Start();
        }

        private bool SetCpuCap(int pct)
        {
            if (limitJob == IntPtr.Zero) return false;
            CpuRateInfo info = new CpuRateInfo();
            if (pct < 100)
            {
                info.ControlFlags = 0x1 | 0x4;   // enable, hard cap
                info.CpuRate = (uint)(pct * 100);
            }
            try { return SetInformationJobObject(limitJob, 15, ref info, Marshal.SizeOf(typeof(CpuRateInfo))); }   // JobObjectCpuRateControlInformation
            catch { return false; }
        }

        // after Save in Settings: the new limit, also for the encode that is running
        private void ApplyLimitNow()
        {
            limitNow = defLimit;
            if (jobOk && !SetCpuCap(limitNow)) jobOk = false;
            ShowUsageLimit();
        }

        private void ThrottleLoop(int root)
        {
            const int Period = 200;
            List<IntPtr> handles = new List<IntPtr>();
            int lastTree = 0;
            try
            {
                HashSet<int> inJob = new HashSet<int>();
                int lastJoin = 0;
                while (throttleRun)
                {
                    // a tool started some other way can leave the job; every 2 s anything new is put in it
                    if (jobOk && Environment.TickCount - lastJoin > 2000)
                    {
                        lock (throttleLock) { if (limitJob != IntPtr.Zero) JoinJob(root, inJob); }
                        lastJoin = Environment.TickCount;
                    }
                    int l = limitNow;
                    if (l >= 100 || !(gpuStep || !jobOk) || paused || cancelling) { Thread.Sleep(Period); continue; }
                    int on = Period * l / 100;
                    Thread.Sleep(on);
                    lock (throttleLock)
                    {
                        if (!throttleRun || paused || cancelling) continue;
                        if (handles.Count == 0 || Environment.TickCount - lastTree > 2000)
                        {
                            foreach (IntPtr h in handles) CloseHandle(h);
                            handles.Clear();
                            foreach (int pid in ProcessTree(root))
                            {
                                IntPtr h = OpenProcess(0x0800, false, pid);   // PROCESS_SUSPEND_RESUME
                                if (h != IntPtr.Zero) handles.Add(h);
                            }
                            lastTree = Environment.TickCount;
                        }
                        foreach (IntPtr h in handles) if (NtSuspendProcess(h) == 0) throttled.Add(h);
                    }
                    Thread.Sleep(Period - on);
                    ReleaseThrottle();
                }
            }
            catch { }
            finally
            {
                lock (throttleLock)
                {
                    ReleaseThrottle();
                    foreach (IntPtr h in handles) CloseHandle(h);
                }
            }
        }

        [DllImport("kernel32.dll")]
        private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);

        private void JoinJob(int root, HashSet<int> done)
        {
            foreach (int pid in ProcessTree(root))
            {
                if (done.Contains(pid)) continue;
                IntPtr h = OpenProcess(0x1000 | 0x0100 | 0x0001, false, pid);   // query limited, set quota, terminate
                if (h == IntPtr.Zero) continue;
                try
                {
                    bool inside;
                    if (IsProcessInJob(h, limitJob, out inside) && (inside || AssignProcessToJobObject(limitJob, h))) done.Add(pid);
                }
                finally { CloseHandle(h); }
            }
        }

        private void ReleaseThrottle()
        {
            lock (throttleLock)
            {
                for (int i = throttled.Count - 1; i >= 0; i--) NtResumeProcess(throttled[i]);   // the script first, then what it started
                throttled.Clear();
            }
        }

        private void StopThrottle()
        {
            throttleRun = false;
            ReleaseThrottle();
        }

        private void StopLimit()
        {
            StopThrottle();
            lock (throttleLock) { if (limitJob != IntPtr.Zero) { CloseHandle(limitJob); limitJob = IntPtr.Zero; } }
            jobOk = false;
            gpuStep = false;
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

        // ------------------------------------------------------------------ keep awake, pause
        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);
        [DllImport("ntdll.dll")]
        private static extern int NtSuspendProcess(IntPtr process);
        [DllImport("ntdll.dll")]
        private static extern int NtResumeProcess(IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)]
        private static extern bool Process32First(IntPtr snap, ref ProcessEntry entry);
        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)]
        private static extern bool Process32Next(IntPtr snap, ref ProcessEntry entry);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        private bool paused;
        private string pausedStep = "";

        // While a run is going (and not paused) Windows doesn't go to sleep by itself; the screen may still turn off.
        private static void KeepAwake(bool on)
        {
            const uint Continuous = 0x80000000, SystemRequired = 0x00000001;
            try { SetThreadExecutionState(on ? Continuous | SystemRequired : Continuous); } catch { }
        }

        // The script and everything it started (ffmpeg, mkvmerge, dovi_tool), children first.
        private static List<int> ProcessTree(int root)
        {
            Dictionary<int, List<int>> kids = new Dictionary<int, List<int>>();
            IntPtr snap = CreateToolhelp32Snapshot(0x2, 0);   // TH32CS_SNAPPROCESS
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return new List<int> { root };
            try
            {
                ProcessEntry e = new ProcessEntry();
                e.dwSize = (uint)Marshal.SizeOf(typeof(ProcessEntry));
                for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e))
                {
                    int parent = (int)e.th32ParentProcessID, pid = (int)e.th32ProcessID;
                    if (pid == parent) continue;
                    List<int> l;
                    if (!kids.TryGetValue(parent, out l)) { l = new List<int>(); kids[parent] = l; }
                    l.Add(pid);
                }
            }
            finally { CloseHandle(snap); }
            List<int> order = new List<int>();
            HashSet<int> seen = new HashSet<int>();
            Stack<int> todo = new Stack<int>();
            todo.Push(root);
            while (todo.Count > 0)
            {
                int p = todo.Pop();
                if (!seen.Add(p)) continue;
                order.Add(p);
                List<int> l;
                if (kids.TryGetValue(p, out l)) foreach (int c in l) todo.Push(c);
            }
            order.Reverse();   // the encoders before the script that waits for them
            return order;
        }

        private readonly List<int> pausedPids = new List<int>();

        // Each suspend adds one to a process's suspend count, so every process is suspended exactly once and the
        // same ones are resumed.
        private void SuspendTree(bool suspend)
        {
            if (!suspend)
            {
                for (int i = pausedPids.Count - 1; i >= 0; i--)   // the script first, then what it started
                {
                    try { using (Process p = Process.GetProcessById(pausedPids[i])) NtResumeProcess(p.Handle); } catch { }
                }
                pausedPids.Clear();
                return;
            }
            int root;
            try { root = running.Id; } catch { return; }
            // a second look catches a tool the script was just starting
            for (int pass = 0; pass < 2; pass++)
                foreach (int pid in ProcessTree(root))
                {
                    if (pausedPids.Contains(pid)) continue;
                    try
                    {
                        using (Process p = Process.GetProcessById(pid))
                            if (NtSuspendProcess(p.Handle) == 0) pausedPids.Add(pid);
                    }
                    catch { }
                }
        }

        private void TogglePause()
        {
            if (!IsRunning() || cancelling) return;
            if (!paused)
            {
                SuspendTree(true);
                paused = true;
                pausedStep = lblStep.Text;
                lblStep.Text = "Paused";
                if (currentPath != null) SetRowStatus(currentPath, StRunning, "Paused" + (runPct >= 0 ? "  " + runPct.ToString("0") + "%" : ""));
                Text = "Paused - cVa Encoder for Plex " + Program.VersionText();
                SetStatus("Paused: the encode is stopped where it is. Press Resume to carry on. The PC can go to sleep while paused.", false);
                KeepAwake(false);
            }
            else
            {
                SuspendTree(false);
                paused = false;
                lblStep.Text = pausedStep;
                if (currentPath != null) SetRowStatus(currentPath, StRunning, pausedStep + (runPct >= 0 ? "  " + runPct.ToString("0") + "%" : ""));
                SetStatus("Resumed.", false);
                KeepAwake(true);
            }
            UpdatePauseButton();
        }

        private void UpdatePauseButton()
        {
            btnPause.Text = paused ? "Resume" : "Pause";
            btnPause.Glyph = paused ? Glyph.Play : Glyph.Pause;
            btnPause.Enabled = IsRunning() && !cancelling;
            btnPause.Invalidate();
        }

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
            ThemeLogWindow();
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
                if (c is Bar && ((Bar)c).UseBack) { c.BackColor = T.Back; inner = T.Back; }
                else if (c is Card || c is Bar) { c.BackColor = T.Card; inner = T.Card; }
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

        // Each row is drawn whole with its first column (the other columns are 0 wide and only hold data).
        private void DrawCell(object sender, DrawListViewSubItemEventArgs e)
        {
            if (e.ColumnIndex != 0) return;
            ListView l = (ListView)sender;
            Rectangle r = new Rectangle(0, e.Bounds.Y, Math.Max(e.Bounds.Width, l.ClientSize.Width), e.Bounds.Height);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (l == lv) DrawMovieRow(e.Graphics, e.Item, r);
            else DrawTrackRow(l, e.Graphics, e.Item, r);
        }

        private Font rowNameFont, rowSmallFont, rowStrikeFont, rowSizeFont, rowNumFont;

        private void MakeRowFonts()
        {
            if (rowNameFont != null) return;
            rowNameFont = new Font("Segoe UI", 9.75f);
            rowSmallFont = new Font("Segoe UI", 8.25f);
            rowStrikeFont = new Font("Segoe UI", 8.25f, FontStyle.Strikeout);
            rowSizeFont = Ui.MakeFont("Bahnschrift SemiBold", 11.5f, UiFontSemibold, FontStyle.Regular);
            rowNumFont = new Font(UiFontSemibold, 9f);
        }

        private const TextFormatFlags RowText = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
        private const TextFormatFlags RowMeasure = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        // name and what it gets (or its status) on the first line, a bar under it: the whole bar is the original size,
        // the filled part the size after encoding; the sizes in numbers on the right
        private void DrawMovieRow(Graphics g, ListViewItem it, Rectangle r)
        {
            MakeRowFonts();
            Palette p = T;
            string path = (string)it.Tag;
            bool sel = it.Selected;
            Color back = sel ? p.Sel : lv.BackColor;
            using (SolidBrush b = new SolidBrush(back)) g.FillRectangle(b, r);
            using (Pen line = new Pen(p.Line)) g.DrawLine(line, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
            if (sel) using (SolidBrush b = new SolidBrush(p.Accent)) g.FillRectangle(b, r.X, r.Y, S(3), r.Height - 1);

            int left = r.X + S(28), right = r.Right - S(24);
            int sizeW = S(84);
            int barRight = right - sizeW - S(22);
            Rectangle line1 = new Rectangle(left, r.Y + S(9), Math.Max(0, barRight - left), S(22));

            long src = SourceBytes(path);
            long actual = ActualBytes(path);
            long est = actual >= 0 ? actual : EstimateBytes(path);
            int st;
            bool hasSt = fileState.TryGetValue(path, out st);
            FileTracks ft;
            tracks.TryGetValue(path, out ft);

            // the status while / after encoding, a warning, or what the movie will get
            string meta;
            Color metaColor = p.Muted;
            string statusText = it.SubItems[ColStatus].Text;
            if (hasSt && statusText.Length > 0) { meta = statusText; metaColor = StatusColor(st); }
            else if (ft != null && ft.State == 1 && ft.Audio.Count > 0 && CountKept(ft, true) == 0) { meta = "Tick an audio track to include it"; metaColor = p.Warn; }
            else if (ft == null || ft.State == 0) meta = "Reading the tracks…";
            else
            {
                int q = QualityOf(path);
                meta = (q == AvgBitrate ? KbpsOf(path) + " kbps" : QualityKeysText[q]) + ", " + ResolutionKeys[ResOf(path)];
                if (HdrOf(path) > 0) meta += ", " + HdrNames[HdrOf(path)];
                if (ft.State == 1)
                {
                    meta += ", audio " + it.SubItems[ColAudio].Text;
                    int nSubs = ft.Subs.Count + ft.SubFiles.Count;
                    if (nSubs > 0) meta += ", subtitles " + CountKept(ft, false) + " of " + nSubs;
                }
            }
            int metaW = Math.Min(TextRenderer.MeasureText(g, meta, lv.Font, Size.Empty, RowMeasure).Width + S(2), line1.Width * 60 / 100);
            Rectangle mr = new Rectangle(line1.Right - metaW, line1.Y, metaW, line1.Height);
            TextRenderer.DrawText(g, meta, lv.Font, mr, metaColor, RowText | TextFormatFlags.Right);

            // the name, and for a disc its kind (muted)
            string name = MovieName(it), kind = "";
            int k = it.Text.LastIndexOf("  [");
            if (k > 0 && it.Text.EndsWith("]")) kind = it.Text.Substring(k + 3, it.Text.Length - k - 4);
            int room = Math.Max(0, mr.X - S(16) - left);
            int nw = Math.Min(TextRenderer.MeasureText(g, name, rowNameFont, Size.Empty, RowMeasure).Width + S(2), room);
            TextRenderer.DrawText(g, name, rowNameFont, new Rectangle(left, line1.Y, nw, line1.Height), p.Text, RowText);
            if (kind.Length > 0 && room - nw > S(40))
                TextRenderer.DrawText(g, kind, lv.Font, new Rectangle(left + nw + S(6), line1.Y + S(1), room - nw - S(6), line1.Height), p.Muted, RowText);

            // the bar
            int barH = S(6);
            Rectangle bar = new Rectangle(left, r.Y + S(38), Math.Max(0, barRight - left), barH);
            Ui.Fill(g, bar, barH / 2, p.SrcBar);
            if (src > 0 && est >= 0)
            {
                int w = (int)Math.Round(bar.Width * Math.Min(1.0, (double)est / src));
                if (w > 0) Ui.Fill(g, new Rectangle(bar.X, bar.Y, Math.Max(w, barH), barH), barH / 2, p.Keep);
            }
            // the encode of this movie: a thin line under the bar
            if (hasSt && st == StRunning && path.Equals(currentPath, StringComparison.OrdinalIgnoreCase) && runPct >= 0)
            {
                int w = (int)Math.Round(bar.Width * Math.Min(100.0, runPct) / 100.0);
                if (w > 0) using (SolidBrush b = new SolidBrush(p.AccentText)) g.FillRectangle(b, bar.X, bar.Bottom + S(4), w, Math.Max(2, S(2)));
            }

            // the sizes: the original struck through over the size after encoding, or just the original
            Rectangle s1 = new Rectangle(right - sizeW, r.Y + S(9), sizeW, S(18));
            Rectangle s2 = new Rectangle(right - sizeW, r.Y + S(27), sizeW, S(24));
            TextFormatFlags rf = RowText | TextFormatFlags.Right;
            if (src > 0 && est >= 0)
            {
                TextRenderer.DrawText(g, ShortSize(src), rowStrikeFont, s1, p.Faint, rf);
                TextRenderer.DrawText(g, ShortSize(est), rowSizeFont, s2, p.Keep, rf);
            }
            else
            {
                TextRenderer.DrawText(g, src > 0 ? ShortSize(src) : "", rowSmallFont, s1, p.Muted, rf);
                TextRenderer.DrawText(g, "–", rowSizeFont, s2, p.Faint, rf);
            }
        }

        private static readonly string[] QualityKeysText = { "Low 2–3 Mbps", "Medium 3–5 Mbps", "High 5–8 Mbps", "Very high 8–10 Mbps" };

        // a tick box, the number, "English, TrueHD 7.1" with its title, and a tag on the right (the audio output / subtitle format)
        private void DrawTrackRow(ListView l, Graphics g, ListViewItem it, Rectangle r)
        {
            MakeRowFonts();
            Palette p = T;
            bool sel = it.Selected;   // highlighted (audio: the output choice applies to these)
            Color back = sel ? p.AccentSoft : l.BackColor;
            using (SolidBrush b = new SolidBrush(back)) g.FillRectangle(b, r);
            using (Pen line = new Pen(p.Line)) g.DrawLine(line, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);

            bool locked = !tracksEditable;
            bool dim = !it.Checked || locked;
            int box = S(16);
            Rectangle cb = new Rectangle(r.X + S(4), r.Y + (r.Height - box) / 2, box, box);
            Ui.DrawCheck(g, cb, it.Checked, !locked);
            int x = cb.Right + S(12);
            TextRenderer.DrawText(g, it.Text, rowNumFont, new Rectangle(x, r.Y, S(22), r.Height), dim ? p.Faint : p.Text, RowText);
            x += S(26);

            AudioTrack a = it.Tag as AudioTrack;
            SubTrack s = it.Tag as SubTrack;
            string tag, desc, title;
            Color tagColor = p.Muted;
            if (a != null)
            {
                tag = it.Checked ? OutputText(a) : "left out";
                if (it.Checked && Converted(a)) tagColor = p.Keep;
                desc = LangName(a.Language) + ", " + CodecName(a.Codec) + " " + ChannelText(a.Channels) + (a.IsDefault ? ", default" : "");
                title = a.Title;
            }
            else if (s != null)
            {
                tag = CodecName(s.Codec) + (s.File != null ? " file" : "");
                desc = LangName(s.Language) + (s.IsForced ? ", forced" : "") + (s.IsDefault ? ", default" : "");
                title = s.File != null ? Path.GetFileName(s.File) : s.Title;
            }
            else { tag = ""; desc = it.Text; title = ""; }
            if (dim) tagColor = p.Faint;

            int right = r.Right - S(6);
            if (tag.Length > 0)
            {
                Size ts = TextRenderer.MeasureText(g, tag, rowSmallFont, Size.Empty, RowMeasure);
                Rectangle tr = new Rectangle(right - ts.Width - S(16), r.Y + (r.Height - S(20)) / 2, ts.Width + S(16), S(20));
                Ui.Stroke(g, tr, S(4), Ui.Mix(tagColor, back, 0.45f), 1f);
                TextRenderer.DrawText(g, tag, rowSmallFont, tr, tagColor, RowText | TextFormatFlags.HorizontalCenter);
                right = tr.X - S(12);
            }
            int room = Math.Max(0, right - x);
            int dw = Math.Min(TextRenderer.MeasureText(g, desc, l.Font, Size.Empty, RowMeasure).Width + S(2), room);
            TextRenderer.DrawText(g, desc, l.Font, new Rectangle(x, r.Y, dw, r.Height), dim ? p.Muted : p.Text, RowText);
            if (!string.IsNullOrEmpty(title) && room - dw > S(30))
                TextRenderer.DrawText(g, title, l.Font, new Rectangle(x + dw + S(8), r.Y, room - dw - S(8), r.Height), p.Faint, RowText);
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
                int caption = T.Back.R | (T.Back.G << 8) | (T.Back.B << 16);   // the same colour as the header under it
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
                    if (c is ListView || c is Card || (c is Bar && ((Bar)c).AutoScroll) || (c is TextBox && ((TextBox)c).Multiline))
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

        // ------------------------------------------------------------------ Settings window: the defaults
        // Used when the app starts (quality, resolution, what to keep, save location, log) and when movies are added
        // (which tracks are ticked). Changes in the main window apply to that session only.
        private bool defTickAudio, defTickSubs, defAlwaysLog, defReplace, defRecycle = true, defUpdateCheck;
        private int defQuality = 2, defKbps = 9000, defRes, defHdr;
        private bool defKeepTags, defKeepChapters, defKeepCover, defKeepNames;
        private string defOutput = "";
        private bool defDeleteOldLogs, defCrop = true;
        private string defSubLang = "";   // language for every added subtitle file; empty: ask
        private bool haveDefaults;

        private const int SettingsColW = 300;   // width of each Settings column (before DPI scaling), gap included

        private TableLayoutPanel SettingsColumn()
        {
            TableLayoutPanel c = Grid(1, 0);
            c.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;   // not Fill: a filled column would stretch its last control
            c.AutoSize = true;
            c.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            c.Margin = new Padding(0, 0, S(24), 0);
            return c;
        }

        private void ShowSettings()
        {
            Form dlg = new Form();
            dlg.Text = "Settings";
            dlg.Font = Font;
            dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
            dlg.MaximizeBox = false;
            dlg.MinimizeBox = false;
            dlg.ShowInTaskbar = false;
            dlg.ShowIcon = false;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.AutoScaleMode = AutoScaleMode.None;
            dlg.BackColor = T.Back;
            dlg.Padding = new Padding(S(14));

            TableLayoutPanel outer = Grid(1, 2);
            outer.Dock = DockStyle.Fill;
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dlg.Controls.Add(outer);

            Card card = new Card();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(0);
            card.AutoScroll = true;
            outer.Controls.Add(card, 0, 0);

            TableLayoutPanel g = Grid(1, 0);
            g.Dock = DockStyle.Top;
            g.AutoSize = true;
            g.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            card.Controls.Add(g);

            Label title = CardTitle("Defaults");
            g.Controls.Add(title);
            Label intro = new Label();
            intro.Text = "Used when the app starts and when you add movies. Changes made in the main window apply until you close it.";
            intro.Tag = "muted";
            intro.AutoSize = true;
            intro.MaximumSize = new Size(S(SettingsColW * 3 - 20), 0);
            intro.Margin = new Padding(0, S(4), 0, 0);
            g.Controls.Add(intro);

            // three columns side by side, so the window is wide and short
            TableLayoutPanel cols = Grid(3, 1);
            cols.AutoSize = true;
            cols.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            cols.Margin = new Padding(0, S(14), 0, 0);
            for (int ci = 0; ci < 3; ci++) cols.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(SettingsColW)));
            TableLayoutPanel c1 = SettingsColumn(), c2 = SettingsColumn(), c3 = SettingsColumn();
            c3.Margin = new Padding(0);
            cols.Controls.Add(c1, 0, 0);
            cols.Controls.Add(c2, 1, 0);
            cols.Controls.Add(c3, 2, 0);
            g.Controls.Add(cols);

            c1.Controls.Add(HelpHead("Tracks of new movies", "Ticked when a movie is added. Otherwise nothing is ticked and you pick the tracks of each movie.", true));
            ToggleSwitch tAudio = Toggle("Tick all audio tracks");
            ToggleSwitch tSubs = Toggle("Tick all subtitle tracks");
            tAudio.Checked = defTickAudio;
            tSubs.Checked = defTickSubs;
            c1.Controls.Add(tAudio);
            c1.Controls.Add(tSubs);

            c1.Controls.Add(HelpHead("Language of added subtitle files", "A code or name, such as en or English. Every subtitle file you add gets this language without asking. Leave empty to be asked for each file.", false));
            FieldBox slb = new FieldBox();
            slb.Dock = DockStyle.Fill;
            slb.Height = S(38);
            slb.Margin = new Padding(0);
            slb.Padding = new Padding(S(10), S(4), S(10), S(4));
            TextBox tSubLang = new TextBox();
            tSubLang.BorderStyle = BorderStyle.None;
            tSubLang.Dock = DockStyle.Fill;
            tSubLang.Text = defSubLang.Length > 0 ? LangName(defSubLang) : "";
            slb.Controls.Add(tSubLang);
            Placeholder(tSubLang, "Ask for each file");
            c1.Controls.Add(slb);

            c1.Controls.Add(HelpHead("Audio of new movies", "Copy keeps every track as it is. E-AC-3 converts tracks that aren't E-AC-3 or AC-3; AAC converts tracks that aren't AAC. At most 5.1. Each track can still be changed.", false));
            ChoiceList aud = new ChoiceList();
            aud.Segmented = true;
            aud.SetItems(new string[] { "Copy", "E-AC-3", "AAC" }, null);
            aud.SelectedIndex = defAudioOut;
            aud.Dock = DockStyle.Fill;
            aud.Margin = new Padding(0);
            c1.Controls.Add(aud);

            c1.Controls.Add(SectionLabel("Quality"));
            ChoiceList q = new ChoiceList();
            q.SetItems(new string[] { "Low", "Medium", "High", "Very high", "Average bitrate" },
                new string[] { "2–3 Mbps", "3–5 Mbps", "5–8 Mbps", "8–10 Mbps", "your kbps" });
            q.SelectedIndex = defQuality;
            q.Dock = DockStyle.Fill;
            q.Margin = new Padding(0);
            c1.Controls.Add(q);
            FieldBox kb = new FieldBox();
            kb.Dock = DockStyle.Fill;
            kb.Height = S(38);
            kb.Margin = new Padding(0, S(6), 0, 0);
            kb.Padding = new Padding(S(10), S(4), S(10), S(4));
            TableLayoutPanel kg = Grid(2, 1);
            kg.Dock = DockStyle.Fill;
            kg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            kg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            kg.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            TextBox tk = new TextBox();
            tk.BorderStyle = BorderStyle.None;
            tk.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            tk.Margin = new Padding(0);
            tk.MaxLength = 5;
            tk.Text = defKbps.ToString();
            tk.KeyPress += delegate(object s, KeyPressEventArgs e) { if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar)) e.Handled = true; };
            Label unit = new Label();
            unit.Text = "kbps video";
            unit.Tag = "muted";
            unit.AutoSize = true;
            unit.Anchor = AnchorStyles.Right;
            unit.Margin = new Padding(S(6), 0, 0, 0);
            kg.Controls.Add(tk, 0, 0);
            kg.Controls.Add(unit, 1, 0);
            kb.Controls.Add(kg);
            kb.Visible = defQuality == AvgBitrate;
            q.SelectedIndexChanged += delegate { kb.Visible = q.SelectedIndex == AvgBitrate; };
            c1.Controls.Add(kb);

            c2.Controls.Add(HelpHead("Resolution", "The largest picture size. Larger pictures are scaled down to fit; smaller ones are never scaled up.", true));
            ChoiceList r = new ChoiceList();
            r.Segmented = true;
            r.SetItems(new string[] { "1080p", "720p" }, null);
            r.SelectedIndex = defRes;
            r.Dock = DockStyle.Fill;
            r.Margin = new Padding(0);
            c2.Controls.Add(r);

            c2.Controls.Add(HelpHead("HDR and Dolby Vision", "Keep all: Dolby Vision, HDR10+ and HDR10 stay. HDR10: Dolby Vision is left out, for players that show it badly. SDR: converted for screens without HDR (slower). Movies without HDR are never changed.", false));
            ChoiceList hdr = new ChoiceList();
            hdr.Segmented = true;
            hdr.SetItems(HdrNames, null);
            hdr.SelectedIndex = defHdr;
            hdr.Dock = DockStyle.Fill;
            hdr.Margin = new Padding(0);
            c2.Controls.Add(hdr);

            c2.Controls.Add(HelpHead("Encoder", "Auto: NVENC (NVIDIA) if it works, else QSV (Intel Quick Sync), else the CPU (x265). The CPU works on any PC but is many times slower.", false));
            ChoiceList enc = new ChoiceList();
            enc.Segmented = true;
            enc.SetItems(EncoderNames, null);
            enc.SelectedIndex = defEncoder;
            enc.Dock = DockStyle.Fill;
            enc.Margin = new Padding(0);
            c2.Controls.Add(enc);

            List<Control> limitBlock = new List<Control>();   // shown in the third column, after Log
            limitBlock.Add(HelpHead("Limit encoding", "Keeps the PC usable while it encodes. A lower limit makes encodes slower: at 50% they take about twice as long. Applies right away, also to an encode that is running.", false));
            TableLayoutPanel lg = Grid(2, 1);
            lg.AutoSize = true;
            lg.Dock = DockStyle.Fill;
            lg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            lg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Label lUse = new Label();
            lUse.Text = "Use at most";
            lUse.Tag = "muted";
            lUse.AutoSize = true;
            lUse.Anchor = AnchorStyles.Left;
            Label lLimit = new Label();
            lLimit.AutoSize = true;
            lLimit.Font = new Font(UiFontSemibold, 9.75f);
            lLimit.Anchor = AnchorStyles.Right;
            lg.Controls.Add(lUse, 0, 0);
            lg.Controls.Add(lLimit, 1, 0);
            limitBlock.Add(lg);
            FlatSlider sLimit = new FlatSlider();
            sLimit.Minimum = 50;
            sLimit.Maximum = 100;
            sLimit.Step = 5;
            sLimit.Value = defLimit;
            sLimit.Dock = DockStyle.Fill;
            sLimit.Margin = new Padding(0);
            MethodInvoker showLimit = delegate { lLimit.Text = sLimit.Value >= 100 ? "No limit" : sLimit.Value + "% of the PC"; };
            showLimit();
            sLimit.ValueChanged += delegate { showLimit(); };
            limitBlock.Add(sLimit);


            c2.Controls.Add(SectionLabel("Picture"));
            ToggleSwitch tCrop = Toggle("Remove black bars");
            tCrop.Checked = defCrop;
            tCrop.Help = "Bars above and below (or beside) the picture are found before each movie and cut away, so they don't use bitrate. A film whose picture changes shape (IMAX scenes) is never cut into.";
            c2.Controls.Add(tCrop);

            c2.Controls.Add(HelpHead("Keep from the original", "Removed from the result by default. Track names are the names of the video, audio and subtitle tracks.", false));
            ToggleSwitch kTags = Toggle("Tags");
            ToggleSwitch kChapters = Toggle("Chapters");
            ToggleSwitch kCover = Toggle("Cover art and attachments");
            ToggleSwitch kNames = Toggle("Track names");
            kTags.Checked = defKeepTags;
            kChapters.Checked = defKeepChapters;
            kCover.Checked = defKeepCover;
            kNames.Checked = defKeepNames;
            c2.Controls.Add(kTags);
            c2.Controls.Add(kChapters);
            c2.Controls.Add(kCover);
            c2.Controls.Add(kNames);

            c3.Controls.Add(HelpHead("Save to", "Where the encoded movies go when the app starts. Leave empty to start with the folder you used last.", true));
            FieldBox of = new FieldBox();
            of.Dock = DockStyle.Fill;
            of.Height = S(38);
            of.Margin = new Padding(0);
            of.Padding = new Padding(S(10), S(4), S(4), S(4));
            TableLayoutPanel ofg = Grid(2, 1);
            ofg.Dock = DockStyle.Fill;
            ofg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            ofg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ofg.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            TextBox tOut = new TextBox();
            tOut.BorderStyle = BorderStyle.None;
            tOut.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            tOut.Margin = new Padding(0, 0, S(4), 0);
            tOut.Text = defOutput;
            Placeholder(tOut, "The folder you used last");
            FlatBtn bOut = Btn("Change", null, BtnKind.Ghost);
            bOut.Height = S(28);
            bOut.Margin = new Padding(0);
            bOut.Anchor = AnchorStyles.Right;
            bOut.Click += delegate
            {
                using (FolderBrowserDialog fb = new FolderBrowserDialog())
                {
                    fb.Description = "Choose the default folder for the encoded files.";
                    fb.ShowNewFolderButton = true;
                    if (tOut.Text.Trim().Length > 0 && Directory.Exists(tOut.Text.Trim())) fb.SelectedPath = tOut.Text.Trim();
                    if (fb.ShowDialog(dlg) == DialogResult.OK) tOut.Text = fb.SelectedPath;
                }
            };
            ofg.Controls.Add(tOut, 0, 0);
            ofg.Controls.Add(bOut, 1, 0);
            of.Controls.Add(ofg);
            c3.Controls.Add(of);

            c3.Controls.Add(SectionLabel("Original files"));
            ToggleSwitch tReplace = Toggle("Replace the original files");
            tReplace.Danger = true;
            tReplace.Checked = defReplace;
            tReplace.Help = "After each encode is verified (same video length), the result is saved where the original is and the original is removed (see the Recycle Bin choice below). This also turns on Delete the source files. Blu-ray / DVD folders are never replaced.";
            c3.Controls.Add(tReplace);
            ToggleSwitch tRecycle = Toggle("Send removed originals to the Recycle Bin");
            tRecycle.Checked = defRecycle;
            tRecycle.Help = "For Delete and Replace. Where the Recycle Bin can't take a file (network or USB drives, Recycle Bin switched off or too small), the original is kept instead. Off = deleted permanently.";
            c3.Controls.Add(tRecycle);

            c1.Controls.Add(SectionLabel("Updates"));
            ToggleSwitch tUpd = Toggle("Check for updates when the app starts");
            tUpd.Checked = defUpdateCheck;
            tUpd.Help = "Asks github.com for the number of the latest version. Nothing else is sent, and nothing is downloaded or installed by itself.";
            c1.Controls.Add(tUpd);
            FlatBtn bCheck = SmallBtn("Check now");
            bCheck.Margin = new Padding(0, S(2), 0, S(4));
            bCheck.Click += delegate { CheckForUpdates(true); };
            c1.Controls.Add(bCheck);

            c3.Controls.Add(SectionLabel("Log"));
            ToggleSwitch tLog = Toggle("Always show the log");
            tLog.Checked = defAlwaysLog;
            c3.Controls.Add(tLog);
            ToggleSwitch tOldLogs = Toggle("Delete logs older than " + LogKeepDays + " days");
            tOldLogs.Checked = defDeleteOldLogs;
            tOldLogs.Help = "Checked when the app starts. Only the logs of single movies are deleted; the summary (encode_summary.csv) is kept.";
            c3.Controls.Add(tOldLogs);
            foreach (Control lc in limitBlock) c3.Controls.Add(lc);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.AutoSize = true;
            buttons.Dock = DockStyle.Fill;
            buttons.WrapContents = false;
            buttons.Margin = new Padding(0, S(12), 0, 0);
            FlatBtn bSave = Btn("Save", null, BtnKind.Primary);
            bSave.Size = new Size(Math.Max(bSave.Width, S(96)), S(36));
            bSave.Margin = new Padding(S(8), 0, 0, 0);
            FlatBtn bCancel = Btn("Cancel", null, BtnKind.Secondary);
            bCancel.Size = new Size(Math.Max(bCancel.Width, S(96)), S(36));
            bCancel.Margin = new Padding(0);
            bCancel.Click += delegate { dlg.DialogResult = DialogResult.Cancel; };
            bSave.Click += delegate
            {
                int k = defKbps;
                if (q.SelectedIndex == AvgBitrate && (!int.TryParse(tk.Text.Trim(), out k) || k < 500 || k > 80000))
                {
                    MessageBox.Show(dlg, "Type an average bitrate between 500 and 80000 kbps.", "Settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    tk.Focus();
                    return;
                }
                string od = tOut.Text.Trim().Trim(new char[] { '"' });
                if (od.Length > 0)
                {
                    try { od = Path.GetFullPath(od); }
                    catch
                    {
                        MessageBox.Show(dlg, "The save location is not a valid folder path.", "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                }
                string sl = tSubLang.Text.Trim();
                string slCode = sl.Length == 0 ? "" : NormalizeLang(sl);
                if (slCode == null || slCode == "und")
                {
                    MessageBox.Show(dlg, "\"" + sl + "\" isn't a language code or name I know. Try a code such as en, fr or deu, or leave it empty to be asked for each file.", "Settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    tSubLang.Focus();
                    return;
                }
                defSubLang = slCode;
                defTickAudio = tAudio.Checked;
                defTickSubs = tSubs.Checked;
                defQuality = Math.Max(0, q.SelectedIndex);
                if (int.TryParse(tk.Text.Trim(), out k) && k >= 500 && k <= 80000) defKbps = k;
                defRes = Math.Max(0, r.SelectedIndex);
                defHdr = Math.Max(0, hdr.SelectedIndex);
                defEncoder = Math.Max(0, enc.SelectedIndex);
                defAudioOut = Math.Max(0, aud.SelectedIndex);
                defKeepTags = kTags.Checked;
                defKeepChapters = kChapters.Checked;
                defKeepCover = kCover.Checked;
                defKeepNames = kNames.Checked;
                defOutput = od;
                defAlwaysLog = tLog.Checked;
                defDeleteOldLogs = tOldLogs.Checked;
                defCrop = tCrop.Checked;
                defLimit = sLimit.Value;
                defReplace = tReplace.Checked;
                defRecycle = tRecycle.Checked;
                defUpdateCheck = tUpd.Checked;
                dlg.DialogResult = DialogResult.OK;
            };
            buttons.Controls.Add(bSave);
            buttons.Controls.Add(bCancel);
            outer.Controls.Add(buttons, 0, 1);
            dlg.AcceptButton = null;
            dlg.CancelButton = bCancel;
            dlg.FormClosed += delegate { HelpCard.HideNow(); };
            dlg.Shown += delegate { dlg.ActiveControl = tAudio; };

            // wide enough for the three columns and tall enough for everything (no scrolling) unless the screen is smaller
            int wantW = S(SettingsColW) * 3 + card.Padding.Horizontal + dlg.Padding.Horizontal + S(4);
            int contentH = g.GetPreferredSize(new Size(S(SettingsColW) * 3, 0)).Height;
            int wantH = contentH + card.Padding.Vertical + dlg.Padding.Vertical + S(36) + S(12) + S(8);
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            dlg.ClientSize = new Size(Math.Min(wantW, wa.Width - S(40)), Math.Min(wantH, wa.Height - S(60)));
            StyleTree(dlg, T.Back);
            dlg.HandleCreated += delegate
            {
                try
                {
                    int on = dark ? 1 : 0;
                    if (DwmSetWindowAttribute(dlg.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(dlg.Handle, 19, ref on, 4);
                    int caption = T.Back.R | (T.Back.G << 8) | (T.Back.B << 16);
                    DwmSetWindowAttribute(dlg.Handle, 35, ref caption, 4);
                    SetWindowTheme(card.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
                }
                catch { }
            };
            using (dlg)
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
            }
            SaveSettings();
            ApplyDefaults(false);
            ApplyLimitNow();
            SetStatus("Settings saved. They apply to movies you add from now on, and every time the app starts.", false);
            DeleteOldLogs();
        }

        // Puts the defaults into the main window. At start-up everything; after Save in Settings the parts that
        // can't change the movies already in the list: quality and resolution for new movies, and (when no encode
        // is running) the "remove" switches and the save location.
        private void ApplyDefaults(bool startup)
        {
            bool wasLoading = loadingSettings;
            loadingSettings = true;
            syncingQuality = true;
            try
            {
                defaultQuality = defQuality;
                bitrateKbps = defKbps;
                txtKbps.Text = defKbps.ToString();
                if (startup || lv.SelectedItems.Count == 0)
                {
                    cmbQuality.SelectedIndex = defQuality;
                    kbpsBox.Visible = defQuality == AvgBitrate;
                    cmbResolution.SelectedIndex = defRes;
                    cmbHdr.SelectedIndex = defHdr;
                }
                if (!IsRunning())
                {
                    chkTags.Checked = !defKeepTags;
                    chkChapters.Checked = !defKeepChapters;
                    chkCover.Checked = !defKeepCover;
                    chkNames.Checked = !defKeepNames;
                    if (defOutput.Length > 0) txtOut.Text = defOutput;
                    if (chkReplace.Checked != defReplace) chkReplace.Checked = defReplace;
                    cmbEncoder.SelectedIndex = defEncoder;
                }
                if (delHint != null)
                {
                    delHint.Text = DeleteHint();
                }
            }
            finally { syncingQuality = false; loadingSettings = wasLoading; }
            ShowUsageLimit();
            if (defAlwaysLog) ShowLog(true);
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
                        if (val == "Extreme") val = "VeryHigh";     // removed in 2.6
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
                    // the defaults from the Settings window
                    else if (key == "DefTickAudio") defTickAudio = val == "1";
                    else if (key == "DefTickSubs") defTickSubs = val == "1";
                    else if (key == "DefQuality")
                    {
                        int idx = val == "Bitrate" ? AvgBitrate : Array.IndexOf(QualityKeys, val);
                        if (idx >= 0) { defQuality = idx; haveDefaults = true; }
                    }
                    else if (key == "DefBitrate") { int k; if (int.TryParse(val, out k) && k >= 500 && k <= 80000) defKbps = k; }
                    else if (key == "DefResolution") { int idx = Array.IndexOf(ResolutionKeys, val); if (idx >= 0) defRes = idx; }
                    else if (key == "DefHdr") { int idx = Array.IndexOf(HdrKeys, val); if (idx >= 0) defHdr = idx; }
                    else if (key == "DefKeepTags") defKeepTags = val == "1";
                    else if (key == "DefKeepChapters") defKeepChapters = val == "1";
                    else if (key == "DefKeepCover") defKeepCover = val == "1";
                    else if (key == "DefKeepTrackNames") defKeepNames = val == "1";
                    else if (key == "DefOutputFolder") defOutput = val;
                    else if (key == "AlwaysShowLog") defAlwaysLog = val == "1";
                    else if (key == "DefReplace") defReplace = val == "1";
                    else if (key == "DefEncoder") { int idx = Array.IndexOf(EncoderKeys, val); if (idx >= 0) defEncoder = idx; }
                    else if (key == "DefAudio") { int idx = Array.IndexOf(AudioOutKeys, val); if (idx >= 0) defAudioOut = idx; }
                    else if (key == "RecycleSource") defRecycle = val != "0";
                    else if (key == "CheckUpdates") defUpdateCheck = val == "1";
                    else if (key == "DeleteOldLogs") defDeleteOldLogs = val == "1";
                    else if (key == "DefSubLang") { string l = NormalizeLang(val); defSubLang = l == null || l == "und" ? "" : l; }
                    else if (key == "RemoveBlackBars") defCrop = val != "0";
                    else if (key == "UsageLimit") { int lim; if (int.TryParse(val, out lim)) defLimit = Math.Max(50, Math.Min(100, (int)Math.Round(lim / 5.0) * 5)); }
                }
                // settings from before the Settings window: the last choices become the defaults
                if (!haveDefaults)
                {
                    defQuality = defaultQuality;
                    defKbps = bitrateKbps;
                    defRes = Math.Max(0, cmbResolution.SelectedIndex);
                    defKeepTags = !chkTags.Checked;
                    defKeepChapters = !chkChapters.Checked;
                    defKeepCover = !chkCover.Checked;
                    defKeepNames = !chkNames.Checked;
                    haveDefaults = true;
                }
                ApplyDefaults(true);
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
                    "LastInputDir=" + lastInputDir,
                    "DefTickAudio=" + (defTickAudio ? "1" : "0"),
                    "DefTickSubs=" + (defTickSubs ? "1" : "0"),
                    "DefQuality=" + (defQuality == AvgBitrate ? "Bitrate" : QualityKeys[defQuality]),
                    "DefBitrate=" + defKbps,
                    "DefResolution=" + ResolutionKeys[defRes],
                    "DefHdr=" + HdrKeys[defHdr],
                    "DefKeepTags=" + (defKeepTags ? "1" : "0"),
                    "DefKeepChapters=" + (defKeepChapters ? "1" : "0"),
                    "DefKeepCover=" + (defKeepCover ? "1" : "0"),
                    "DefKeepTrackNames=" + (defKeepNames ? "1" : "0"),
                    "DefOutputFolder=" + defOutput,
                    "AlwaysShowLog=" + (defAlwaysLog ? "1" : "0"),
                    "DefReplace=" + (defReplace ? "1" : "0"),
                    "DefEncoder=" + EncoderKeys[defEncoder],
                    "DefAudio=" + AudioOutKeys[defAudioOut],
                    "RecycleSource=" + (defRecycle ? "1" : "0"),
                    "CheckUpdates=" + (defUpdateCheck ? "1" : "0"),
                    "DeleteOldLogs=" + (defDeleteOldLogs ? "1" : "0"),
                    "RemoveBlackBars=" + (defCrop ? "1" : "0"),
                    "DefSubLang=" + defSubLang,
                    "UsageLimit=" + defLimit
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
        public Color Caution;   // the usage bars from 70% to 90%
        public Color Sel, SrcBar, Keep;   // selected row, the original-size bar, the size after encoding

        public static readonly Palette Dark = new Palette
        {
            // graphite with a purple accent, matching the logo
            Back = Color.FromArgb(21, 23, 27),
            Card = Color.FromArgb(28, 31, 36),
            Field = Color.FromArgb(35, 39, 46),
            Hover = Color.FromArgb(43, 47, 56),
            Border = Color.FromArgb(46, 50, 58),
            Line = Color.FromArgb(36, 39, 45),
            Text = Color.FromArgb(233, 235, 238),
            Muted = Color.FromArgb(141, 148, 158),
            Faint = Color.FromArgb(98, 104, 114),
            Accent = Color.FromArgb(139, 108, 240),
            AccentHover = Color.FromArgb(157, 130, 246),
            AccentSoft = Color.FromArgb(46, 39, 74),
            AccentText = Color.FromArgb(188, 168, 255),
            OnAccent = Color.White,
            Track = Color.FromArgb(56, 61, 71),
            Knob = Color.FromArgb(205, 209, 216),
            Running = Color.FromArgb(188, 168, 255),
            Good = Color.FromArgb(93, 199, 140),
            Bad = Color.FromArgb(240, 112, 112),
            Warn = Color.FromArgb(230, 162, 60),
            Caution = Color.FromArgb(234, 196, 72),
            Sel = Color.FromArgb(35, 37, 47),
            SrcBar = Color.FromArgb(52, 56, 65),
            Keep = Color.FromArgb(169, 140, 255)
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
            Warn = Color.FromArgb(166, 106, 6),
            Caution = Color.FromArgb(176, 128, 0),
            Sel = Color.FromArgb(234, 239, 252),
            SrcBar = Color.FromArgb(222, 225, 232),
            Keep = Color.FromArgb(37, 99, 235)
        };
    }

    // Segoe Fluent Icons (Windows 11) / Segoe MDL2 Assets (Windows 10) share these code points.
    internal static class Glyph
    {
        public const string Settings = "";
        public const string Add = "", NewFolder = "", Delete = "", Folder = "", Document = "";
        public const string Moon = "", Sun = "", Play = "", Stop = "", Switch = "";
        public const string ChevronUp = "", ChevronDown = "";
        public const string Pause = "";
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

        // a font, or the fallback when the family isn't installed (Windows then substitutes another one silently)
        internal static Font MakeFont(string family, float size, string fallback, FontStyle style)
        {
            Font f = new Font(family, size, style);
            if (!string.Equals(f.Name, family, StringComparison.OrdinalIgnoreCase)) { f.Dispose(); f = new Font(fallback, size, style); }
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

    // A flat pane (header, footer, the parts of the window) with hairlines on the chosen sides.
    // UseBack: the window colour instead of the slightly lighter pane colour.
    internal sealed class Bar : Panel
    {
        public bool BorderTop, BorderBottom, BorderLeft, UseBack;

        public Bar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(UseBack ? Ui.P.Back : Ui.P.Card);
            using (Pen pen = new Pen(Ui.P.Border))
            {
                if (BorderTop) e.Graphics.DrawLine(pen, 0, 0, Width, 0);
                if (BorderBottom) e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
                if (BorderLeft) e.Graphics.DrawLine(pen, 0, 0, 0, Height);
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

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        protected override void WndProc(ref Message m)
        {
            // The rows are always fitted to the width, so the list never scrolls sideways: while the window is being
            // resized the first column can be wider for a moment, and Windows would show a (white) horizontal bar.
            if (m.Msg == 0x0083 && IsHandleCreated)   // WM_NCCALCSIZE
            {
                int style = GetWindowLong(Handle, -16);   // GWL_STYLE
                if ((style & 0x00100000) != 0) SetWindowLong(Handle, -16, style & ~0x00100000);   // WS_HSCROLL
            }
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
        public int Tone;   // text-only buttons: 0 = normal text, 1 = muted (header links), 2 = accent (Add subtitle file, Change)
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
                if (Kind == BtnKind.Ghost && on && Tone == 1 && !hot) fg = p.Muted;
                if (Kind == BtnKind.Ghost && on && Tone == 2) fg = p.AccentText;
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
        public string Help;      // when set, an info dot after the text shows it on hover
        private bool helpHot;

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
            Rectangle dot = DotRect();
            Rectangle tr = new Rectangle(0, 0, (dot.IsEmpty ? track.X : dot.X) - Ui.S(dot.IsEmpty ? 8 : 4), Height);
            TextRenderer.DrawText(g, Text, Font, tr, fg, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            if (!dot.IsEmpty) InfoDot.DrawDot(g, dot, helpHot);
        }

        // right after the text, or as far right as the switch allows
        private Rectangle DotRect()
        {
            if (string.IsNullOrEmpty(Help)) return Rectangle.Empty;
            int d = Ui.S(18);
            int tw = TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, Height), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
            int maxX = Width - Ui.S(36) - Ui.S(2) - Ui.S(8) - d;
            return new Rectangle(Math.Min(tw + Ui.S(4), maxX), (Height - d) / 2, d, d);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Rectangle dot = DotRect();
            bool hot = !dot.IsEmpty && Rectangle.Inflate(dot, Ui.S(2), Ui.S(2)).Contains(e.Location);
            if (hot == helpHot) return;
            helpHot = hot;
            Cursor = hot ? Cursors.Help : Cursors.Hand;
            Invalidate();
            if (hot) HelpCard.ShowFor(this, dot, Help); else HelpCard.HideFor(this);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!helpHot) return;
            helpHot = false;
            Cursor = Cursors.Hand;
            Invalidate();
            HelpCard.HideFor(this);
        }

        // a click on the info dot doesn't flip the switch
        protected override void OnClick(EventArgs e)
        {
            if (helpHot) return;
            base.OnClick(e);
        }
    }

    // A small circled "i": hovering it (or tabbing to it) shows its Help text in a card.
    internal sealed class InfoDot : Control
    {
        public string Help;
        private bool hot;

        public InfoDot()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Help;
            Size = new Size(Ui.S(18), Ui.S(18));
        }

        internal static void DrawDot(Graphics g, Rectangle r, bool hot)
        {
            Palette p = Ui.P;
            TextRenderer.DrawText(g, "\uE946", Ui.IconFont(9.5f), r, hot ? p.AccentText : p.Faint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        private Rectangle Dot() { int d = Ui.S(18); return new Rectangle((Width - d) / 2, (Height - d) / 2, d, d); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : Ui.P.Card);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            bool lit = hot || (Focused && ShowFocusCues);
            if (Focused && ShowFocusCues) Ui.Stroke(e.Graphics, Rectangle.Inflate(Dot(), -Ui.S(1), -Ui.S(1)), Ui.S(8), Ui.P.Accent, 1.2f);
            DrawDot(e.Graphics, Dot(), lit);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); HelpCard.ShowFor(this, Dot(), Help); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); if (!Focused) HelpCard.HideFor(this); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); if (ShowFocusCues) HelpCard.ShowFor(this, Dot(), Help); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); if (!hot) HelpCard.HideFor(this); }
    }

    // The card an info dot shows: placed under the dot (above it near the bottom of the screen), never takes the focus.
    internal sealed class HelpCard : Form
    {
        private static HelpCard card;
        private Control owner;
        private string text = "";

        private HelpCard()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x00000080;   // WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW
                return cp;
            }
        }

        private static TextFormatFlags Flags { get { return TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding; } }

        internal static void ShowFor(Control c, Rectangle spot, string help)
        {
            if (c == null || string.IsNullOrEmpty(help) || !c.IsHandleCreated) return;
            Form top = c.FindForm();
            if (top == null) return;
            if (card == null || card.IsDisposed) card = new HelpCard();
            if (card.Owner != top) { card.Hide(); card.Owner = top; }
            card.owner = c;
            card.text = help;
            card.Font = top.Font;
            int pad = Ui.S(10), maxW = Ui.S(280);
            Size ts = TextRenderer.MeasureText(help, card.Font, new Size(maxW, int.MaxValue), Flags);
            Size size = new Size(Math.Min(maxW, ts.Width) + pad * 2, ts.Height + Ui.S(8) * 2);
            Rectangle s = c.RectangleToScreen(spot);
            Rectangle wa = Screen.FromControl(c).WorkingArea;
            int x = Math.Max(wa.Left + Ui.S(4), Math.Min(s.Left - Ui.S(6), wa.Right - size.Width - Ui.S(4)));
            int y = s.Bottom + Ui.S(6);
            if (y + size.Height > wa.Bottom - Ui.S(4)) y = s.Top - Ui.S(6) - size.Height;
            card.Bounds = new Rectangle(x, y, size.Width, size.Height);
            card.Invalidate();
            if (!card.Visible) card.Show(top);
        }

        internal static void HideFor(Control c)
        {
            if (card != null && !card.IsDisposed && card.owner == c) card.Hide();
        }

        internal static void HideNow()
        {
            if (card != null && !card.IsDisposed) card.Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Palette p = Ui.P;
            Graphics g = e.Graphics;
            g.Clear(p.Hover);
            using (Pen pen = new Pen(p.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            Rectangle r = new Rectangle(Ui.S(10), Ui.S(8), Width - Ui.S(20), Height - Ui.S(16));
            TextRenderer.DrawText(g, text, Font, r, p.Text, Flags);
        }
    }

    // A pick-one list: a column of rows with a hint on the right (quality), or a segmented strip (resolution).
    internal sealed class ChoiceList : Control
    {
        public bool Segmented;
        public bool FitText;   // segmented: each part as wide as its text needs, the spare room shared out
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
                int avail = Width - inset * 2;
                if (FitText && texts.Length > 0)
                {
                    using (Font bold = new Font(Font, FontStyle.Bold))
                    {
                        int[] tw = new int[texts.Length];
                        int sum = 0;
                        for (int j = 0; j < texts.Length; j++) { tw[j] = TextRenderer.MeasureText(texts[j], bold).Width; sum += tw[j]; }
                        int extra = Math.Max(0, (avail - sum) / texts.Length);
                        int x = inset;
                        for (int j = 0; j < i; j++) x += tw[j] + extra;
                        int wi = i == texts.Length - 1 ? inset + avail - x : tw[i] + extra;
                        return new Rectangle(x, inset, wi, Height - inset * 2 - 1);
                    }
                }
                int w = avail / Math.Max(1, texts.Length);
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
    // CPU, RAM and GPU of the whole PC as three labelled bars: purple below 70%, yellow up to 90%, red above.
    // A white line on the CPU and GPU bars marks the limit from Settings.
    internal sealed class UsageMeter : Control
    {
        private float cpu = -1;
        private float[] gpu = { -1 };
        private string[] gpuNames = { "GPU" };
        private double ramUsed, ramTotal;
        public int Limit = 100;

        public UsageMeter()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = WantHeight(3);
        }

        // three rows at full size; with more graphics cards the rows get a little lower so they still fit the pane
        private static int RowH(int rows) { return Ui.S(rows <= 3 ? 20 : 18); }
        private static int Gap(int rows) { return Ui.S(rows <= 3 ? 7 : 5); }
        private static int WantHeight(int rows) { return rows * RowH(rows) + (rows - 1) * Gap(rows); }

        public void SetValues(float cpuPct, double used, double total, float[] gpuPct, string[] names)
        {
            cpu = cpuPct;
            ramUsed = used;
            ramTotal = total;
            gpu = gpuPct ?? new float[] { -1 };
            if (names != null && names.Length > 0)
            {
                if (names.Length != gpuNames.Length) Height = WantHeight(2 + names.Length);
                gpuNames = names;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Palette p = Ui.P;
            Graphics g = e.Graphics;
            Color back = Parent != null ? Parent.BackColor : p.Card;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float ram = ramTotal > 0 ? (float)(ramUsed / ramTotal * 100) : -1;
            int rows = 2 + gpuNames.Length;
            Row(g, back, rows, 0, "CPU", cpu, cpu < 0 ? "–" : Math.Round(cpu) + "%", true);
            Row(g, back, rows, 1, "RAM", ram, ramTotal > 0 ? ramUsed.ToString("0.0") + " / " + ramTotal.ToString("0") + " GB" : "–", false);
            for (int k = 0; k < gpuNames.Length; k++)
            {
                float v = k < gpu.Length ? gpu[k] : -1;
                Row(g, back, rows, 2 + k, gpuNames[k], v, v == -2 ? "n/a" : v < 0 ? "–" : Math.Round(v) + "%", true);
            }
        }

        private void Row(Graphics g, Color back, int rows, int i, string name, float pct, string text, bool limitLine)
        {
            Palette p = Ui.P;
            bool dark = p == Palette.Dark;
            int h = RowH(rows), rad = Ui.S(4);
            Rectangle r = new Rectangle(0, i * (h + Gap(rows)), Width - 1, h);
            Ui.Fill(g, r, rad, Ui.Mix(p.Track, back, dark ? 0.55f : 0.6f));
            Color c = pct > 90 ? p.Bad : pct >= 70 ? p.Caution : p.Accent;
            if (pct > 0)
            {
                int w = (int)Math.Round(r.Width * Math.Min(100f, pct) / 100f);
                using (GraphicsPath clip = Ui.Round(r, rad))
                {
                    g.SetClip(clip);
                    using (SolidBrush b = new SolidBrush(Ui.Mix(c, back, dark ? 0.4f : 0.25f))) g.FillRectangle(b, r.X, r.Y, w, r.Height);
                    int nameEnd = Ui.S(8) + TextRenderer.MeasureText(name, Font).Width + Ui.S(4);
                    if (w >= nameEnd) using (SolidBrush b = new SolidBrush(c)) g.FillRectangle(b, r.X + w - Ui.S(2), r.Y, Ui.S(2), r.Height);
                    g.ResetClip();
                }
            }
            if (limitLine && Limit < 100)
            {
                int x = r.X + (int)Math.Round(r.Width * Limit / 100.0);
                using (Pen pen = new Pen(Ui.Mix(p.Text, back, 0.8f), Math.Max(1f, Ui.S(2) * 0.75f))) g.DrawLine(pen, x, r.Y, x, r.Bottom);
            }
            Rectangle tr = new Rectangle(r.X + Ui.S(8), r.Y, r.Width - Ui.S(16), r.Height);
            TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, name, Font, tr, p.Text, f | TextFormatFlags.Left);
            Color vc = pct >= 70 ? (dark ? Ui.Mix(c, Color.White, 0.6f) : Ui.Mix(c, Color.Black, 0.8f)) : p.Text;
            TextRenderer.DrawText(g, text, Font, tr, vc, f | TextFormatFlags.Right);
        }
    }

    // A slider in steps (the encoding limit in Settings): drag, click, or the arrow keys.
    internal sealed class FlatSlider : Control
    {
        private int value = 100;
        public int Minimum = 0, Maximum = 100, Step = 1;
        public event EventHandler ValueChanged;

        public FlatSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Height = Ui.S(30);
            Cursor = Cursors.Hand;
        }

        public int Value
        {
            get { return value; }
            set
            {
                int v = Minimum + (int)Math.Round((value - Minimum) / (double)Step) * Step;
                v = Math.Max(Minimum, Math.Min(Maximum, v));
                if (v == this.value) return;
                this.value = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        private Rectangle TrackRect()
        {
            int k = Ui.S(18), th = Ui.S(4);
            return new Rectangle(k / 2 + 1, (Height - th) / 2, Math.Max(1, Width - k - 2), th);
        }

        private void SetFromX(int x)
        {
            Rectangle t = TrackRect();
            double f = Math.Max(0, Math.Min(1, (x - t.X) / (double)t.Width));
            Value = Minimum + (int)Math.Round(f * (Maximum - Minimum));
        }

        protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) SetFromX(e.X); base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) SetFromX(e.X); base.OnMouseMove(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys k)
        {
            return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) Value = value - Step;
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) Value = value + Step;
            else if (e.KeyCode == Keys.Home) Value = Minimum;
            else if (e.KeyCode == Keys.End) Value = Maximum;
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Palette p = Ui.P;
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : p.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle t = TrackRect();
            Ui.Fill(g, t, t.Height / 2, p.Track);
            int x = t.X + (int)Math.Round(t.Width * (value - Minimum) / (double)Math.Max(1, Maximum - Minimum));
            if (x > t.X) Ui.Fill(g, new Rectangle(t.X, t.Y, x - t.X, t.Height), t.Height / 2, p.Accent);
            // a small tick for every step
            using (SolidBrush b = new SolidBrush(Ui.Mix(p.Muted, p.Card, 0.5f)))
                for (int v = Minimum; v <= Maximum; v += Step)
                {
                    int tx = t.X + (int)Math.Round(t.Width * (v - Minimum) / (double)Math.Max(1, Maximum - Minimum));
                    g.FillRectangle(b, tx, t.Bottom + Ui.S(5), 1, Ui.S(3));
                }
            int k = Ui.S(18);
            Rectangle knob = new Rectangle(x - k / 2, Height / 2 - k / 2 - Ui.S(1), k, k);
            using (SolidBrush b = new SolidBrush(p.Accent)) g.FillEllipse(b, knob);
            Rectangle inner = Rectangle.Inflate(knob, -Ui.S(5), -Ui.S(5));
            using (SolidBrush b = new SolidBrush(p.OnAccent)) g.FillEllipse(b, inner);
            if (Focused && ShowFocusCues)
                using (Pen pen = new Pen(p.Accent, 1.5f)) g.DrawEllipse(pen, Rectangle.Inflate(knob, Ui.S(3), Ui.S(3)));
        }
    }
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
    // The big line in the header: plain words and numbers (semibold), the size after encoding in the accent colour.
    internal sealed class SummaryLine : Control
    {
        private string[] texts = new string[0];
        private int[] kinds = new int[0];   // 0 = words, 1 = number, 2 = number in the accent colour
        private readonly Font words, nums;

        public SummaryLine()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            words = Ui.MakeFont("Bahnschrift", 19f, "Segoe UI", FontStyle.Regular);
            nums = Ui.MakeFont("Bahnschrift SemiBold", 19f, "Segoe UI Semibold", FontStyle.Regular);
        }

        public void Set(string[] t, int[] k)
        {
            texts = t;
            kinds = k;
            Text = string.Concat(t);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.P.Back);
            TextFormatFlags f = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Bottom;
            int x = 0;
            for (int i = 0; i < texts.Length && x < Width; i++)
            {
                Font fo = kinds[i] == 0 ? words : nums;
                Color c = kinds[i] == 2 ? Ui.P.Keep : (kinds[i] == 0 && texts.Length == 1 ? Ui.P.Muted : Ui.P.Text);
                // measured with a mark at the end so spaces at the end count
                int w = TextRenderer.MeasureText(g, texts[i] + "|", fo, Size.Empty, f).Width - TextRenderer.MeasureText(g, "|", fo, Size.Empty, f).Width;
                TextRenderer.DrawText(g, texts[i], fo, new Rectangle(x, 0, Math.Max(0, Width - x), Height - Ui.S(4)), c, f | TextFormatFlags.EndEllipsis);
                x += w;
            }
        }
    }}
