// Settings / progress window for the data source. Runs on the DS session thread (STA).
using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using HpCommon;

namespace HpTwain
{
    /// <summary>
    /// The data source dialog: scan settings, area pane with preview, and scan progress.
    /// With <c>showUi</c> false it is a small progress-only window that starts the scan itself.
    /// </summary>
    public sealed class UiForm : Form
    {
        // Glass size in mm (the pane's aspect) and the slightly larger limit used for validation.
        private const double GlassWidthMm = 215.9;
        private const double GlassHeightMm = 297.2;
        private const double GlassLimitWidthMm = 215.95;
        private const double GlassLimitHeightMm = 297.25;
        private const double A4WidthMm = 210;
        private const double A4HeightMm = 297;
        private const double LetterHeightMm = 279.4;
        private const double PresetToleranceMm = 0.06;
        private const double OriginToleranceMm = 0.05;
        private const double MmPerInch = 25.4;
        private const double BytesPerMegabyte = 1048576.0;
        private const decimal MaxFieldMm = 300;

        // Indices of the Area combo box.
        private const int AreaWholeGlass = 0;
        private const int AreaA4 = 1;
        private const int AreaLetter = 2;
        private const int AreaCustom = 3;

        // Settings.Size values (TWAIN ICAP_SUPPORTEDSIZES).
        private const int SizeNone = 0;
        private const int SizeA4 = 1;
        private const int SizeLetter = 3;

        // Settings.PixelType values (TWAIN TWPT_*).
        private const int PixelTypeGrey = 1;
        private const int PixelTypeColour = 2;

        private const int TimerIntervalMs = 150;
        private const int PreviewCancelWaitSteps = 400;
        private const int PreviewCancelWaitMs = 100;

        /// <summary>The open dialog, or null; used to close it from another thread.</summary>
        public static volatile UiForm Current;

        /// <summary>Outcome: 0 ok, 1 cancelled, 2 failed.</summary>
        public int Result = 1;

        private readonly bool _showUi;
        private readonly bool _uiOnly;
        private readonly string _testMode;

        private ComboBox _resolutionCombo;
        private ComboBox _modeCombo;
        private ComboBox _depthCombo;
        private ComboBox _areaCombo;
        private NumericUpDown _leftBox;
        private NumericUpDown _topBox;
        private NumericUpDown _widthBox;
        private NumericUpDown _heightBox;
        private Button _scanButton;
        private Button _cancelButton;
        private Button _previewButton;
        private ProgressBar _progressBar;
        private Label _statusLabel;
        private Label _infoLabel;
        private Label _ageLabel;
        private Timer _timer;
        private AreaPane _pane;
        private Settings _settings;

        private Job _job;
        private Job _previewJob;
        private bool _closing;
        private bool _syncing;
        private bool _closeAfterPreview;
        private int _testStage;

