using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("RustDesk \u8FDE\u63A5\u6307\u793A\u5668")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]

static class Program
{
    static Form form;
    static Label lbl;
    static string posFile;
    static string cfgFile;
    static string lastText;
    static bool dragging;
    static Point dragOffset;

    static string curLog;
    static LogTail userTail;
    static LogTail svcTail;
    static string stateText = "\u25CF \u672A\u8FDE\u63A5";
    static string stateColor = "#6e7781";
    static int opacityPercent = 100;
    static bool wasRunning;
    static string logStatus = "等待日志";
    static readonly byte[] logBuffer = new byte[64 * 1024];
    static readonly List<Connection> history = new List<Connection>();
    static Task<List<Connection>> archivedHistory;
    static Form diagnostics;
    static Label diagnosticStatus;
    static Label diagnosticLatest;
    static Label diagnosticHistoryTitle;
    static DataGridView diagnosticHistory;
    static Connection[] displayedHistory;

    static string outKind;
    static string outColor;
    static bool outActive;
    static string inKind;
    static string inColor;

    const int HistoryLimit = 10;
    static readonly Regex connectionPattern = new Regex(
        @"(?:(?<elapsed>[0-9]+(?:\.[0-9]+)?)\s*(?<unit>ms|s)\s+)?used to establish\s+(?:(?<kind>IPv6|IPv4|Direct|Relay|WebSocket)\s+connection\b)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex incomingUdpPattern = new Regex(
        @"UDP punch confirmed by [0-9]+ bytes of peer data in (?<elapsed>[0-9]+(?:\.[0-9]+)?)(?<unit>ns|\u00B5s|ms|s)",
        RegexOptions.CultureInvariant);
    static readonly Regex incomingTcpPattern = new Regex(
        @"Punched tcp hole to (?<addr>[^,]+), connected on the punch itself",
        RegexOptions.CultureInvariant);
    static readonly Regex incomingRelayPattern = new Regex(
        @"create_relay requested from (?<addr>[^,]+), relay_server: ",
        RegexOptions.CultureInvariant);
    static readonly Regex incomingOpenPattern = new Regex(
        @"#(?<id>[0-9]+) Connection opened from (?<addr>\S+?)\.?\s*$",
        RegexOptions.CultureInvariant);
    static readonly Regex incomingClosedPattern = new Regex(
        @"#(?<id>[0-9]+) (?:Connection closed:|connection loop exited)",
        RegexOptions.CultureInvariant);

