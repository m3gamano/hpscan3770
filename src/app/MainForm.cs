// The scanner app's main window: the Scan tab (preview, settings, Scan/Copy) and the Config tab (button actions, Windows setup).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using HpCommon;

namespace HpScanApp
{
    /// <summary>The scanner app: a "Scan" tab (preview, settings, output, Scan and Copy) and a "Config" tab (hardware buttons, Windows setup).</summary>
    public sealed class MainForm : Form
    {
        /// <summary>The controls that edit one hardware button's action.</summary>
        private class Row
        {
            public string Button;
            public ComboBox Action;
            public TextBox Program;
            public TextBox Args;
            public Button Browse;
            public Button Test;
            public CheckBox NoScan;
            public Label Result;
        }

        private const int FormWidth = 660;
        private const int FormHeight = 640;

        // Display names and settings keys of the button actions; the two arrays are index-aligned.
        private static readonly string[] ActionNames = { "None", "Scan", "Copy", "Open app", "Run command" };
        private static readonly string[] ActionKeys = { "none", "scan", "copy", "open", "command" };

        // Settings keys of the output formats; index-aligned with the format combo (the key is also the file extension).
        private static readonly string[] FormatKeys = { "tif", "png", "jpg", "pdf" };

        private static readonly string[] PresetNames = { "Whole glass", "A4 (210 x 297)", "A5 (148 x 210)", "Letter (215.9 x 279.4)", "Photo 10 x 15 cm", "Custom" };

        // Preset scan areas in mm as { left, top, width, height }; index-aligned with PresetNames (the last, "Custom", has none).
        private static readonly double[][] PresetMm =
        {
            new[] { 0, 0, 215.9, 297.2 },
            new[] { 0, 0, 210, 297.0 },
            new[] { 0, 0, 148, 210.0 },
            new[] { 0, 0, 215.9, 279.4 },
            new[] { 0, 0, 100, 150.0 }
        };

        private readonly ToolTip _tips = new ToolTip();
        private readonly List<Row> _rows = new List<Row>();

        private Settings _settings;
        private TabControl _tabs;

        // True while the code (not the user) changes the controls, so change handlers do not feed back.
        private bool _syncing;

        // Scan tab
        private ComboBox _dpiCombo;
        private NumericUpDown _leftBox;
        private NumericUpDown _topBox;
        private NumericUpDown _widthBox;
        private NumericUpDown _heightBox;
        private NumericUpDown _copiesBox;
        private ComboBox _modeCombo;
        private ComboBox _depthCombo;
        private ComboBox _presetCombo;
        private ComboBox _formatCombo;
        private ComboBox _printerCombo;
        private TextBox _folderText;
        private TextBox _patternText;
        private CheckBox _showCheck;
        private CheckBox _openCheck;
        private CheckBox _fitCheck;
        private Label _infoLabel;
        private Label _statusLabel;
        private Label _ageLabel;
        private AreaPane _pane;
        private Button _scanButton;
        private Button _copyButton;
        private Button _cancelButton;
        private Button _previewButton;
        private ProgressBar _progress;

        // Config tab
        private CheckBox _openOnConnectCheck;
        private Label _regStatusLabel;
        private Label _twainStatusLabel;
        private TextBox _othersText;
        private Button _registerButton;
        private Button _unregisterButton;
        private Button _installButton;
        private Button _removeButton;

        // Background work
        private Runner _runner;
        private Job _previewJob;
        private System.Windows.Forms.Timer _previewTimer;
        private bool _busy;

        /// <summary>Builds both tabs, loads the saved settings into them and wires the events.</summary>
        public MainForm()
        {
            _settings = Settings.Load();
            Text = "HP Scanjet 3770";
            ClientSize = new Size(FormWidth, FormHeight);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);
            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
                // No icon is not worth failing the window for.
            }

            _tabs = new TabControl { Left = 0, Top = 0, Width = FormWidth, Height = FormHeight };
            TabPage scanPage = new TabPage("Scan");
            TabPage configPage = new TabPage("Config");
            _tabs.TabPages.Add(scanPage);
            _tabs.TabPages.Add(configPage);
            Controls.Add(_tabs);
            BuildScan(scanPage);
            BuildConfig(configPage);
            LoadScan();
            LoadConfig();