        /// <summary>Builds the dialog and starts its timer.</summary>
        /// <param name="showUi">True for the full settings dialog, false for the progress-only window.</param>
        /// <param name="uiOnly">True when the dialog only collects settings (OK instead of Scan).</param>
        public UiForm(bool showUi, bool uiOnly)
        {
            _showUi = showUi;
            _uiOnly = uiOnly;
            Current = this;
            _settings = Ds.Snapshot();
            if (showUi)
            {
                Prefs.Load(_settings);
            }

            _testMode = showUi ? Environment.GetEnvironmentVariable("HPSCAN_UI_TEST") : null;

            Text = "HP Scanjet 3770 (hpscan)";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;

            int y = 12;
            _resolutionCombo = AddCombo("Resolution (dpi)", Dpi.Labels, Dpi.SnapIndex(_settings.XRes, _settings.YRes), ref y);
            _modeCombo = AddCombo("Mode", new[] { "Colour", "Grey" }, _settings.PixelType == PixelTypeGrey ? 1 : 0, ref y);
            _depthCombo = AddCombo("Depth", new[] { "8 bit", "16 bit" }, _settings.Bits == 16 ? 1 : 0, ref y);
            UpdateDepthItems();
            _areaCombo = AddCombo(
                "Area",
                new[] { "Whole glass", "A4", "Letter", "Custom (mm)" },
                GetAreaPreset(_settings.L, _settings.T, _settings.R - _settings.L, _settings.B - _settings.T),
                ref y);

            _leftBox = CreateMmBox(_settings.L);
            _topBox = CreateMmBox(_settings.T);
            _widthBox = CreateMmBox(_settings.R - _settings.L);
            _heightBox = CreateMmBox(_settings.B - _settings.T);

            var fieldsLabel = new Label { Text = "x / y / w / h (mm)", Left = 12, Top = y + 4, Width = 110 };
            Controls.Add(fieldsLabel);
            _leftBox.Left = 130;
            _topBox.Left = 187;
            _widthBox.Left = 244;
            _heightBox.Left = 301;
            foreach (NumericUpDown box in new[] { _leftBox, _topBox, _widthBox, _heightBox })
            {
                box.Top = y;
                box.Width = 54;
                Controls.Add(box);
            }

            y += 34;
            _infoLabel = new Label { Left = 12, Top = y, Width = 356, Height = 34 };
            Controls.Add(_infoLabel);

            // Preview pane on the right (glass aspect 215.9 x 297.2).
            _pane = new AreaPane { Left = 392, Top = 12, Width = 220, Height = 303 };
            _pane.SetRect(_settings.L, _settings.T, _settings.R - _settings.L, _settings.B - _settings.T);
            Controls.Add(_pane);

            _previewButton = new Button { Text = "Preview", Left = 392, Top = 321, Width = 80 };
            Controls.Add(_previewButton);
            _ageLabel = new Label { Left = 392, Top = 347, Width = 220, Height = 30, ForeColor = Color.DimGray };
            Controls.Add(_ageLabel);

            DateTime previewTime;
            Bitmap cachedPreview = PreviewCache.LoadPreview(out previewTime);
            if (cachedPreview != null)
            {
                _pane.Preview = cachedPreview;
            }

            _ageLabel.Text = PreviewCache.Age(previewTime);

            int bottomY = 384;
            _progressBar = new ProgressBar { Left = 12, Top = bottomY, Width = 600, Height = 18, Minimum = 0, Maximum = 100 };
            Controls.Add(_progressBar);
            bottomY += 24;
            _statusLabel = new Label { Left = 12, Top = bottomY, Width = 600, Height = 18, Text = "Ready" };
            Controls.Add(_statusLabel);
            bottomY += 26;
            _scanButton = new Button { Text = "Scan", Left = 444, Top = bottomY, Width = 80 };
            _cancelButton = new Button { Text = "Cancel", Left = 532, Top = bottomY, Width = 80 };
            Controls.Add(_scanButton);
            Controls.Add(_cancelButton);
            ClientSize = new Size(628, bottomY + 40);

            _scanButton.Click += (sender, e) => { Start(); };
            _cancelButton.Click += (sender, e) => { DoCancel(); };
            _previewButton.Click += (sender, e) => { StartPreview(); };
            _areaCombo.SelectedIndexChanged += (sender, e) => { OnAreaChanged(); };
            foreach (NumericUpDown box in new[] { _leftBox, _topBox, _widthBox, _heightBox })
            {
                box.ValueChanged += (sender, e) => { OnFieldsChanged(); };
            }

            _resolutionCombo.SelectedIndexChanged += (sender, e) => { UpdateInfo(); };
            _modeCombo.SelectedIndexChanged += (sender, e) =>
            {
                UpdateDepthItems();
                UpdateInfo();
            };
            _depthCombo.SelectedIndexChanged += (sender, e) => { UpdateInfo(); };
            _pane.Changed += (sender, e) => { OnPaneChanged(); };
            UpdateInfo();

            _timer = new Timer { Interval = TimerIntervalMs };
            _timer.Tick += (sender, e) => { OnTick(); };
            _timer.Start();

            if (!showUi)
            {
                // Progress-only layout: hide the settings controls, keep the status label.
                foreach (Control control in Controls)
                {
                    if (control is NumericUpDown || control is ComboBox || (control is Label && control != _statusLabel))
                    {
                        control.Visible = false;
                    }
                }

                _scanButton.Visible = false;
                _previewButton.Visible = false;
                _pane.Visible = false;
                _progressBar.Width = 356;
                _statusLabel.Width = 356;
                _progressBar.Top = 12;
                _statusLabel.Top = 38;
                _cancelButton.Left = 288;
                _cancelButton.Top = 56;
                ClientSize = new Size(380, 90);
            }

            Shown += (sender, e) =>
            {
                if (!showUi)
                {
                    Start();
                }

                if (uiOnly)
                {
                    _scanButton.Text = "OK";
                }

                if (_testMode == "preview")
                {
                    _testStage = 1;
                    StartPreview();
                }
            };

            FormClosing += (sender, e) =>
            {
                if (_closing)
                {
                    return;
                }

                // A running scan or preview is cancelled first; the form closes when the job ends.
                if (_job != null && !_job.Finished)
                {
                    e.Cancel = true;
                    DoCancel();
                }
                else if (_previewJob != null && !_previewJob.Finished)
                {
                    e.Cancel = true;
                    _closeAfterPreview = true;
                    DoCancel();
                }
            };
        }