    [STAThread]
    static void Main()
    {
        bool created;
        Mutex mutex = new Mutex(true, "RustDesk-LinkIndicator", out created);
        if (!created) return;

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        string exeDir = Path.GetDirectoryName(Application.ExecutablePath);
        posFile = Path.Combine(exeDir, "rd-link-indicator.pos");
        cfgFile = Path.Combine(exeDir, "rd-link-indicator.cfg");
        curLog = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"RustDesk\log\RustDesk_rCURRENT.log");
        userTail = new LogTail(curLog);
        svcTail = new LogTail(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"ServiceProfiles\LocalService\AppData\Roaming\RustDesk\log\server\RustDesk_rCURRENT.log"));
        archivedHistory = Task.Factory.StartNew(() => ReadArchivedHistory());

        try
        {
            if (File.Exists(cfgFile))
            {
                int v;
                if (int.TryParse(File.ReadAllText(cfgFile).Trim(), out v) && v >= 10 && v <= 100)
                    opacityPercent = v;
            }
        }
        catch { }

        form = new Form();
        form.Text = "RustDesk 连接指示器";
        form.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        form.FormBorderStyle = FormBorderStyle.None;
        form.TopMost = true;
        form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.Manual;
        form.Size = new Size(160, 30);
        form.Padding = new Padding(6, 1, 6, 1);
        form.BackColor = ColorTranslator.FromHtml("#6e7781");
        form.Opacity = opacityPercent / 100.0;

        bool positioned = false;
        try
        {
            if (File.Exists(posFile))
            {
                string[] lines = File.ReadAllLines(posFile);
                if (lines.Length >= 2)
                {
                    form.Location = new Point(int.Parse(lines[0]), int.Parse(lines[1]));
                    positioned = true;
                }
            }
        }
        catch { }
        if (!positioned)
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            form.Location = new Point(wa.Right - 200, 20);
        }

        lbl = new Label();
        lbl.Dock = DockStyle.Fill;
        lbl.TextAlign = ContentAlignment.MiddleCenter;
        lbl.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular);
        lbl.ForeColor = Color.White;
        lbl.Text = stateText;
        lbl.Cursor = Cursors.SizeAll;
        form.Controls.Add(lbl);

        lbl.MouseDown += delegate(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                dragOffset = e.Location;
            }
        };
        lbl.MouseMove += delegate(object s, MouseEventArgs e)
        {
            if (dragging)
            {
                form.Left += e.X - dragOffset.X;
                form.Top += e.Y - dragOffset.Y;
            }
        };
        lbl.MouseUp += delegate { dragging = false; };

        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Font = new Font("Microsoft YaHei UI", 9f);
        ToolStripMenuItem diagnosticsItem = new ToolStripMenuItem("连接诊断和历史");
        diagnosticsItem.Click += delegate { ShowDiagnostics(); };
        menu.Items.Add(diagnosticsItem);
        ToolStripMenuItem relayTrafficItem = new ToolStripMenuItem("中继流量");
        relayTrafficItem.Click += delegate
        {
            using (RelayTrafficWindow traffic = new RelayTrafficWindow(form.Icon))
                traffic.ShowDialog(form);
        };
        menu.Items.Add(relayTrafficItem);
        menu.Items.Add(new ToolStripSeparator());

        ToolStripMenuItem autoItem = new ToolStripMenuItem("\u5F00\u673A\u81EA\u542F\u52A8");
        autoItem.Checked = File.Exists(StartupLnk());
        autoItem.Click += delegate
        {
            bool want = !autoItem.Checked;
            try { SetAutostart(want); autoItem.Checked = want; }
            catch { }
        };

        ToolStripMenuItem opItem = new ToolStripMenuItem("\u900F\u660E\u5EA6");
        int[] pcts = new int[] { 100, 90, 80, 70, 60, 50 };
        List<ToolStripMenuItem> opItems = new List<ToolStripMenuItem>();
        foreach (int p in pcts)
        {
            int pp = p;
            ToolStripMenuItem it = new ToolStripMenuItem(pp + "%");
            it.Checked = (pp == opacityPercent);
            it.Click += delegate
            {
                opacityPercent = pp;
                form.Opacity = pp / 100.0;
                foreach (ToolStripMenuItem o in opItems) o.Checked = (o == it);
                try { File.WriteAllText(cfgFile, pp.ToString()); }
                catch { }
            };
            opItems.Add(it);
            opItem.DropDownItems.Add(it);
        }

        menu.Items.Add(autoItem);
        menu.Items.Add(opItem);
        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem quit = new ToolStripMenuItem("\u9000\u51FA");
        quit.Click += delegate { form.Close(); };
        menu.Items.Add(quit);
        lbl.ContextMenuStrip = menu;

        form.FormClosing += delegate
        {
            try { File.WriteAllText(posFile, form.Left + "\r\n" + form.Top); }
            catch { }
        };

        PollLog();
        UpdateUi();

        System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        timer.Interval = 1000;
        timer.Tick += delegate { PollLog(); LoadArchivedHistory(); UpdateUi(); };
        timer.Start();

        Application.Run(form);
        GC.KeepAlive(mutex);
    }

    static string StartupLnk()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            "RustDesk\u76F4\u8FDE\u6307\u793A\u5668.lnk");
    }

    static void SetAutostart(bool enable)
    {
        string lnk = StartupLnk();
        if (!enable)
        {
            if (File.Exists(lnk)) File.Delete(lnk);
            return;
        }
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(t);
        object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
        Type sct = sc.GetType();
        sct.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { Application.ExecutablePath });
        sct.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(Application.ExecutablePath) });
        sct.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, new object[0]);
    }

    static void ShowDiagnostics()
    {
        Color ink = Color.FromArgb(31, 41, 55);
        Color muted = Color.FromArgb(71, 85, 105);
        using (Font uiFont = new Font("Microsoft YaHei UI", 10f))
        using (Font heading = new Font(uiFont, FontStyle.Bold))
        using (Form window = new Form())
        {
            window.Text = "RustDesk 连接诊断";
            window.Icon = form.Icon;
            window.Font = uiFont;
            window.ForeColor = ink;
            window.BackColor = Color.FromArgb(246, 248, 252);
            window.ClientSize = new Size(650, 540);
            window.MinimumSize = new Size(490, 410);
            window.StartPosition = FormStartPosition.CenterScreen;
            window.ShowInTaskbar = false;
            window.MinimizeBox = false;

            TableLayoutPanel layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(18)
            };
            for (int row = 0; row < 5; row++)
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            window.Controls.Add(layout);

            diagnosticStatus = new Label { AutoSize = true, Font = heading, Margin = new Padding(0, 0, 0, 5) };
            diagnosticLatest = new Label { AutoSize = true, ForeColor = muted, Margin = new Padding(0, 0, 0, 12) };
            layout.Controls.Add(diagnosticStatus, 0, 0);
            layout.Controls.Add(diagnosticLatest, 0, 1);
            Label pathTitle = new Label { Text = "日志路径", AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
            layout.Controls.Add(pathTitle, 0, 2);
            TextBox path = new TextBox
            {
                Text = curLog, AccessibleName = pathTitle.Text, ReadOnly = true,
                Dock = DockStyle.Top, BackColor = Color.White, Margin = new Padding(0, 0, 0, 16)
            };
            layout.Controls.Add(path, 0, 3);
            diagnosticHistoryTitle = new Label { AutoSize = true, Font = heading, Margin = new Padding(0, 0, 0, 5) };
            layout.Controls.Add(diagnosticHistoryTitle, 0, 4);

            diagnosticHistory = new DataGridView
            {
                AccessibleName = "最近连接记录",
                Dock = DockStyle.Fill, Margin = Padding.Empty,
                ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, MultiSelect = false, RowHeadersVisible = false,
                BackgroundColor = Color.White, GridColor = Color.FromArgb(223, 229, 238),
                BorderStyle = BorderStyle.FixedSingle, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                EnableHeadersVisualStyles = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
            };
            diagnosticHistory.DefaultCellStyle.Padding = new Padding(5, 1, 5, 1);
            diagnosticHistory.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(246, 248, 252);
            diagnosticHistory.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(233, 239, 248);
            diagnosticHistory.ColumnHeadersDefaultCellStyle.ForeColor = ink;
            diagnosticHistory.ColumnHeadersDefaultCellStyle.Font = heading;
            diagnosticHistory.Columns.Add("time", "建立时间");
            diagnosticHistory.Columns.Add("dir", "方向");
            diagnosticHistory.Columns.Add("kind", "连接类型");
            diagnosticHistory.Columns.Add("duration", "建立耗时");
            diagnosticHistory.Columns["time"].FillWeight = 125;
            diagnosticHistory.Columns["dir"].FillWeight = 50;
            diagnosticHistory.Columns["kind"].FillWeight = 85;
            diagnosticHistory.Columns["duration"].FillWeight = 65;
            foreach (DataGridViewColumn column in diagnosticHistory.Columns)
                column.SortMode = DataGridViewColumnSortMode.NotSortable;
            layout.Controls.Add(diagnosticHistory, 0, 5);

            Button close = new Button
            {
                Text = "关闭", AutoSize = true, Anchor = AnchorStyles.Right,
                DialogResult = DialogResult.OK, Margin = new Padding(0, 12, 0, 0)
            };
            layout.Controls.Add(close, 0, 6);
            window.AcceptButton = close;
            window.CancelButton = close;
            displayedHistory = null;
            diagnostics = window;
            try
            {
                RefreshDiagnostics();
                close.Select();
                window.ShowDialog(form);
            }
            finally
            {
                diagnostics = null;
                diagnosticStatus = diagnosticLatest = diagnosticHistoryTitle = null;
                diagnosticHistory = null;
                displayedHistory = null;
            }
        }
    }

    static void RefreshDiagnostics()
    {
        diagnosticStatus.Text = stateText + "　·　" + logStatus;
        diagnosticStatus.ForeColor = ColorTranslator.FromHtml(stateColor);
        string historyTitle = "最近 " + HistoryLimit + " 次连接";
        if (archivedHistory != null)
            historyTitle += "（正在读取历史日志）";
        else if (history.Count == 0)
            historyTitle += "（日志中暂无记录）";
        diagnosticHistoryTitle.Text = historyTitle;
        if (displayedHistory != null && history.SequenceEqual(displayedHistory))
            return;

        displayedHistory = history.ToArray();
        Connection latest = history.LastOrDefault();
        diagnosticLatest.Text = latest == null ? "最近一次连接　—"
            : "最近一次　" + latest.Direction + " " + latest.Kind + "　·　" + latest.DisplayDuration() + "　·　" + latest.DisplayTime();
        diagnosticHistory.Rows.Clear();
        for (int index = history.Count - 1; index >= 0; index--)
        {
            Connection entry = history[index];
            int row = diagnosticHistory.Rows.Add(entry.DisplayTime(), entry.Direction, entry.Kind, entry.DisplayDuration());
            diagnosticHistory.Rows[row].Cells["kind"].Style.ForeColor = ColorTranslator.FromHtml(entry.Color);
        }
        diagnosticHistory.ClearSelection();
    }

    static void UpdateUi()
    {
        if (stateText != lastText)
        {
            lastText = stateText;
            lbl.Text = stateText;
            form.BackColor = ColorTranslator.FromHtml(stateColor);
            FitWidth();
        }
        if (diagnostics != null)
            RefreshDiagnostics();
    }

    static void FitWidth()
    {
        int width = TextRenderer.MeasureText(lbl.Text, lbl.Font).Width + form.Padding.Horizontal + 14;
        if (width < 120)
            width = 120;
        Rectangle working = Screen.FromControl(form).WorkingArea;
        if (width > working.Width)
            width = working.Width;
        if (form.Width != width)
            form.Width = width;
    }

    static void PollLog()
    {
        Process[] processes = Process.GetProcessesByName("RustDesk");
        bool running = processes.Length > 0;
        foreach (Process process in processes)
            process.Dispose();

        if (running != wasRunning)
        {
            outActive = false;
            inKind = null;
            ResetTailState(userTail);
            ResetTailState(svcTail);
            wasRunning = running;
        }

        ReadTail(userTail);
        ReadTail(svcTail);
        ComputeState();

        if (!running)
            SetState("● RustDesk 未运行", "#8250df");
    }

    static void ResetTailState(LogTail tail)
    {
        tail.State.Reset();
        tail.Ids.Clear();
    }

    static void ComputeState()
    {
        bool incoming = userTail.Ids.Count > 0 || svcTail.Ids.Count > 0;
        if (incoming && inKind != null)
            SetState("● 被控·" + inKind, inColor);
        else if (outActive && outKind != null)
            SetState("● " + outKind, outColor);
        else
            SetState("● 未连接", "#6e7781");
    }

    static void ReadTail(LogTail tail)
    {
        bool main = ReferenceEquals(tail, userTail);
        try
        {
            FileInfo fi = new FileInfo(tail.Path);
            using (FileStream fs = new FileStream(tail.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long creation = fi.CreationTimeUtc.Ticks;
                long length = fs.Length;
                if (creation != tail.LastCreation || length < tail.Offset)
                {
                    tail.LastCreation = creation;
                    tail.Offset = 0;
                    tail.Lines.Reset();
                    ResetTailState(tail);
                }

                fs.Seek(tail.Offset, SeekOrigin.Begin);
                long remaining = Math.Min(length - tail.Offset, 512 * 1024);
                while (remaining > 0)
                {
                    int count = fs.Read(logBuffer, 0, (int)Math.Min(remaining, logBuffer.Length));
                    if (count == 0)
                        break;
                    if (main)
                        tail.Lines.Append(logBuffer, count, ScanUserLine);
                    else
                        tail.Lines.Append(logBuffer, count, delegate(string line) { ScanIncomingTail(tail, line); });
                    tail.Offset += count;
                    remaining -= count;
                }
                if (main)
                    logStatus = tail.Offset < length ? "正在追赶日志" : "日志读取正常";
            }
        }
        catch (FileNotFoundException)
        {
            if (!main) return;
            tail.LastCreation = 0;
            tail.Offset = 0;
            tail.Lines.Reset();
            ResetTailState(tail);
            logStatus = "日志文件尚未创建";
        }
        catch (DirectoryNotFoundException)
        {
            if (!main) return;
            tail.LastCreation = 0;
            tail.Offset = 0;
            tail.Lines.Reset();
            ResetTailState(tail);
            logStatus = "日志目录尚未创建";
        }
        catch (UnauthorizedAccessException) { if (main) logStatus = "没有权限读取日志"; }
        catch (SecurityException) { if (main) logStatus = "没有权限读取日志"; }
        catch (IOException) { if (main) logStatus = "暂时无法读取日志"; }
    }

    static void ScanUserLine(string line)
    {
        Connection entry = ParseConnection(line);
        if (entry != null)
        {
            AddConnection(history, entry);
            outActive = true;
            outKind = entry.Kind;
            outColor = entry.Color;
            return;
        }
        if (line.IndexOf("Video decoder loop exits", StringComparison.Ordinal) >= 0 ||
            line.IndexOf("Audio decoder loop exits", StringComparison.Ordinal) >= 0)
        {
            outActive = false;
            return;
        }
        ScanIncomingTail(userTail, line);
    }

    static void ScanIncomingTail(LogTail tail, string line)
    {
        bool closed = false;
        string closedId = null;
        Connection incoming = ParseIncoming(line, tail.State, ref closed, ref closedId);
        if (incoming != null)
        {
            AddConnection(history, incoming);
            if (incoming.ConnId != null)
                tail.Ids.Add(incoming.ConnId);
            inKind = incoming.Kind;
            inColor = incoming.Color;
            return;
        }
        if (closed && closedId != null)
            tail.Ids.Remove(closedId);
    }

    static Connection ParseIncoming(string line, IncomingScanState state, ref bool closed, ref string closedId)
    {
        Match match = incomingUdpPattern.Match(line);
        if (match.Success)
        {
            state.Kind = "直连";
            state.Color = "#1a7f37";
            state.Addr = null;
            state.ElapsedMs = ParseElapsed(match);
            state.When = DateTime.UtcNow;
            return null;
        }
        match = incomingTcpPattern.Match(line);
        if (match.Success)
        {
            state.Kind = "直连";
            state.Color = "#1a7f37";
            state.Addr = match.Groups["addr"].Value.Trim();
            state.ElapsedMs = null;
            state.When = DateTime.UtcNow;
            return null;
        }
        match = incomingRelayPattern.Match(line);
        if (match.Success)
        {
            state.Kind = "中继";
            state.Color = "#b4232c";
            state.Addr = match.Groups["addr"].Value.Trim();
            state.ElapsedMs = null;
            state.When = DateTime.UtcNow;
            return null;
        }
        match = incomingOpenPattern.Match(line);
        if (match.Success)
        {
            string addr = match.Groups["addr"].Value;
            string kind;
            string color;
            double? elapsed = null;
            bool pendingFresh = state.Kind != null &&
                (DateTime.UtcNow - state.When).TotalSeconds <= 120 &&
                (state.Addr == null || string.Equals(state.Addr, addr, StringComparison.OrdinalIgnoreCase));
            if (pendingFresh)
            {
                kind = state.Kind;
                color = state.Color;
                elapsed = state.ElapsedMs;
            }
            else
            {
                kind = "连接类型未知";
                color = "#805513";
            }
            if (pendingFresh && kind == "直连")
                kind = addr.StartsWith("[", StringComparison.Ordinal) || addr.IndexOf(':') != addr.LastIndexOf(':')
                    ? "直连 IPv6" : "直连 IPv4";
            state.Reset();

            Connection entry = new Connection();
            entry.Direction = "被控";
            entry.Kind = kind;
            entry.Color = color;
            entry.ElapsedMs = elapsed;
            entry.ConnId = match.Groups["id"].Value;
            entry.Time = ExtractTime(line);
            return entry;
        }
        match = incomingClosedPattern.Match(line);
        if (match.Success)
        {
            closed = true;
            closedId = match.Groups["id"].Value;
        }
        return null;
    }

    static double? ParseElapsed(Match match)
    {
        double value;
        if (!double.TryParse(match.Groups["elapsed"].Value, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value))
            return null;
        string unit = match.Groups["unit"].Value;
        if (unit == "s") return value * 1000;
        if (unit == "ms") return value;
        if (unit == "\u00B5s") return value / 1000;
        return value / 1000000;
    }

    static DateTimeOffset? ExtractTime(string line)
    {
        int bracket = line.IndexOf(']');
        DateTimeOffset timestamp;
        if (line.StartsWith("[", StringComparison.Ordinal) && bracket > 1 &&
            DateTimeOffset.TryParse(line.Substring(1, bracket - 1), CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out timestamp))
            return timestamp;
        return null;
    }

    static Connection ParseConnection(string line)
    {
        Match match = connectionPattern.Match(line);
        if (!match.Success)
            return null;

        Connection entry = new Connection();
        switch (match.Groups["kind"].Value.ToLowerInvariant())
        {
            case "ipv6": entry.Kind = "直连 IPv6"; entry.Color = "#1a7f37"; break;
            case "ipv4": entry.Kind = "直连 IPv4"; entry.Color = "#1a7f37"; break;
            case "direct": entry.Kind = "直连"; entry.Color = "#1a7f37"; break;
            case "relay": entry.Kind = "中继"; entry.Color = "#b4232c"; break;
            case "websocket": entry.Kind = "中继 WebSocket"; entry.Color = "#b4232c"; break;
            default: entry.Kind = "连接类型未知"; entry.Color = "#805513"; break;
        }

        double duration;
        if (double.TryParse(match.Groups["elapsed"].Value, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out duration))
        {
            entry.ElapsedMs = match.Groups["unit"].Value.Equals("s", StringComparison.OrdinalIgnoreCase)
                ? duration * 1000 : duration;
        }

        int bracket = line.IndexOf(']');
        DateTimeOffset timestamp;
        if (line.StartsWith("[", StringComparison.Ordinal) && bracket > 1 &&
            DateTimeOffset.TryParse(line.Substring(1, bracket - 1), CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out timestamp))
        {
            entry.Time = timestamp;
        }
        return entry;
    }

    static List<Connection> ReadArchivedHistory()
    {
        List<Connection> result = new List<Connection>();
        List<FileInfo> files = new List<FileInfo>();
        CollectArchiveFiles(Path.GetDirectoryName(curLog), files, curLog);
        CollectArchiveFiles(Path.GetDirectoryName(svcTail.Path), files, svcTail.Path);
        files.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });

        foreach (FileInfo file in files)
        {
            List<Connection> fileEntries = new List<Connection>();
            try
            {
                IncomingScanState fileState = new IncomingScanState();
                using (FileStream stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        Connection entry = ParseConnection(line);
                        if (entry != null)
                        {
                            AddConnection(fileEntries, entry);
                            continue;
                        }
                        bool closed = false;
                        string closedId = null;
                        Connection incoming = ParseIncoming(line, fileState, ref closed, ref closedId);
                        if (incoming != null)
                            AddConnection(fileEntries, incoming);
                    }
                }
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            catch (SecurityException) { continue; }

            foreach (Connection entry in result)
                AddConnection(fileEntries, entry);
            result = fileEntries;
            if (result.Count >= HistoryLimit)
                break;
        }
        return result;
    }

    static void CollectArchiveFiles(string dir, List<FileInfo> files, string exclude)
    {
        try
        {
            DirectoryInfo directory = new DirectoryInfo(dir);
            foreach (FileInfo file in directory.EnumerateFiles("RustDesk_r*.log"))
            {
                if (!file.FullName.Equals(exclude, StringComparison.OrdinalIgnoreCase))
                    files.Add(file);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
    }

    static void LoadArchivedHistory()
    {
        if (archivedHistory == null || !archivedHistory.IsCompleted)
            return;

        List<Connection> merged = archivedHistory.Result;
        foreach (Connection entry in history)
            AddConnection(merged, entry);
        history.Clear();
        history.AddRange(merged);
        archivedHistory = null;
    }

    static void AddConnection(List<Connection> entries, Connection entry)
    {
        if (entry.Time.HasValue && entries.Any(previous => previous.Time == entry.Time &&
            previous.Kind == entry.Kind && previous.ElapsedMs == entry.ElapsedMs &&
            previous.Direction == entry.Direction))
            return;

        entries.Add(entry);
        if (entries.Count > HistoryLimit)
            entries.RemoveAt(0);
    }

    static void SetState(string text, string color)
    {
        stateText = text;
        stateColor = color;
    }

    sealed class Connection
    {
        public DateTimeOffset? Time;
        public double? ElapsedMs;
        public string Kind;
        public string Color;
        public string Direction = "主控";
        public string ConnId;

        public string DisplayTime()
        {
            return Time.HasValue ? Time.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "时间未知";
        }

        public string DisplayDuration()
        {
            if (!ElapsedMs.HasValue)
                return "—";
            return ElapsedMs.Value >= 1000
                ? (ElapsedMs.Value / 1000).ToString("0.###", CultureInfo.InvariantCulture) + " s"
                : ElapsedMs.Value.ToString("0.##", CultureInfo.InvariantCulture) + " ms";
        }
    }

    sealed class IncomingScanState
    {
        public string Kind;
        public string Color;
        public string Addr;
        public double? ElapsedMs;
        public DateTime When;

        public void Reset()
        {
            Kind = null;
            Color = null;
            Addr = null;
            ElapsedMs = null;
            When = DateTime.MinValue;
        }
    }

    sealed class LogTail
    {
        public readonly string Path;
        public long Offset;
        public long LastCreation;
        public readonly LogLines Lines = new LogLines();
        public readonly IncomingScanState State = new IncomingScanState();
        public readonly HashSet<string> Ids = new HashSet<string>();

        public LogTail(string path)
        {
            Path = path;
        }
    }

    sealed class LogLines
    {
        const int MaxLineBytes = 64 * 1024;
        readonly MemoryStream partialLine = new MemoryStream();
        bool oversized;

        public void Append(byte[] bytes, int count, Action<string> onLine)
        {
            int start = 0;
            while (start < count)
            {
                int newline = Array.IndexOf(bytes, (byte)'\n', start, count - start);
                int length = (newline < 0 ? count : newline) - start;
                if (!oversized && partialLine.Length + length <= MaxLineBytes)
                    partialLine.Write(bytes, start, length);
                else
                    oversized = true;

                if (newline < 0)
                    break;
                if (!oversized)
                {
                    string line = Encoding.UTF8.GetString(partialLine.GetBuffer(), 0, (int)partialLine.Length);
                    onLine(line.TrimStart('\uFEFF').TrimEnd('\r'));
                }
                Reset();
                start = newline + 1;
            }
        }

        public void Reset()
        {
            partialLine.SetLength(0);
            oversized = false;
        }
    }
}

sealed class RelayTrafficWindow : Form
{
    readonly Label status;
    readonly DataGridView table;
    readonly Button refresh;
    readonly System.Windows.Forms.Timer refreshTimer;
    bool fetching;

    public RelayTrafficWindow(Icon icon)
    {
        Text = "RustDesk 中继流量";
        Icon = icon;
        Font = new Font("Microsoft YaHei UI", 10f);
        ForeColor = Color.FromArgb(31, 41, 55);
        BackColor = Color.FromArgb(246, 248, 252);
        ClientSize = new Size(650, 480);
        MinimumSize = new Size(510, 400);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        MinimizeBox = false;

        TableLayoutPanel layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(18)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);
        status = new Label
        {
            Text = "正在读取服务器统计…", AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105), Margin = new Padding(0, 0, 0, 12)
        };
        layout.Controls.Add(status, 0, 0);

        table = new DataGridView
        {
            AccessibleName = "已结束的中继会话",
            Dock = DockStyle.Fill, Margin = Padding.Empty, ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
            BackgroundColor = Color.White, BorderStyle = BorderStyle.FixedSingle,
            GridColor = Color.FromArgb(223, 229, 238), EnableHeadersVisualStyles = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect
        };
        table.DefaultCellStyle.Padding = new Padding(5, 1, 5, 1);
        table.AlternatingRowsDefaultCellStyle.BackColor = BackColor;
        table.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(233, 239, 248);
        table.Columns.Add("ended", "结束时间");
        table.Columns.Add("volume", "中继转发量");
        table.Columns.Add("duration", "会话时长");
        table.Columns.Add("rate", "平均速率");
        table.Columns["ended"].FillWeight = 150;
        foreach (DataGridViewColumn column in table.Columns)
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
        layout.Controls.Add(table, 0, 1);

        FlowLayoutPanel actions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
            Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0)
        };
        Button close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.Cancel };
        refresh = new Button { Text = "刷新", AutoSize = true };
        refresh.Click += RefreshTraffic;
        actions.Controls.Add(close);
        actions.Controls.Add(refresh);
        layout.Controls.Add(actions, 0, 2);
        CancelButton = close;

        refreshTimer = new System.Windows.Forms.Timer { Interval = 30000 };
        refreshTimer.Tick += RefreshTraffic;
        Shown += delegate { RefreshTraffic(this, EventArgs.Empty); refreshTimer.Start(); };
        FormClosed += delegate { refreshTimer.Dispose(); };
    }

    async void RefreshTraffic(object sender, EventArgs args)
    {
        if (fetching)
            return;
        fetching = true;
        refresh.Enabled = false;
        try
        {
            List<RelayTrafficRecord> records = await Task.Run(() => RelayTrafficFeed.Read());
            if (IsDisposed || Disposing)
                return;
            table.Rows.Clear();
            foreach (RelayTrafficRecord record in records)
            {
                string duration = record.DurationMs >= 60000
                    ? (record.DurationMs / 60000.0).ToString("0.##") + " 分钟"
                    : (record.DurationMs / 1000.0).ToString("0.###") + " 秒";
                table.Rows.Add(record.Ended.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    FormatUnit(record.Bytes, 1024, "B", "KiB", "MiB", "GiB", "TiB"),
                    duration, FormatUnit(record.AverageBps, 1000, "bit/s", "kbit/s", "Mbit/s", "Gbit/s", "Tbit/s"));
            }
            table.ClearSelection();
            status.Text = records.Count == 0
                ? "已连接 · 近 7 天暂无已结束的中继会话"
                : "近 7 天中继会话 · " + records.Count + " 条 · 更新于 " + DateTime.Now.ToString("HH:mm:ss");
        }
        catch (Exception error)
        {
            if (!IsDisposed && !Disposing)
                status.Text = error.GetBaseException().Message + (table.Rows.Count > 0 ? " · 保留上次结果" : "");
        }
        finally
        {
            fetching = false;
            if (!IsDisposed && !Disposing)
                refresh.Enabled = true;
        }
    }

    static string FormatUnit(ulong value, int divisor, params string[] units)
    {
        double amount = value;
        int unit = 0;
        while (amount >= divisor && unit < units.Length - 1)
        {
            amount /= divisor;
            unit++;
        }
        return amount.ToString("0.##") + " " + units[unit];
    }
}