            _previewTimer = new System.Windows.Forms.Timer { Interval = 150 };
            _previewTimer.Tick += (o, e) => PreviewTick();
            FormClosing += OnClosing;
            Shown += delegate { RefreshStatus(); };
        }

        private static Label AddLabel(Control parent, string text, int x, int y, int width = 80)
        {
            // Top + 3 lines the text up with the baseline of the neighbouring edit controls.
            Label label = new Label { Text = text, Left = x, Top = y + 3, Width = width, AutoSize = false };
            parent.Controls.Add(label);
            return label;
        }

        private static NumericUpDown AddNumeric(Control parent, int x, int y, int width, decimal min, decimal max, int decimals)
        {
            NumericUpDown box = new NumericUpDown { Left = x, Top = y, Width = width, Minimum = min, Maximum = max, DecimalPlaces = decimals };
            parent.Controls.Add(box);
            return box;
        }

        private static ComboBox AddCombo(Control parent, int x, int y, int width, params string[] items)
        {
            ComboBox combo = new ComboBox { Left = x, Top = y, Width = width, DropDownStyle = ComboBoxStyle.DropDownList };
            combo.Items.AddRange(items);
            parent.Controls.Add(combo);
            return combo;
        }

        private static GroupBox AddGroup(Control parent, string text, int x, int y, int width, int height)
        {
            GroupBox group = new GroupBox { Text = text, Left = x, Top = y, Width = width, Height = height };
            parent.Controls.Add(group);
            return group;
        }

        // ================= Scan tab =================

        private void BuildScan(TabPage page)
        {
            GroupBox group = AddGroup(page, "Scanner", 8, 6, 340, 196);
            AddLabel(group, "Resolution", 10, 22);
            _dpiCombo = AddCombo(group, 90, 22, 90, HpCommon.Dpi.Labels);
            AddLabel(group, "dpi", 186, 22, 30);
            AddLabel(group, "Colour", 10, 52);
            _modeCombo = AddCombo(group, 90, 52, 70, "Colour", "Gray");
            AddLabel(group, "Depth", 168, 52, 40);
            _depthCombo = AddCombo(group, 210, 52, 70, "24 bit", "48 bit");
            AddLabel(group, "Area", 10, 82);
            _presetCombo = AddCombo(group, 90, 82, 240, PresetNames);
            AddLabel(group, "Left / top mm", 10, 112, 80);
            _leftBox = AddNumeric(group, 90, 112, 70, 0, 216, 1);
            _topBox = AddNumeric(group, 170, 112, 70, 0, 298, 1);
            AddLabel(group, "Size (w / h)", 10, 140, 80);
            _widthBox = AddNumeric(group, 90, 140, 70, 2, 216, 1);
            _heightBox = AddNumeric(group, 170, 140, 70, 2, 298, 1);
            _infoLabel = new Label { Left = 10, Top = 168, Width = 320, Height = 22, AutoSize = false, ForeColor = SystemColors.GrayText };
            group.Controls.Add(_infoLabel);

            group = AddGroup(page, "Output", 8, 208, 340, 148);
            AddLabel(group, "Folder", 10, 22, 50);
            _folderText = new TextBox { Left = 62, Top = 22, Width = 224 };
            group.Controls.Add(_folderText);
            Button browseButton = new Button { Text = "...", Left = 292, Top = 21, Width = 38 };
            group.Controls.Add(browseButton);
            browseButton.Click += delegate { BrowseForFolder(); };
            AddLabel(group, "Name", 10, 52, 50);
            _patternText = new TextBox { Left = 62, Top = 52, Width = 268 };
            group.Controls.Add(_patternText);
            AddLabel(group, "Format", 10, 82, 50);
            _formatCombo = AddCombo(group, 62, 82, 110, "TIFF", "PNG", "JPEG", "PDF");
            Label patternHint = new Label { Text = "{date} is replaced by date and time", Left = 180, Top = 85, Width = 155, ForeColor = SystemColors.GrayText };
            group.Controls.Add(patternHint);
            _showCheck = new CheckBox { Text = "Show in Explorer", Left = 10, Top = 112, Width = 150 };
            group.Controls.Add(_showCheck);
            _openCheck = new CheckBox { Text = "Open the file", Left = 180, Top = 112, Width = 150 };
            group.Controls.Add(_openCheck);

            group = AddGroup(page, "Copy", 8, 362, 340, 84);
            AddLabel(group, "Printer", 10, 22, 50);
            _printerCombo = AddCombo(group, 62, 22, 268);
            _printerCombo.Items.Add("(default printer)");
            try
            {
                foreach (string printer in PrinterSettings.InstalledPrinters)
                {
                    _printerCombo.Items.Add(printer);
                }
            }
            catch
            {
                // Printer enumeration can fail (spooler stopped); the default entry still works.
            }

            AddLabel(group, "Copies", 10, 52, 50);
            _copiesBox = AddNumeric(group, 62, 52, 50, 1, 99, 0);
            _fitCheck = new CheckBox { Text = "Fit to page", Left = 140, Top = 52, Width = 120 };
            group.Controls.Add(_fitCheck);

            _pane = new AreaPane { Left = 360, Top = 10, Width = 276, Height = 380 };
            page.Controls.Add(_pane);
            _previewButton = new Button { Text = "Preview", Left = 360, Top = 396, Width = 90, Height = 26 };
            page.Controls.Add(_previewButton);
            _ageLabel = new Label { Left = 456, Top = 401, Width = 190, ForeColor = SystemColors.GrayText };
            page.Controls.Add(_ageLabel);
            Label dragTip = new Label { Text = "Drag on the preview to select an area.", Left = 360, Top = 426, Width = 280, ForeColor = SystemColors.GrayText };
            page.Controls.Add(dragTip);

            _progress = new ProgressBar { Left = 8, Top = 462, Width = 628, Height = 18, Maximum = 100 };
            page.Controls.Add(_progress);
            _statusLabel = new Label { Left = 8, Top = 484, Width = 628, Height = 34, AutoSize = false };
            page.Controls.Add(_statusLabel);
            _scanButton = new Button { Text = "Scan", Left = 8, Top = 524, Width = 200, Height = 56, Font = new Font("Segoe UI", 14f, FontStyle.Bold) };
            page.Controls.Add(_scanButton);
            _copyButton = new Button { Text = "Copy", Left = 218, Top = 524, Width = 200, Height = 56, Font = new Font("Segoe UI", 14f, FontStyle.Bold) };
            page.Controls.Add(_copyButton);
            _cancelButton = new Button { Text = "Cancel", Left = 436, Top = 524, Width = 100, Height = 56, Enabled = false };
            page.Controls.Add(_cancelButton);

            _scanButton.Click += delegate { StartAction("scan"); };
            _copyButton.Click += delegate { StartAction("copy"); };
            _cancelButton.Click += delegate
            {
                CancelWork();
                _statusLabel.Text = "Cancelling...";
            };
            _previewButton.Click += delegate { StartPreview(); };
            _pane.Changed += delegate { OnPaneChanged(); };

            // Typing in any area box moves the selection on the preview and switches the preset to "Custom".
            EventHandler areaFieldChanged = delegate
            {
                if (_syncing)
                {
                    return;
                }

                _syncing = true;
                _pane.SetRect((double)_leftBox.Value, (double)_topBox.Value, (double)_widthBox.Value, (double)_heightBox.Value);
                _presetCombo.SelectedIndex = PresetNames.Length - 1;
                _syncing = false;
                ReadScan();
            };
            _leftBox.ValueChanged += areaFieldChanged;
            _topBox.ValueChanged += areaFieldChanged;
            _widthBox.ValueChanged += areaFieldChanged;
            _heightBox.ValueChanged += areaFieldChanged;

            _presetCombo.SelectedIndexChanged += delegate { OnPresetChanged(); };

            // The depth list depends on the colour mode; rebuild it without triggering a settings read.
            _modeCombo.SelectedIndexChanged += delegate
            {
                bool wasSyncing = _syncing;
                _syncing = true;
                DepthItems(_modeCombo, _depthCombo);
                _syncing = wasSyncing;
            };

            EventHandler anyFieldChanged = delegate
            {
                if (!_syncing)
                {
                    ReadScan();
                }
            };
            _dpiCombo.SelectedIndexChanged += anyFieldChanged;
            _modeCombo.SelectedIndexChanged += anyFieldChanged;
            _depthCombo.SelectedIndexChanged += anyFieldChanged;
            _folderText.TextChanged += anyFieldChanged;
            _patternText.TextChanged += anyFieldChanged;
            _formatCombo.SelectedIndexChanged += anyFieldChanged;
            _showCheck.CheckedChanged += anyFieldChanged;
            _openCheck.CheckedChanged += anyFieldChanged;
            _printerCombo.SelectedIndexChanged += anyFieldChanged;
            _copiesBox.ValueChanged += anyFieldChanged;
            _fitCheck.CheckedChanged += anyFieldChanged;

            DateTime when;
            Bitmap cached = PreviewCache.LoadPreview(out when);
            if (cached != null)
            {
                _pane.Preview = cached;
            }

            _ageLabel.Text = PreviewCache.Age(when);
        }

        private void BrowseForFolder()
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog { SelectedPath = _folderText.Text })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _folderText.Text = dialog.SelectedPath;
                }
            }
        }

        /// <summary>The user dragged a new selection on the preview: copy it into the area boxes.</summary>
        private void OnPaneChanged()
        {
            if (_syncing)
            {
                return;
            }

            _syncing = true;
            _leftBox.Value = Clamp(_leftBox, _pane.L);
            _topBox.Value = Clamp(_topBox, _pane.T);
            _widthBox.Value = Clamp(_widthBox, _pane.W);
            _heightBox.Value = Clamp(_heightBox, _pane.H);
            _presetCombo.SelectedIndex = PresetNames.Length - 1;
            _syncing = false;
            ReadScan();
        }

        /// <summary>A preset area was picked: copy it into the boxes and onto the preview.</summary>
        private void OnPresetChanged()
        {
            int index = _presetCombo.SelectedIndex;
            if (_syncing || index < 0 || index >= PresetMm.Length)
            {
                return;
            }

            _syncing = true;
            double[] rect = PresetMm[index];
            _leftBox.Value = Clamp(_leftBox, rect[0]);
            _topBox.Value = Clamp(_topBox, rect[1]);
            _widthBox.Value = Clamp(_widthBox, rect[2]);
            _heightBox.Value = Clamp(_heightBox, rect[3]);
            _pane.SetRect(rect[0], rect[1], rect[2], rect[3]);
            _syncing = false;
            ReadScan();
        }

        /// <summary>Rounds to one decimal and limits the value to the box's range, so assigning it cannot throw.</summary>
        private static decimal Clamp(NumericUpDown box, double value)
        {
            decimal rounded = (decimal)Math.Round(value, 1);
            return Math.Max(box.Minimum, Math.Min(box.Maximum, rounded));
        }

        /// <summary>Copies the saved scan and copy settings into the Scan tab controls.</summary>
        private void LoadScan()
        {
            _syncing = true;
            ScanCfg scan = _settings.Scan;
            _dpiCombo.SelectedIndex = HpCommon.Dpi.SnapIndex(scan.XDpi, scan.YDpi);
            _modeCombo.SelectedIndex = scan.Mode == "gray" ? 1 : 0;
            _depthCombo.SelectedIndex = scan.Bits == 16 ? 1 : 0;
            _leftBox.Value = Clamp(_leftBox, scan.X);
            _topBox.Value = Clamp(_topBox, scan.Y);
            _widthBox.Value = Clamp(_widthBox, scan.W);
            _heightBox.Value = Clamp(_heightBox, scan.H);
            _pane.SetRect(scan.X, scan.Y, scan.W, scan.H);

            // Show the matching preset, or "Custom" when the area is none of them (0.15 mm / 0.05 mm: rounding slack).
            _presetCombo.SelectedIndex = PresetNames.Length - 1;
            for (int i = 0; i < PresetMm.Length; i++)
            {
                bool sameSize = Math.Abs(PresetMm[i][2] - scan.W) < 0.15 && Math.Abs(PresetMm[i][3] - scan.H) < 0.15;
                if (sameSize && scan.X < 0.05 && scan.Y < 0.05)
                {
                    _presetCombo.SelectedIndex = i;
                    break;
                }
            }

            _folderText.Text = scan.Folder;
            _patternText.Text = scan.Pattern;
            _formatCombo.SelectedIndex = Math.Max(0, Array.IndexOf(FormatKeys, scan.Format));
            _showCheck.Checked = scan.ShowInExplorer;
            _openCheck.Checked = scan.OpenFile;

            CopyCfg copy = _settings.Copy;
            int printerIndex = string.IsNullOrEmpty(copy.Printer) ? 0 : _printerCombo.Items.IndexOf(copy.Printer);
            if (printerIndex < 0)
            {
                // A saved printer that is no longer installed stays selectable so the setting is not lost.
                _printerCombo.Items.Add(copy.Printer);
                printerIndex = _printerCombo.Items.Count - 1;
            }

            _printerCombo.SelectedIndex = printerIndex;
            _copiesBox.Value = Math.Max(1, Math.Min(99, copy.Copies));
            _fitCheck.Checked = copy.FitToPage;
            _syncing = false;
            UpdateInfo();
        }

        /// <summary>Copies the Scan tab controls into the settings object (not saved to disk).</summary>
        private void ReadScan()
        {
            ScanCfg scan = _settings.Scan;
            int[] dpi = HpCommon.Dpi.Pairs[Math.Max(0, _dpiCombo.SelectedIndex)];
            scan.XDpi = dpi[0];
            scan.YDpi = dpi[1];
            scan.Mode = _modeCombo.SelectedIndex == 1 ? "gray" : "color";
            scan.Bits = _depthCombo.SelectedIndex == 1 ? 16 : 8;
            scan.X = (double)_leftBox.Value;
            scan.Y = (double)_topBox.Value;
            scan.W = (double)_widthBox.Value;
            scan.H = (double)_heightBox.Value;
            scan.Folder = _folderText.Text;
            scan.Pattern = _patternText.Text.Length == 0 ? "Scan_{date}" : _patternText.Text;
            scan.Format = FormatKeys[Math.Max(0, _formatCombo.SelectedIndex)];
            scan.ShowInExplorer = _showCheck.Checked;
            scan.OpenFile = _openCheck.Checked;
            _settings.Copy.Printer = _printerCombo.SelectedIndex <= 0 ? "" : (string)_printerCombo.SelectedItem;
            _settings.Copy.Copies = (int)_copiesBox.Value;
            _settings.Copy.FitToPage = _fitCheck.Checked;
            UpdateInfo();
        }

        /// <summary>Depth items follow the mode: colour 24/48 bit, gray 8/16 bit (index 0 = 8, 1 = 16 bit per channel).</summary>
        private static void DepthItems(ComboBox mode, ComboBox bits)
        {
            int selected = bits.SelectedIndex;
            bool gray = mode.SelectedIndex == 1;
            bits.Items.Clear();
            bits.Items.AddRange(gray ? new object[] { "8 bit", "16 bit" } : new object[] { "24 bit", "48 bit" });
            bits.SelectedIndex = selected < 0 ? 0 : selected;
        }

        /// <summary>Shows the pixel size and uncompressed data size of the current area and resolution.</summary>
        private void UpdateInfo()
        {
            ScanCfg scan = _settings.Scan;
            long pixelsX = (long)Math.Round(scan.W / 25.4 * scan.XDpi);     // 25.4 mm per inch
            long pixelsY = (long)Math.Round(scan.H / 25.4 * scan.YDpi);
            int channels = scan.Mode == "gray" ? 1 : 3;
            int bytesPerChannel = scan.Bits == 16 ? 2 : 1;
            double megabytes = pixelsX * pixelsY * channels * bytesPerChannel / 1048576.0;
            string size = megabytes < 10
                ? megabytes.ToString("0.0", CultureInfo.InvariantCulture)
                : megabytes.ToString("0", CultureInfo.InvariantCulture);
            _infoLabel.Text = pixelsX + " x " + pixelsY + " pixels, " + size + " MB uncompressed";
        }

        // ---- preview ----

        private void StartPreview()
        {
            if (_busy)
            {
                return;
            }

            SetBusy(true);
            _statusLabel.Text = "Preview: starting...";
            _progress.Value = 0;
            _previewJob = Job.Start(PreviewCache.Spec());
            _previewTimer.Start();
        }

        /// <summary>Timer callback: shows the preview job's progress and, when it ends, loads the result.</summary>
        private void PreviewTick()
        {
            Job job = _previewJob;
            if (job == null)
            {
                _previewTimer.Stop();
                return;
            }

            _progress.Value = Math.Max(0, Math.Min(100, job.Pct));
            if (!job.Finished)
            {
                _statusLabel.Text = "Preview: " + job.Status;
                return;
            }

            _previewTimer.Stop();
            _previewJob = null;
            if (job.Ok)
            {
                try
                {
                    Bitmap bitmap = PreviewCache.MakePreview(job.Tmp);
                    PreviewCache.SavePreview(bitmap);
                    if (_pane.Preview != null)
                    {
                        _pane.Preview.Dispose();
                    }

                    _pane.Preview = bitmap;
                    _pane.Invalidate();

                    // Reload only to read the saved file's timestamp for the "age" label.
                    DateTime when;
                    Bitmap saved = PreviewCache.LoadPreview(out when);
                    if (saved != null)
                    {
                        saved.Dispose();
                    }

                    _ageLabel.Text = PreviewCache.Age(when);
                    _statusLabel.Text = "Preview done.";
                }
                catch (Exception ex)
                {
                    _statusLabel.Text = "Preview failed: " + ex.Message;
                }
            }
            else if (job.Cancelled)
            {
                _statusLabel.Text = "Preview cancelled.";
            }
            else
            {
                _statusLabel.Text = "Preview failed: " + (job.Error.Length > 0 ? job.Error : "the scan failed");
            }

            job.Cleanup();
            SetBusy(false);
        }

        // ---- scan / copy / test, on a worker thread ----

        /// <summary>Asks the running scan/copy and the preview job (if any) to stop.</summary>
        private void CancelWork()
        {
            if (_runner != null)
            {
                _runner.Cancel();
            }

            if (_previewJob != null)
            {
                _previewJob.Cancel();
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _scanButton.Enabled = !busy;
            _copyButton.Enabled = !busy;
            _previewButton.Enabled = !busy;
            _cancelButton.Enabled = busy;
            foreach (Row row in _rows)
            {
                row.Test.Enabled = !busy;
            }
        }

        /// <summary>Saves the settings, then runs <paramref name="work"/> on a pool thread and reports back on the UI thread.</summary>
        /// <param name="title">Status text shown while the work runs.</param>
        /// <param name="work">The job; receives the cancel handle and a progress callback (percent, text) and returns the result text.</param>
        /// <param name="done">Optional callback on the UI thread with the result text.</param>
        private void Run(string title, Func<Runner, Action<int, string>, string> work, Action<string> done)
        {
            if (_busy)
            {
                return;
            }

            ReadScan();
            ReadConfig();
            _settings.Save();
            SetBusy(true);
            _progress.Value = 0;
            _statusLabel.Text = title;
            Runner runner = _runner = new Runner();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string result;
                try
                {
                    result = work(runner, (percent, text) => PostToUi(() =>
                    {
                        _progress.Value = Math.Max(0, Math.Min(100, percent));
                        _statusLabel.Text = text;
                    }));
                }
                catch (Exception ex)
                {
                    result = "Error: " + ex.Message;
                }

                PostToUi(() =>
                {
                    _progress.Value = 0;
                    _statusLabel.Text = result;
                    _runner = null;
                    SetBusy(false);
                    if (done != null)
                    {
                        done(result);
                    }
                });
            });
        }

        /// <summary>Runs <paramref name="action"/> on the UI thread; ignored when the window is already gone.</summary>
        private void PostToUi(Action action)
        {
            try
            {
                BeginInvoke(action);
            }
            catch
            {
                // The form was closed while the worker was running.
            }
        }

        private void StartAction(string what)
        {
            Settings snapshot = _settings;
            Run(
                what == "scan" ? "Scanning..." : "Scanning for copy...",
                (runner, progress) => what == "scan" ? Actions.RunScan(snapshot, runner, progress) : Actions.RunCopy(snapshot, runner, progress),
                null);
        }

        // ================= Config tab =================

        private void BuildConfig(TabPage page)
        {
            string[] buttons = { "scan", "copy", "share" };
            string[] titles = { "Scan button", "Copy button", "HP Instant Share button" };
            for (int i = 0; i < 3; i++)
            {
                GroupBox group = AddGroup(page, titles[i], 8, 6 + i * 112, 628, 106);
                Row row = new Row { Button = buttons[i] };
                if (i == 2)
                {
                    Label shareNote = new Label { Text = "(third button; HP's old sharing service, assign anything)", Left = 200, Top = 0, Width = 420, ForeColor = SystemColors.GrayText };
                    group.Controls.Add(shareNote);
                    shareNote.BringToFront();
                }

                AddLabel(group, "Action", 10, 20, 60);
                row.Action = AddCombo(group, 72, 20, 130, ActionNames);
                AddLabel(group, "Program", 10, 48, 60);
                row.Program = new TextBox { Left = 72, Top = 48, Width = 470 };
                group.Controls.Add(row.Program);
                row.Browse = new Button { Text = "...", Left = 548, Top = 47, Width = 38 };
                group.Controls.Add(row.Browse);
                AddLabel(group, "Args", 10, 76, 60);
                row.Args = new TextBox { Left = 72, Top = 76, Width = 250 };
                group.Controls.Add(row.Args);
                Label argsHint = new Label { Text = "{file} = scan, {device}", Left = 328, Top = 79, Width = 120, ForeColor = SystemColors.GrayText };
                group.Controls.Add(argsHint);
                row.NoScan = new CheckBox { Text = "without scanning", Left = 446, Top = 76, Width = 120 };
                group.Controls.Add(row.NoScan);
                row.Test = new Button { Text = "Test", Left = 214, Top = 19, Width = 70 };
                group.Controls.Add(row.Test);
                row.Result = new Label { Left = 292, Top = 22, Width = 330, ForeColor = SystemColors.GrayText };
                group.Controls.Add(row.Result);
                WireRow(row);
                _rows.Add(row);
            }

            GroupBox setup = AddGroup(page, "Windows setup", 8, 346, 628, 252);
            AddLabel(setup, "Buttons", 10, 22, 60);
            _regStatusLabel = new Label { Left = 72, Top = 25, Width = 392, Height = 20 };
            setup.Controls.Add(_regStatusLabel);
            _registerButton = new Button { Text = "Register", Left = 470, Top = 20, Width = 70 };
            setup.Controls.Add(_registerButton);
            _unregisterButton = new Button { Text = "Unregister", Left = 544, Top = 20, Width = 76 };
            setup.Controls.Add(_unregisterButton);
            AddLabel(setup, "TWAIN", 10, 56, 60);
            _twainStatusLabel = new Label { Left = 72, Top = 59, Width = 420, Height = 20 };
            setup.Controls.Add(_twainStatusLabel);
            _installButton = new Button { Text = "Install", Left = 500, Top = 54, Width = 58 };
            setup.Controls.Add(_installButton);
            _removeButton = new Button { Text = "Remove", Left = 562, Top = 54, Width = 58 };
            setup.Controls.Add(_removeButton);
            Label othersLabel = new Label { Text = "Other programs registered for the scanner's buttons (information only, never changed here):", Left = 10, Top = 90, Width = 600 };
            setup.Controls.Add(othersLabel);
            _othersText = new TextBox { Left = 10, Top = 112, Width = 608, Height = 68, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window };
            setup.Controls.Add(_othersText);
            _openOnConnectCheck = new CheckBox { Text = "Open this app when the scanner is connected", Left = 10, Top = 186, Width = 400 };
            setup.Controls.Add(_openOnConnectCheck);
            _openOnConnectCheck.CheckedChanged += delegate
            {
                if (_syncing)
                {
                    return;
                }

                ReadScan();
                ReadConfig();
                _settings.Save();
                Autostart.Sync(_settings.OpenOnConnect);
            };

            Button logButton = new Button { Text = "Show log", Left = 10, Top = 216, Width = 90 };
            setup.Controls.Add(logButton);
            Button refreshButton = new Button { Text = "Refresh", Left = 106, Top = 216, Width = 90 };
            setup.Controls.Add(refreshButton);
            Label adminNote = new Label { Text = "Register, Install and Remove ask for administrator rights.", Left = 210, Top = 220, Width = 400, ForeColor = SystemColors.GrayText };
            setup.Controls.Add(adminNote);
            logButton.Click += delegate { ShowLog(); };
            refreshButton.Click += delegate { RefreshStatus(); };
            _registerButton.Click += delegate { ElevatedStep("Registering...", () => Wia.Elevated(Application.ExecutablePath, "--register")); };
            _unregisterButton.Click += delegate { ElevatedStep("Unregistering...", () => Wia.Elevated(Application.ExecutablePath, "--unregister")); };
            _installButton.Click += delegate { ElevatedStep("Installing the TWAIN source...", () => Wia.TwainInstall(false)); };
            _removeButton.Click += delegate { ElevatedStep("Removing the TWAIN source...", () => Wia.TwainInstall(true)); };
        }

        /// <summary>Connects one button row's controls to the settings and to the Test/Browse actions.</summary>
        private void WireRow(Row row)
        {
            row.Action.SelectedIndexChanged += delegate
            {
                ConfigEnable(row);
                ReadConfigUnlessSyncing();
            };
            row.Program.TextChanged += delegate { ReadConfigUnlessSyncing(); };
            row.Args.TextChanged += delegate { ReadConfigUnlessSyncing(); };
            row.NoScan.CheckedChanged += delegate { ReadConfigUnlessSyncing(); };
            row.Browse.Click += delegate
            {
                using (OpenFileDialog dialog = new OpenFileDialog { Filter = "Programs|*.exe;*.bat;*.cmd;*.ps1|All files|*.*" })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        row.Program.Text = dialog.FileName;
                    }
                }
            };
            row.Test.Click += delegate
            {
                ReadScan();
                ReadConfig();
                Settings snapshot = _settings;
                string buttonName = row.Button;
                Run(
                    "Testing the " + buttonName + " button...",
                    (runner, progress) => Actions.RunButton(buttonName, snapshot, null, false, runner, progress),
                    result => row.Result.Text = result);
            };
        }

        private void ReadConfigUnlessSyncing()
        {
            if (!_syncing)
            {
                ReadConfig();
            }
        }

        private static void ShowLog()
        {
            try
            {
                if (!File.Exists(Log.FilePath))
                {
                    File.WriteAllText(Log.FilePath, "");
                }

                System.Diagnostics.Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
            }
            catch
            {
                // Best effort: nothing useful to tell the user if notepad cannot start.
            }
        }

        /// <summary>Runs an action that needs administrator rights on a pool thread, with the window disabled meanwhile.</summary>
        /// <param name="title">Status text while the step runs.</param>
        /// <param name="step">Returns an empty string on success, otherwise the error text.</param>
        private void ElevatedStep(string title, Func<string> step)
        {
            // The elevated copy reads the saved settings, so save first.
            ReadScan();
            ReadConfig();
            _settings.Save();
            _statusLabel.Text = title;
            Cursor = Cursors.WaitCursor;
            Enabled = false;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = step();
                PostToUi(() =>
                {
                    Enabled = true;
                    Cursor = Cursors.Default;
                    _statusLabel.Text = error.Length == 0 ? "Done." : "Failed: " + error;
                    RefreshStatus();
                    if (error.Length > 0)
                    {
                        MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                });
            });
        }

        /// <summary>The program, args and "without scanning" fields only apply to the "Run command" action.</summary>
        private static void ConfigEnable(Row row)
        {
            bool isCommand = row.Action.SelectedIndex >= 0 && ActionKeys[row.Action.SelectedIndex] == "command";
            row.Program.Enabled = isCommand;
            row.Browse.Enabled = isCommand;
            row.Args.Enabled = isCommand;
            row.NoScan.Enabled = isCommand;
        }

        /// <summary>Copies the saved button settings into the Config tab controls.</summary>
        private void LoadConfig()
        {
            _syncing = true;
            _openOnConnectCheck.Checked = _settings.OpenOnConnect;
            foreach (Row row in _rows)
            {
                BtnCfg button = _settings.Button(row.Button);
                row.Action.SelectedIndex = Math.Max(0, Array.IndexOf(ActionKeys, button.Action));
                row.Program.Text = button.Program;
                row.Args.Text = button.Args;
                row.NoScan.Checked = !button.ScanFirst;
                ConfigEnable(row);
            }

            _syncing = false;
        }

        /// <summary>Copies the Config tab controls into the settings object (not saved to disk).</summary>
        private void ReadConfig()
        {
            _settings.OpenOnConnect = _openOnConnectCheck.Checked;
            foreach (Row row in _rows)
            {
                BtnCfg button = _settings.Button(row.Button);
                button.Action = ActionKeys[Math.Max(0, row.Action.SelectedIndex)];
                button.Program = row.Program.Text;
                button.Args = row.Args.Text;
                button.ScanFirst = !row.NoScan.Checked;
            }
        }

        /// <summary>Re-reads the WIA button registration, the TWAIN source state and the other registered handlers.</summary>
        private void RefreshStatus()
        {
            string[] parts = new string[3];
            int index = 0;
            foreach (string button in Settings.Buttons)
            {
                string state = Wia.Status(button);
                string text;
                if (state == "yes")
                {
                    text = "registered";
                }
                else if (state.StartsWith("other:"))
                {
                    text = "other copy";
                }
                else
                {
                    text = "not registered";
                }

                parts[index++] = Wia.Titles[button].Replace("HP Instant Share", "Share") + ": " + text;
            }

            _regStatusLabel.Text = string.Join("   ", parts);
            _tips.SetToolTip(
                _regStatusLabel,
                _regStatusLabel.Text.Contains("other copy")
                    ? "Another copy of this app (e.g. the build folder or the installed one) is registered for a button. Register points them at this copy."
                    : "");
            _twainStatusLabel.Text = Wia.TwainStatus();
            _installButton.Enabled = Wia.TwainCanInstall;
            _othersText.Text = Wia.OtherHandlers();
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (_busy)
            {
                if (MessageBox.Show(this, "A scan is running. Cancel it and close?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }

                CancelWork();
            }

            try
            {
                ReadScan();
                ReadConfig();
                _settings.Save();
            }
            catch
            {
                // Closing must not fail because saving the settings did.
            }
        }
    }
}