        /// <summary>Cancels a running preview and closes the dialog from another thread.</summary>
        public void CloseFromOutside()
        {
            try
            {
                Job previewJob = _previewJob;
                if (previewJob != null && !previewJob.Finished)
                {
                    previewJob.Cancel();

                    // Give the job up to 40 s to stop, then remove its temp files.
                    var cleanupThread = new System.Threading.Thread(() =>
                    {
                        for (int i = 0; i < PreviewCancelWaitSteps && !previewJob.Finished; i++)
                        {
                            System.Threading.Thread.Sleep(PreviewCancelWaitMs);
                        }

                        previewJob.Cleanup();
                    });
                    cleanupThread.IsBackground = true;
                    cleanupThread.Start();
                }

                if (IsHandleCreated)
                {
                    BeginInvoke(new Action(() =>
                    {
                        _closing = true;
                        Current = null;
                        Close();
                    }));
                }
            }
            catch
            {
            }
        }

        // Unused helper kept from the original dialog: a labelled numeric box.
        private NumericUpDown AddNumeric(string label, int min, int max, int value, ref int y)
        {
            Controls.Add(new Label { Text = label, Left = 12, Top = y + 4, Width = 140 });
            var box = new NumericUpDown
            {
                Left = 160,
                Top = y,
                Width = 80,
                Minimum = min,
                Maximum = max,
                Value = Math.Max(min, Math.Min(max, value))
            };
            Controls.Add(box);
            y += 30;
            return box;
        }

        private ComboBox AddCombo(string label, string[] items, int selectedIndex, ref int y)
        {
            Controls.Add(new Label { Text = label, Left = 12, Top = y + 4, Width = 140 });
            var combo = new ComboBox { Left = 160, Top = y, Width = 150, DropDownStyle = ComboBoxStyle.DropDownList };
            combo.Items.AddRange(items);
            combo.SelectedIndex = selectedIndex;
            Controls.Add(combo);
            y += 30;
            return combo;
        }

        private static NumericUpDown CreateMmBox(double valueMm)
        {
            return new NumericUpDown
            {
                DecimalPlaces = 1,
                Minimum = 0,
                Maximum = MaxFieldMm,
                Value = (decimal)Math.Max(0, Math.Min((double)MaxFieldMm, Math.Round(valueMm, 1)))
            };
        }

        // Maps an area to the Area combo index: 0 whole glass, 1 A4, 2 Letter, 3 custom.
        private static int GetAreaPreset(double left, double top, double width, double height)
        {
            if (Math.Abs(left) > OriginToleranceMm || Math.Abs(top) > OriginToleranceMm)
            {
                return AreaCustom;
            }

            if (Math.Abs(width - GlassWidthMm) < PresetToleranceMm && Math.Abs(height - GlassHeightMm) < PresetToleranceMm)
            {
                return AreaWholeGlass;
            }

            if (Math.Abs(width - A4WidthMm) < PresetToleranceMm && Math.Abs(height - A4HeightMm) < PresetToleranceMm)
            {
                return AreaA4;
            }

            if (Math.Abs(width - GlassWidthMm) < PresetToleranceMm && Math.Abs(height - LetterHeightMm) < PresetToleranceMm)
            {
                return AreaLetter;
            }

            return AreaCustom;
        }

