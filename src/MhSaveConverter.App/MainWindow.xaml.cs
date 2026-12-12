using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using MhSaveConverter.Core;

namespace MhSaveConverter.App;

public partial class MainWindow : Window
{
    private string? _preselectedSourcePath;
    private readonly Ps2IconRenderer? _mh1IconRenderer;
    private readonly Ps2IconRenderer? _mhgIconRenderer;

    public MainWindow()
    {
        InitializeComponent();
        _mh1IconRenderer = Ps2IconRenderer.TryAttach(Mh1IconVisual, "Assets", loadAnim: true, initialAngleDegrees: 0.0, degreesPerSecond: 72.0);
        _mhgIconRenderer = Ps2IconRenderer.TryAttach(MhgIconVisual, "Assets/mhg_icon", loadAnim: false, initialAngleDegrees: 145.0, degreesPerSecond: 61.0);
        Closed += (_, _) =>
        {
            _mh1IconRenderer?.Stop();
            _mhgIconRenderer?.Stop();
        };
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
        {
            return;
        }

        string path = files[0];
        if (File.Exists(path) || Directory.Exists(path))
        {
            SetPreselectedSource(path);
        }
    }

    private void ClearSourceButton_Click(object sender, RoutedEventArgs e)
    {
        _preselectedSourcePath = null;
        SourceHintText.Text = "Drop an MH1W save (.ps2 / .psu) or click below";
        ClearSourceButton.Visibility = Visibility.Collapsed;
    }

    private void SetPreselectedSource(string path)
    {
        _preselectedSourcePath = path;
        SourceHintText.Text = $"Source save: {Path.GetFileName(path)}";
        ClearSourceButton.Visibility = Visibility.Visible;
    }

    private async void ConvertToMh1jButton_Click(object sender, RoutedEventArgs e)
    {
        await RunConversionFlowAsync(MhTransferMode.Import);
    }

    private async void ImportDirectToGButton_Click(object sender, RoutedEventArgs e)
    {
        await RunConversionFlowAsync(MhTransferMode.Direct);
    }

    private async Task RunConversionFlowAsync(MhTransferMode mode)
    {
        bool isDirect = mode == MhTransferMode.Direct;
        string modeLabel = isDirect ? "Import MH1W direct to G" : "Convert MH1W to MH1J";
        SaveVariant targetVariant = Mh1ToMhgConverter.ResolveTargetVariant(mode);
        string targetSaveName = isDirect ? "BISLPM-65869MHG" : "BISLPM-65495MH";

        // 1. Resolve source MH1W save
        string? sourcePath = _preselectedSourcePath;
        if (string.IsNullOrWhiteSpace(sourcePath) || (!File.Exists(sourcePath) && !Directory.Exists(sourcePath)))
        {
            var openSource = new OpenFileDialog
            {
                Title = $"{modeLabel} — Select MH1W Source Save",
                Filter = "PS2 Saves (*.ps2;*.mcd;*.psu)|*.ps2;*.mcd;*.psu|All Files (*.*)|*.*",
                CheckFileExists = true
            };

            if (openSource.ShowDialog(this) != true)
            {
                return;
            }

            sourcePath = openSource.FileName;
        }

        // 2. Resolve output path
        string defaultFileName = isDirect
            ? $"{Path.GetFileNameWithoutExtension(sourcePath)}_mhg.psu"
            : $"{Path.GetFileNameWithoutExtension(sourcePath)}_mh1jp.psu";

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

        string outputPath = saveOutput.FileName;

        // Warn if overwriting a non-.ps2/.mcd file, since .ps2/.mcd intentionally injects with .bak backup
        bool isMemoryCardOutput = outputPath.EndsWith(".ps2", StringComparison.OrdinalIgnoreCase)
            || outputPath.EndsWith(".mcd", StringComparison.OrdinalIgnoreCase);

        if (!isMemoryCardOutput && File.Exists(outputPath))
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

        // 3. Auto-discover donor template or prompt user
        string? donorPath = TryFindDonorTemplate(sourcePath, outputPath, targetVariant);
        if (donorPath is null)
        {
            var openDonor = new OpenFileDialog
            {
                Title = $"Select Donor {targetSaveName} Save (.psu or .ps2)",
                Filter = "PS2 Saves (*.psu;*.ps2;*.mcd)|*.psu;*.ps2;*.mcd|All Files (*.*)|*.*",
                CheckFileExists = true
            };

            if (openDonor.ShowDialog(this) != true)
            {
                return;
            }

            donorPath = openDonor.FileName;
        }

        // 4. Execute conversion
        SetBusy(true, $"Converting ({modeLabel})...");
        try
        {
            Mh1ToMhgConversionResult result = await Task.Run(() =>
                MhSaveConverterService.ConvertFile(
                    sourcePath: sourcePath,
                    donorTemplatePath: donorPath,
                    outputPath: outputPath,
                    mode: mode));

            ShowSuccess(modeLabel, outputPath, result, isMemoryCardOutput);
        }
        catch (Exception ex)
        {
            ShowError(modeLabel, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string? TryFindDonorTemplate(string sourcePath, string outputPath, SaveVariant targetVariant)
    {
        if (CanLoadAsDonor(sourcePath, targetVariant))
        {
            return sourcePath;
        }

        if ((File.Exists(outputPath) || Directory.Exists(outputPath)) && CanLoadAsDonor(outputPath, targetVariant))
        {
            return outputPath;
        }

        // Check bundled/adjacent samples folder if running from the repository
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
        ConvertToMh1jButton.IsEnabled = !busy;
        ImportDirectToGButton.IsEnabled = !busy;

        if (busy && !string.IsNullOrWhiteSpace(busyMessage))
        {
            StatusPanel.Visibility = Visibility.Visible;
            StatusHeaderText.Text = busyMessage;
            StatusDetailsText.Text = string.Empty;
        }
    }

    private void ShowSuccess(string modeLabel, string outputPath, Mh1ToMhgConversionResult result, bool isMemoryCardOutput)
    {
        var r = result.Report;
        var sb = new StringBuilder();
        sb.AppendLine($"Character: {r.SourceCharacterName} -> {r.TargetCharacterName}");
        sb.AppendLine($"Zenny: {r.Zenny:N0}z | Equipment: {r.EquipmentEntriesWritten}/{r.EquipmentEntriesRead} | Items: {r.ItemBoxEntriesWritten}/{r.ItemBoxEntriesRead}");
        sb.Append($"Saved to: {outputPath}");
        if (isMemoryCardOutput)
        {
            sb.Append(" (backup created as .bak)");
        }

        if (r.Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.Append($"Notes: {string.Join("; ", r.Warnings)}");
        }

        StatusPanel.Visibility = Visibility.Visible;
        StatusHeaderText.Text = $"Done — {modeLabel}";
        StatusDetailsText.Text = sb.ToString();
    }

    private void ShowError(string modeLabel, string message)
    {
        StatusPanel.Visibility = Visibility.Visible;
        StatusHeaderText.Text = $"Failed — {modeLabel}";
        StatusDetailsText.Text = message;
    }
}