sealed class RelayTrafficRecord
{
    public DateTimeOffset Ended;
    public ulong Bytes;
    public ulong DurationMs;
    public ulong AverageBps;
}

static class RelayTrafficFeed
{
    public static List<RelayTrafficRecord> Read()
    {
        string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RustDeskLinkIndicator");
        string source = Path.Combine(settings, "relay-source.txt");
        string identity = Path.Combine(settings, "relay-feed-ed25519");
        if (!File.Exists(source) || !File.Exists(identity))
            throw new InvalidOperationException("尚未配置中继统计的只读 SSH 连接");
        string host = File.ReadAllText(source).Trim();
        if (!Regex.IsMatch(host, @"\A[A-Za-z0-9][A-Za-z0-9.-]{0,252}\z"))
            throw new InvalidOperationException("中继统计服务器地址无效");
        string ssh = Path.Combine(Environment.SystemDirectory, @"OpenSSH\ssh.exe");
        if (!File.Exists(ssh))
            throw new InvalidOperationException("找不到 Windows OpenSSH 客户端");

        ProcessStartInfo start = new ProcessStartInfo(ssh)
        {
            Arguments = "-F none -T -o BatchMode=yes -o IdentitiesOnly=yes -o StrictHostKeyChecking=yes"
                + " -o ConnectTimeout=8 -l rd-relay-stats -i \"" + identity + "\" " + host,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using (Process process = Process.Start(start))
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                throw new IOException("读取中继统计超时");
            }
            Task.WaitAll(output, errors);
            if (process.ExitCode != 0)
                throw new IOException("无法通过只读 SSH 读取中继统计");
            return Parse(output.Result);
        }
    }

    internal static List<RelayTrafficRecord> Parse(string text)
    {
        List<RelayTrafficRecord> records = new List<RelayTrafficRecord>();
        using (StringReader reader = new StringReader(text))
        {
            if (reader.ReadLine() != "rd-relay-traffic-v1")
                throw new FormatException("服务器返回的中继统计格式不受支持");

            string line;
            while ((line = reader.ReadLine()) != null)
            {
                string[] fields = line.Split('\t');
                RelayTrafficRecord record = new RelayTrafficRecord();
                if (records.Count >= 30 || fields.Length != 4 ||
                    !TryParseTimestamp(fields[0], out record.Ended) ||
                    !ulong.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out record.Bytes) ||
                    !ulong.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out record.DurationMs) ||
                    !ulong.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out record.AverageBps))
                    throw new FormatException("服务器返回的中继统计记录无效");
                records.Add(record);
            }
        }
        return records.OrderByDescending(record => record.Ended).ToList();
    }

    static bool TryParseTimestamp(string timestamp, out DateTimeOffset ended)
    {
        // Docker emits up to 9 fractional digits; DateTimeOffset stores 7.
        string normalized = Regex.Replace(timestamp, @"(\.\d{7})\d+(?=Z$)", "$1");
        return DateTimeOffset.TryParseExact(normalized, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out ended);
    }
}