        // Maps the Area combo index to the Settings.Size value (custom areas use SizeNone).
        private static int GetSizeForArea(int areaIndex)
        {
            if (areaIndex == AreaA4)
            {
                return SizeA4;
            }

            if (areaIndex == AreaLetter)
            {
                return SizeLetter;
            }

            return SizeNone;
        }

        // Updates the four fields without re-entering the change handlers.
        private void SetFields(double left, double top, double width, double height)
        {
            _syncing = true;
            try
            {
                _leftBox.Value = (decimal)Math.Round(left, 1);
                _topBox.Value = (decimal)Math.Round(top, 1);
                _widthBox.Value = (decimal)Math.Round(width, 1);
                _heightBox.Value = (decimal)Math.Round(height, 1);
            }
            finally
            {
                _syncing = false;
            }
        }

        private void OnAreaChanged()
        {
            if (_syncing)
            {
                return;
            }

            var preset = new Settings();
            int index = _areaCombo.SelectedIndex;
            if (index == AreaCustom)
            {
                return;
            }

            preset.SetSize(GetSizeForArea(index));
            _pane.SetRect(preset.L, preset.T, preset.R - preset.L, preset.B - preset.T);
            SetFields(_pane.L, _pane.T, _pane.W, _pane.H);
            UpdateInfo();
        }

        private void OnFieldsChanged()
        {
            if (_syncing)
            {
                return;
            }

            _pane.SetRect((double)_leftBox.Value, (double)_topBox.Value, (double)_widthBox.Value, (double)_heightBox.Value);
            SetFields(_pane.L, _pane.T, _pane.W, _pane.H);
            SyncAreaCombo();
            UpdateInfo();
        }

        private void OnPaneChanged()
        {
            SetFields(_pane.L, _pane.T, _pane.W, _pane.H);
            SyncAreaCombo();
            UpdateInfo();
        }

        private void SyncAreaCombo()
        {
            _syncing = true;
            try
            {
                _areaCombo.SelectedIndex = GetAreaPreset(_pane.L, _pane.T, _pane.W, _pane.H);
            }
            finally
            {
                _syncing = false;
            }
        }

        // Depth items follow the mode: colour 24/48 bit, grey 8/16 bit (index 0 = 8, 1 = 16 bit per channel).
        private void UpdateDepthItems()
        {
            int index = _depthCombo.SelectedIndex;
            bool grey = _modeCombo.SelectedIndex == 1;
            _depthCombo.Items.Clear();
            _depthCombo.Items.AddRange(grey ? new object[] { "8 bit", "16 bit" } : new object[] { "24 bit", "48 bit" });
            _depthCombo.SelectedIndex = index < 0 ? 0 : index;
        }

        // Shows the resulting pixel size and uncompressed data size for the current choices.
        private void UpdateInfo()
        {
            if (_infoLabel == null)
            {
                return;
            }

            int samplesPerPixel = _modeCombo.SelectedIndex == 1 ? 1 : 3;
            int bytesPerChannel = _depthCombo.SelectedIndex == 1 ? 2 : 1;
            int[] dpi = Dpi.Pairs[Math.Max(0, _resolutionCombo.SelectedIndex)];
            long pixelsWide = (long)Math.Round((double)_widthBox.Value / MmPerInch * dpi[0]);
            long pixelsHigh = (long)Math.Round((double)_heightBox.Value / MmPerInch * dpi[1]);
            double megabytes = pixelsWide * pixelsHigh * samplesPerPixel * bytesPerChannel / BytesPerMegabyte;
            string size = megabytes < 10
                ? megabytes.ToString("F1", CultureInfo.InvariantCulture)
                : megabytes.ToString("F0", CultureInfo.InvariantCulture);
            _infoLabel.Text = "Result: " + pixelsWide + " x " + pixelsHigh + " px, about " + size + " MB uncompressed\r\n"
                + "(" + (samplesPerPixel == 1 ? "grey" : "colour") + ", " + samplesPerPixel * bytesPerChannel * 8 + " bit)";
        }

