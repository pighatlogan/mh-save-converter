using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MhSaveConverter.Core;

namespace MhSaveConverter.App;

public partial class MainWindow : Window
{
    private static readonly Brush DefaultMutedBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xB2, 0xAA));
    private static readonly Brush DefaultTextBrush = new SolidColorBrush(Color.FromRgb(0xEC, 0xEE, 0xE8));
    private static readonly Brush GoldAccentBrush = new SolidColorBrush(Color.FromRgb(0xF7, 0xF0, 0x6B));
    private static readonly Brush DefaultBorderBrush = new SolidColorBrush(Color.FromRgb(0x7F, 0x88, 0x59));
    private static readonly Brush DragHighlightBorderBrush = new SolidColorBrush(Color.FromRgb(0x3F, 0xE0, 0xD0));
    private static readonly Brush DragHighlightBackgroundBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0x1C, 0x4B, 0x47));
    private static readonly Brush SuccessBrush = new SolidColorBrush(Color.FromRgb(0x5C, 0xE0, 0x80));
    private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x6E, 0x6E));
    private static readonly Brush BusyBrush = new SolidColorBrush(Color.FromRgb(0x5C, 0xE6, 0xDC));

    private string? _sourcePath;
    private SaveInspectionSummary? _sourceSummary;
    private string _lastLogText = string.Empty;
    private bool _isBusy;
    private CancellationTokenSource? _activeWalkCts;
    private readonly Ps2IconRenderer? _mh1IconRenderer;
    private readonly Ps2IconRenderer? _mhgIconRenderer;

    public MainWindow()
    {
        InitializeComponent();
        _mh1IconRenderer = Ps2IconRenderer.TryAttach(
            Mh1IconVisual,
            "Assets",
            loadAnim: true,
            initialAngleDegrees: 180.0,
            degreesPerSecond: 72.0,
            autoStart: false);
        _mhgIconRenderer = Ps2IconRenderer.TryAttach(
            MhgIconVisual,
            "Assets/mhg_icon",
            loadAnim: false,
            initialAngleDegrees: 0.0,
            degreesPerSecond: 61.0,
            autoStart: false);

        Closed += (_, _) =>
        {
            _activeWalkCts?.Cancel();
            _mh1IconRenderer?.Stop();
            _mhgIconRenderer?.Stop();
        };
    }

    private Brush GetDefaultTileBackground() => (Brush)FindResource("MhPanelBrush");

    private void LeftIconDropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (!_isBusy && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            LeftIconDropZone.BorderBrush = DragHighlightBorderBrush;
            LeftIconDropZone.Background = DragHighlightBackgroundBrush;
        }
    }

    private void LeftIconDropZone_DragLeave(object sender, DragEventArgs e)
    {
        RestoreLeftTileAppearance();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (_isBusy)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        RestoreLeftTileAppearance();
        if (_isBusy)
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
        {
            return;
        }

        string path = files[0];
        if (File.Exists(path) || Directory.Exists(path))
        {
            e.Handled = true;
            LoadSource(path);
        }
    }

    private void LeftIconDropZone_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy || ClearSourceButton.IsMouseOver)
        {
            return;
        }

        var openSource = new OpenFileDialog
        {
            Title = "Select Original NA Monster Hunter Save",
            Filter = "PS2 Saves (*.ps2;*.mcd;*.psu)|*.ps2;*.mcd;*.psu|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (openSource.ShowDialog(this) == true)
        {
            LoadSource(openSource.FileName);
        }
    }

    private void ClearSourceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        _sourcePath = null;
        _sourceSummary = null;

        _mh1IconRenderer?.ResetToIdle();
        _mhgIconRenderer?.ResetToIdle();
        LeftIconAura.Opacity = 0;
        RightIconAura.Opacity = 0;

        SourceFileText.Text = "Drop MH1W save here";
        SourceDetailsText.Text = "or click icon to browse";
        SourceDetailsText.Foreground = DefaultMutedBrush;
        LeftIconDropZone.BorderBrush = DefaultBorderBrush;
        LeftIconDropZone.Background = GetDefaultTileBackground();
        ClearSourceButton.Visibility = Visibility.Collapsed;

        TargetTitleText.Text = DirectToGRadio.IsChecked == true ? "Monster Hunter G" : "JP Monster Hunter 1";
        TargetStatusText.Text = "Waiting for save...";
        TargetStatusText.Foreground = DefaultMutedBrush;
        RightIconTile.BorderBrush = DefaultBorderBrush;

        OptionsBorder.IsEnabled = false;
        ConvertArrowButton.IsEnabled = false;
        ConvertArrowPath.Fill = DefaultMutedBrush;

        InjectSourceCardRadio.Visibility = Visibility.Collapsed;
        SaveAsFileRadio.IsChecked = true;
        DonorHintText.Visibility = Visibility.Collapsed;

        SetIdlePrompt();
    }

    private void SetIdlePrompt()
    {
        StatusPanel.Visibility = Visibility.Visible;
        StatusHeaderText.Foreground = DefaultTextBrush;
        StatusHeaderText.Text = "Drop an MH1W save onto the left icon, or click it to browse.";
        StatusNextStepText.Visibility = Visibility.Collapsed;
        LogExpander.Visibility = Visibility.Collapsed;
        LogExpander.IsExpanded = false;
        _lastLogText = string.Empty;
    }

    private void RestoreLeftTileAppearance()
    {
        LeftIconDropZone.Background = GetDefaultTileBackground();
        if (_sourceSummary is not null)
        {
            LeftIconDropZone.BorderBrush = _sourceSummary.ChecksumValid ? SuccessBrush : ErrorBrush;
        }
        else if (_sourcePath is not null)
        {
            LeftIconDropZone.BorderBrush = ErrorBrush;
        }
        else
        {
            LeftIconDropZone.BorderBrush = DefaultBorderBrush;
        }
    }

    private void LoadSource(string path)
    {
        _sourcePath = path;
        SourceFileText.Text = Path.GetFileName(path);
        ClearSourceButton.Visibility = Visibility.Visible;

        try
        {
            SaveInspectionSummary summary = MhSaveConverterService.InspectFile(path, SaveVariant.Mh1Na);
            _sourceSummary = summary;

            string formatLabel = summary.Format switch
            {
                SaveInputFormat.Ps2MemoryCard => "PS2 Card",
                SaveInputFormat.PsuArchive => "PSU Archive",
                SaveInputFormat.Directory => "Save Folder",
                _ => "Raw Save"
            };
            string containerPart = string.IsNullOrWhiteSpace(summary.ContainerName)
                ? "NA MH1"
                : summary.ContainerName;
            string checksumNote = summary.ChecksumValid ? string.Empty : " (bad checksum)";

            SourceDetailsText.Text = $"{containerPart} • {formatLabel}{checksumNote}";
            SourceDetailsText.Foreground = summary.ChecksumValid ? SuccessBrush : ErrorBrush;
            LeftIconDropZone.BorderBrush = summary.ChecksumValid ? SuccessBrush : ErrorBrush;
            LeftIconDropZone.Background = GetDefaultTileBackground();

            _mh1IconRenderer?.BounceAndSpin();
            _mhgIconRenderer?.ResetToIdle();
            LeftIconAura.Opacity = 0.85;
            RightIconAura.Opacity = 0;

            TargetTitleText.Text = DirectToGRadio.IsChecked == true ? "Monster Hunter G" : "JP Monster Hunter 1";
            TargetStatusText.Text = "Click arrow to convert";
            TargetStatusText.Foreground = DefaultMutedBrush;
            RightIconTile.BorderBrush = DefaultBorderBrush;

            bool isMemoryCard = summary.Format == SaveInputFormat.Ps2MemoryCard;
            if (isMemoryCard)
            {
                InjectSourceCardRadio.Visibility = Visibility.Visible;
                InjectSourceCardTitle.Text = $"Inject into {Path.GetFileName(path)} (Recommended)";
                InjectSourceCardDesc.Text = "Adds the converted save to this memory card and creates a .bak backup.";
                InjectSourceCardRadio.IsChecked = true;

                SaveAsFileTitle.Text = "Save as a new .psu file or inject into another .ps2 card...";
            }
            else
            {
                InjectSourceCardRadio.Visibility = Visibility.Collapsed;
                SaveAsFileRadio.IsChecked = true;
                SaveAsFileTitle.Text = "Choose output file (.psu archive or .ps2 memory card)...";
            }

            OptionsBorder.IsEnabled = true;
            ConvertArrowButton.IsEnabled = true;
            ConvertArrowPath.Fill = GoldAccentBrush;
            UpdateDonorHint();

            StatusPanel.Visibility = Visibility.Visible;
            StatusHeaderText.Foreground = GoldAccentBrush;
            StatusHeaderText.Text = "Select target options above, then click the arrow to convert.";
            StatusNextStepText.Visibility = Visibility.Collapsed;
            LogExpander.Visibility = Visibility.Collapsed;
            LogExpander.IsExpanded = false;
            _lastLogText = string.Empty;
        }
        catch (Exception ex)
        {
            _sourceSummary = null;
            _mh1IconRenderer?.ResetToIdle();
            _mhgIconRenderer?.ResetToIdle();
            LeftIconAura.Opacity = 0;
            RightIconAura.Opacity = 0;

            SourceDetailsText.Text = "Not a valid NA MH1 save";
            SourceDetailsText.Foreground = ErrorBrush;
            LeftIconDropZone.BorderBrush = ErrorBrush;
            LeftIconDropZone.Background = GetDefaultTileBackground();

            TargetStatusText.Text = "Waiting for save...";
            TargetStatusText.Foreground = DefaultMutedBrush;
            RightIconTile.BorderBrush = DefaultBorderBrush;

            OptionsBorder.IsEnabled = false;
            ConvertArrowButton.IsEnabled = false;
            ConvertArrowPath.Fill = DefaultMutedBrush;
            InjectSourceCardRadio.Visibility = Visibility.Collapsed;
            DonorHintText.Visibility = Visibility.Collapsed;

            ShowError("Load Save", ex.Message);
        }
    }

    private void ConversionOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _sourcePath is null || _sourceSummary is null)
        {
            return;
        }

        TargetTitleText.Text = DirectToGRadio.IsChecked == true ? "Monster Hunter G" : "JP Monster Hunter 1";
        _mhgIconRenderer?.ResetToIdle();
        RightIconAura.Opacity = 0;
        RightIconTile.BorderBrush = DefaultBorderBrush;
        TargetStatusText.Text = "Click arrow to convert";
        TargetStatusText.Foreground = DefaultMutedBrush;

        UpdateDonorHint();
    }

    private void UpdateDonorHint()
    {
        if (_sourcePath is null)
        {
            DonorHintText.Visibility = Visibility.Collapsed;
            return;
        }

        MhTransferMode mode = GetSelectedMode();
        SaveVariant targetVariant = Mh1ToMhgConverter.ResolveTargetVariant(mode);
        string targetSaveName = mode == MhTransferMode.Direct ? "BISLPM-65869MHG" : "BISLPM-65495MH";

        string? donorPath = TryFindDonorTemplate(_sourcePath, null, targetVariant);
        DonorHintText.Visibility = Visibility.Visible;
        DonorHintText.Text = donorPath is not null
            ? $"Donor {targetSaveName} template: Auto-detected."
            : $"Note: No {targetSaveName} donor save found automatically — you will be asked to select one when converting.";
    }

    private MhTransferMode GetSelectedMode() =>
        DirectToGRadio.IsChecked == true ? MhTransferMode.Direct : MhTransferMode.Import;

    private async void ConvertButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || string.IsNullOrWhiteSpace(_sourcePath) || _sourceSummary is null)
        {
            return;
        }

        MhTransferMode mode = GetSelectedMode();
        bool isDirect = mode == MhTransferMode.Direct;
        string modeLabel = isDirect ? "Direct to MHG" : "Convert to JP MH1";
        SaveVariant targetVariant = Mh1ToMhgConverter.ResolveTargetVariant(mode);
        string targetSaveName = isDirect ? "BISLPM-65869MHG" : "BISLPM-65495MH";

        string outputPath;
        if (InjectSourceCardRadio.Visibility == Visibility.Visible && InjectSourceCardRadio.IsChecked == true)
        {
            outputPath = _sourcePath;
        }
        else
        {
            string defaultFileName = isDirect
                ? $"{Path.GetFileNameWithoutExtension(_sourcePath)}_mhg.psu"
                : $"{Path.GetFileNameWithoutExtension(_sourcePath)}_mh1jp.psu";

            var saveOutput = new SaveFileDialog
            {
                Title = $"{modeLabel} — Save Converted File As",
                Filter = "PSU Save Archive (*.psu)|*.psu|PS2 Memory Card (inject into existing) (*.ps2;*.mcd)|*.ps2;*.mcd|Raw Save Payload (*.*)|*.*",
                FileName = defaultFileName,
                OverwritePrompt = false
            };

            if (saveOutput.ShowDialog(this) != true)
            {
                return;
            }

            outputPath = saveOutput.FileName;

            bool isCard = outputPath.EndsWith(".ps2", StringComparison.OrdinalIgnoreCase)
                || outputPath.EndsWith(".mcd", StringComparison.OrdinalIgnoreCase);

            if (!isCard && File.Exists(outputPath))
            {
                var confirm = MessageBox.Show(
                    this,
                    $"'{Path.GetFileName(outputPath)}' already exists. Replace it?",
                    modeLabel,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (confirm != MessageBoxResult.Yes)
                {
                    return;
                }
            }
        }

        bool isMemoryCardOutput = outputPath.EndsWith(".ps2", StringComparison.OrdinalIgnoreCase)
            || outputPath.EndsWith(".mcd", StringComparison.OrdinalIgnoreCase);

        string? donorPath = TryFindDonorTemplate(_sourcePath, outputPath, targetVariant);
        if (donorPath is null)
        {
            var openDonor = new OpenFileDialog
            {
                Title = $"Select Donor {targetSaveName} Save (needed for save icon & header)",
                Filter = "PS2 Saves (*.psu;*.ps2;*.mcd)|*.psu;*.ps2;*.mcd|All Files (*.*)|*.*",
                CheckFileExists = true
            };

            if (openDonor.ShowDialog(this) != true)
            {
                return;
            }

            donorPath = openDonor.FileName;
        }

        SetBusy(true, $"Converting ({modeLabel})...");
        ConvertArrowLabel.Text = "Working...";
        TargetStatusText.Text = "Delivering save...";
        TargetStatusText.Foreground = BusyBrush;

        using var walkCts = new CancellationTokenSource();
        _activeWalkCts = walkCts;
        try
        {
            string sourcePath = _sourcePath;
            SaveVariant sourceVariant = _sourceSummary.Variant;

            Task<Mh1ToMhgConversionResult> conversionTask = Task.Run(() =>
                MhSaveConverterService.ConvertFile(
                    sourcePath: sourcePath,
                    donorTemplatePath: donorPath,
                    outputPath: outputPath,
                    mode: mode,
                    sourceVariantOverride: sourceVariant));

            _ = conversionTask.ContinueWith(
                _ =>
                {
                    try { walkCts.Cancel(); }
                    catch (ObjectDisposedException) { }
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);

            Task walkTask = RunPoogieWalkAsync(walkCts.Token);

            await walkTask;
            Mh1ToMhgConversionResult result = await conversionTask;

            _mhgIconRenderer?.BounceAndSpin();
            RightIconAura.Opacity = 0.85;
            RightIconTile.BorderBrush = SuccessBrush;
            TargetStatusText.Text = $"Saved: {Path.GetFileName(outputPath)}";
            TargetStatusText.Foreground = SuccessBrush;

            ShowSuccess(modeLabel, mode, outputPath, result, isMemoryCardOutput);
        }
        catch (Exception ex)
        {
            walkCts.Cancel();
            _mhgIconRenderer?.ResetToIdle();
            RightIconAura.Opacity = 0;
            RightIconTile.BorderBrush = ErrorBrush;
            TargetStatusText.Text = "Conversion failed";
            TargetStatusText.Foreground = ErrorBrush;

            ShowError(modeLabel, ex.Message);
        }
        finally
        {
            _activeWalkCts = null;
            ConvertArrowLabel.Text = "Convert";
            SetBusy(false);
        }
    }

    private Task RunPoogieWalkAsync(CancellationToken cancellationToken)
    {
        const double walkDurationSeconds = 3.0;

        Point leftCenter = LeftIconDropZone.ActualWidth > 0
            ? LeftIconDropZone.TranslatePoint(new Point(LeftIconDropZone.ActualWidth / 2.0, LeftIconDropZone.ActualHeight * 0.42), PoogieWalkCanvas)
            : new Point(85, 50);
        Point rightCenter = RightIconTile.ActualWidth > 0
            ? RightIconTile.TranslatePoint(new Point(RightIconTile.ActualWidth / 2.0, RightIconTile.ActualHeight * 0.42), PoogieWalkCanvas)
            : new Point(425, 50);

        double poogieWidth = PoogieImage.Width;
        double poogieHeight = PoogieImage.ActualHeight > 0 ? PoogieImage.ActualHeight : poogieWidth * 0.39;

        Canvas.SetLeft(PoogieImage, leftCenter.X - poogieWidth / 2.0);
        Canvas.SetTop(PoogieImage, leftCenter.Y - poogieHeight / 2.0);
        PoogieTranslate.X = 0;
        PoogieTranslate.Y = 0;
        PoogieWaddleRotate.Angle = 0;
        PoogieImage.Opacity = 0;
        PoogieImage.Visibility = Visibility.Visible;

        double totalDx = rightCenter.X - leftCenter.X;
        var stopwatch = Stopwatch.StartNew();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };

        void ResetVisuals()
        {
            timer.Stop();
            PoogieImage.Visibility = Visibility.Collapsed;
            PoogieImage.Opacity = 1;
            PoogieTranslate.X = 0;
            PoogieTranslate.Y = 0;
            PoogieWaddleRotate.Angle = 0;
        }

        CancellationTokenRegistration cancelReg = cancellationToken.Register(() =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                ResetVisuals();
                tcs.TrySetResult(false);
            });
        });

        timer.Tick += (_, _) =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                ResetVisuals();
                cancelReg.Dispose();
                tcs.TrySetResult(false);
                return;
            }

            double t = Math.Clamp(stopwatch.Elapsed.TotalSeconds / walkDurationSeconds, 0.0, 1.0);
            PoogieTranslate.X = totalDx * t;

            double stepPhase = t * 10.0 * Math.PI;
            PoogieTranslate.Y = -Math.Abs(Math.Sin(stepPhase)) * 7.5;
            PoogieWaddleRotate.Angle = Math.Sin(stepPhase) * 5.5;

            PoogieImage.Opacity = t < 0.05
                ? t / 0.05
                : (t > 0.94 ? (1.0 - t) / 0.06 : 1.0);

            if (t >= 1.0)
            {
                ResetVisuals();
                cancelReg.Dispose();
                tcs.TrySetResult(true);
            }
        };

        timer.Start();
        return tcs.Task;
    }

    private static string? TryFindDonorTemplate(string sourcePath, string? outputPath, SaveVariant targetVariant)
    {
        if (CanLoadAsDonor(sourcePath, targetVariant))
        {
            return sourcePath;
        }

        if (!string.IsNullOrWhiteSpace(outputPath)
            && (File.Exists(outputPath) || Directory.Exists(outputPath))
            && CanLoadAsDonor(outputPath, targetVariant))
        {
            return outputPath;
        }

        string expectedFile = targetVariant == SaveVariant.Mh1 ? "BISLPM-65495MH.psu" : "BISLPM-65869MHG.psu";
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, "samples", "extracted", expectedFile);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        return null;
    }

    private static bool CanLoadAsDonor(string path, SaveVariant targetVariant)
    {
        try
        {
            var loaded = SaveInputReader.Load(path, targetVariant);
            SaveCipher.Decrypt(loaded.EncryptedPayload, targetVariant, loaded.PayloadFileName);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SetBusy(bool busy, string? busyMessage = null)
    {
        _isBusy = busy;
        ClearSourceButton.IsEnabled = !busy;
        OptionsBorder.IsEnabled = !busy && _sourceSummary is not null;
        bool arrowEnabled = !busy && _sourceSummary is not null;
        ConvertArrowButton.IsEnabled = arrowEnabled;
        ConvertArrowPath.Fill = arrowEnabled ? GoldAccentBrush : DefaultMutedBrush;

        if (busy && !string.IsNullOrWhiteSpace(busyMessage))
        {
            StatusPanel.Visibility = Visibility.Visible;
            StatusHeaderText.Foreground = BusyBrush;
            StatusHeaderText.Text = busyMessage;
            StatusNextStepText.Visibility = Visibility.Collapsed;
            LogExpander.Visibility = Visibility.Collapsed;
            LogExpander.IsExpanded = false;
            _lastLogText = string.Empty;
        }
    }

    private void ShowSuccess(string modeLabel, MhTransferMode mode, string outputPath, Mh1ToMhgConversionResult result, bool isMemoryCardOutput)
    {
        var r = result.Report;
        var sb = new StringBuilder();
        sb.AppendLine($"Mode: {modeLabel}");
        sb.AppendLine($"Source: {_sourcePath}");
        sb.AppendLine($"Output: {outputPath}{(isMemoryCardOutput ? " (backup created as .bak)" : string.Empty)}");
        sb.AppendLine($"Character: {r.SourceCharacterName} -> {r.TargetCharacterName}");
        sb.AppendLine($"Zenny: {r.Zenny:N0}z");
        if (r.SourceHunterRank > 0 || r.TargetHunterRank > 0 || r.SourceHunterRankPoints > 0 || r.TargetHunterRankPoints > 0)
        {
            sb.AppendLine($"Hunter Rank: HR {r.SourceHunterRank} ({r.SourceHunterRankPoints:N0} HRP) -> HR {r.TargetHunterRank} ({r.TargetHunterRankPoints:N0} HRP)");
        }
        if (r.TownQuestsCleared > 0)
        {
            sb.AppendLine($"Town Quests: {r.TownQuestsCleared} cleared (1*-3* carried over; Village reset)");
        }
        sb.AppendLine($"Equipment: {r.EquipmentEntriesWritten}/{r.EquipmentEntriesRead}");
        sb.Append($"Items: {r.ItemBoxEntriesWritten}/{r.ItemBoxEntriesRead}");

        if (r.Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Notes:");
            foreach (string warning in r.Warnings)
            {
                sb.AppendLine($"  - {warning}");
            }
        }

        string nextStep = (mode, isMemoryCardOutput) switch
        {
            (MhTransferMode.Direct, true) => "Next step: Boot Monster Hunter G in PCSX2 with this memory card and load your character.",
            (MhTransferMode.Direct, false) => "Next step: Import this .psu file into your MHG memory card (e.g., with mymc or PCSX2), then boot Monster Hunter G.",
            (MhTransferMode.Import, true) => "Next step: Boot Monster Hunter G in PCSX2 with this memory card and choose Data Transfer on the title screen.",
            (MhTransferMode.Import, false) => "Next step: Import this .psu file into your memory card, then boot Monster Hunter G and choose Data Transfer on the title screen.",
            _ => string.Empty
        };

        _lastLogText = sb.ToString().TrimEnd();
        LogTextBox.Text = _lastLogText;
        LogExpander.IsExpanded = false;
        LogExpander.Visibility = Visibility.Visible;

        StatusPanel.Visibility = Visibility.Visible;
        StatusHeaderText.Foreground = SuccessBrush;
        StatusHeaderText.Text = $"Done — {modeLabel}";
        StatusNextStepText.Foreground = DefaultTextBrush;
        StatusNextStepText.Text = nextStep;
        StatusNextStepText.Visibility = string.IsNullOrEmpty(nextStep) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowError(string modeLabel, string message)
    {
        _lastLogText = $"Mode: {modeLabel}{Environment.NewLine}Source: {_sourcePath}{Environment.NewLine}Error: {message}";
        LogTextBox.Text = _lastLogText;
        LogExpander.IsExpanded = false;
        LogExpander.Visibility = Visibility.Visible;

        StatusPanel.Visibility = Visibility.Visible;
        StatusHeaderText.Foreground = ErrorBrush;
        StatusHeaderText.Text = $"Failed — {modeLabel}";
        StatusNextStepText.Foreground = DefaultMutedBrush;
        StatusNextStepText.Text = message;
        StatusNextStepText.Visibility = Visibility.Visible;
    }

    private void ExportLogButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastLogText))
        {
            return;
        }

        var saveLog = new SaveFileDialog
        {
            Title = "Export Conversion Log",
            Filter = "Text File (*.txt)|*.txt|All Files (*.*)|*.*",
            FileName = "mh-save-converter-log.txt"
        };

        if (saveLog.ShowDialog(this) == true)
        {
            File.WriteAllText(saveLog.FileName, _lastLogText + Environment.NewLine, Encoding.UTF8);
        }
    }
}