        private void SetBusy(bool busy)
        {
            foreach (Control control in Controls)
            {
                if (control is NumericUpDown || control is ComboBox)
                {
                    control.Enabled = !busy;
                }
            }

            _pane.Enabled = !busy;
            _previewButton.Enabled = !busy;
            _scanButton.Enabled = !busy;
        }

        private void Start()
        {
            if (_job != null || _previewJob != null)
            {
                return;
            }

            if (_uiOnly)
            {
                Store();
                Result = 0;
                Finish();
                return;
            }

            Store();
            Settings current = Ds.Snapshot();
            double right = current.L + (double)_widthBox.Value;
            double bottom = current.T + (double)_heightBox.Value;
            if (_widthBox.Value < 1 || _heightBox.Value < 1 || right > GlassLimitWidthMm || bottom > GlassLimitHeightMm)
            {
                MessageBox.Show(this, "The scan area must lie inside 215.9 x 297.2 mm.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SetBusy(true);
            _progressBar.Style = ProgressBarStyle.Marquee;
            _job = Ds.StartJob();
        }

        // Whole glass at 300 dpi colour (a setting verified on the scanner), never the user's dpi.
        private void StartPreview()
        {
            if (_previewJob != null || _job != null)
            {
                return;
            }

            SetBusy(true);
            _progressBar.Value = 0;
            _progressBar.Style = ProgressBarStyle.Marquee;
            _statusLabel.Text = "Starting preview...";
            _previewJob = Job.Start(PreviewCache.Spec());
        }

        // Copies the dialog choices into the data source settings and the prefs file.
        private void Store()
        {
            if (!_showUi)
            {
                return;
            }

            Settings current = Ds.Snapshot();
            int[] dpi = Dpi.Pairs[Math.Max(0, _resolutionCombo.SelectedIndex)];
            current.XRes = dpi[0];
            current.YRes = dpi[1];
            current.PixelType = _modeCombo.SelectedIndex == 1 ? PixelTypeGrey : PixelTypeColour;
            current.Bits = _depthCombo.SelectedIndex == 1 ? 16 : 8;
            current.Size = GetSizeForArea(_areaCombo.SelectedIndex);
            current.L = (double)_leftBox.Value;
            current.T = (double)_topBox.Value;
            current.R = current.L + (double)_widthBox.Value;
            current.B = current.T + (double)_heightBox.Value;
            Ds.Store(current);
            Prefs.Save(current);
        }

        private void OnPreviewDone()
        {
            Job finished = _previewJob;
            _previewJob = null;
            SetBusy(false);
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.Value = 0;
            if (finished.Ok)
            {
                try
                {
                    Bitmap bitmap = PreviewCache.MakePreview(finished.Tmp);
                    PreviewCache.SavePreview(bitmap);
                    if (_pane.Preview != null)
                    {
                        _pane.Preview.Dispose();
                    }

                    _pane.Preview = bitmap;
                    _pane.Invalidate();

                    // Re-read the saved file only to get the timestamp the age label shows.
                    DateTime savedTime;
                    Bitmap check = PreviewCache.LoadPreview(out savedTime);
                    if (check != null)
                    {
                        check.Dispose();
                    }

                    _ageLabel.Text = PreviewCache.Age(savedTime);
                    _statusLabel.Text = "Preview done";
                }
                catch (Exception ex)
                {
                    _statusLabel.Text = "Preview failed";
                    MessageBox.Show(this, "Could not process the preview: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            else if (finished.Cancelled)
            {
                _statusLabel.Text = "Preview cancelled";
            }
            else
            {
                _statusLabel.Text = "Preview failed";
                MessageBox.Show(
                    this,
                    finished.Error.Length > 0 ? finished.Error : "The preview scan failed.",
                    Text,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }

            finished.Cleanup();
            if (_closeAfterPreview)
            {
                Result = 1;
                Finish();
            }
        }

        private void OnTick()
        {
            if (_previewJob != null)
            {
                if (_previewJob.Pct >= 0)
                {
                    _progressBar.Style = ProgressBarStyle.Continuous;
                    _progressBar.Value = Math.Min(100, _previewJob.Pct);
                }

                if (!_closeAfterPreview)
                {
                    _statusLabel.Text = "Preview: " + _previewJob.Status;
                }

                if (_previewJob.Finished)
                {
                    OnPreviewDone();
                    if (_testMode == "preview" && _testStage == 1)
                    {
                        _testStage = 2;
                        RunSelfTest();
                    }
                }

                return;
            }

            if (_job == null)
            {
                return;
            }

            if (_job.Pct >= 0)
            {
                _progressBar.Style = ProgressBarStyle.Continuous;
                _progressBar.Value = Math.Min(100, _job.Pct);
            }

            _statusLabel.Text = _job.Status;
            if (_job.Finished)
            {
                _timer.Stop();
                if (_job.Cancelled)
                {
                    Result = 1;
                }
                else if (_job.Ok)
                {
                    Result = 0;
                }
                else
                {
                    Result = 2;
                    MessageBox.Show(
                        this,
                        _job.Error.Length > 0 ? _job.Error : "The scan failed.",
                        Text,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }

                Finish();
            }
        }

        // Test hook (HPSCAN_UI_TEST=preview): after the preview, drag a band, move it, pull its right edge, then press OK.
        private void RunSelfTest()
        {
            string screenshotPath = Environment.GetEnvironmentVariable("HPSCAN_UI_SHOT");
            Action<double, double, double, double> drag = (x1, y1, x2, y2) =>
            {
                _pane.Press(_pane.PxX(x1), _pane.PxY(y1));
                _pane.MoveTo(_pane.PxX((x1 + x2) / 2), _pane.PxY((y1 + y2) / 2));
                _pane.MoveTo(_pane.PxX(x2), _pane.PxY(y2));
                _pane.Release(_pane.PxX(x2), _pane.PxY(y2));
            };

            _areaCombo.SelectedIndex = AreaWholeGlass; // preset first: the band below starts on the whole glass
            drag(20, 30, 80, 110); // new band 60 x 80 at (20,30)
            Ds.Log("st1 " + string.Join(
                " ",
                new[] { _pane.L, _pane.T, _pane.W, _pane.H, (double)_pane.Width, (double)_pane.Height }
                    .Select(v => v.ToString(CultureInfo.InvariantCulture))));
            drag(50, 70, 60, 75); // move by (10,5) -> (30,35)
            Ds.Log("st2 " + _pane.L + "," + _pane.T + " " + _pane.W + "x" + _pane.H);
            drag(90, 70, 100, 70); // right edge 90 -> 100: width 70
            Ds.Log("selftest rect " + _pane.L + "," + _pane.T + " " + _pane.W + "x" + _pane.H
                + " fields " + _leftBox.Value + "," + _topBox.Value + " " + _widthBox.Value + "x" + _heightBox.Value
                + " preview=" + (_pane.Preview != null));
            if (!string.IsNullOrEmpty(screenshotPath))
            {
                try
                {
                    using (var bitmap = new Bitmap(Width, Height))
                    {
                        DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
                        bitmap.Save(screenshotPath, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                catch
                {
                }
            }

            Start();
        }

        private void DoCancel()
        {
            if (_job != null && !_job.Finished)
            {
                _statusLabel.Text = "Cancelling...";
                _job.Cancel();
                return;
            }

            if (_previewJob != null && !_previewJob.Finished)
            {
                _statusLabel.Text = "Cancelling preview...";
                _previewJob.Cancel();
                return;
            }

            Result = 1;
            Finish();
        }

        private void Finish()
        {
            _closing = true;
            Current = null;
            Close();
        }
    }
}
