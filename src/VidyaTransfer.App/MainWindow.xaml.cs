using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using VidyaTransfer.Core;

namespace VidyaTransfer.App;

public partial class MainWindow : Window
{
    private const string VidyaFilter = "Vidya files (*.vidya)|*.vidya|All files (*.*)|*.*";

    private readonly TransferService _service = new();
    private readonly ObservableCollection<BookRow> _exportBooks = new();
    private readonly ObservableCollection<BookRow> _targetBooks = new();
    private readonly AppSettings _settings;
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _resultAuto = true;
    private bool _updatingResult;

    public MainWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        BookGrid.ItemsSource = _exportBooks;
        TargetGrid.ItemsSource = _targetBooks;
        UpdateModeHint();
    }

    // ------------------------------------------------------------------ startup

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        LibraryBox.Text = _settings.ExportLibrary ?? string.Empty;
        ExportOutputBox.Text = _settings.ExportOutput ?? string.Empty;
        SourceBox.Text = _settings.ImportSource ?? string.Empty;
        TargetBox.Text = _settings.ImportTarget ?? string.Empty;

        _updatingResult = true;
        ResultBox.Text = _settings.ImportResult ?? string.Empty;
        _updatingResult = false;
        _resultAuto = string.IsNullOrWhiteSpace(_settings.ImportResult) ||
                      string.Equals(_settings.ImportResult, DefaultResult(TargetBox.Text),
                          StringComparison.OrdinalIgnoreCase);
        UpdateDefaultResult();

        if (File.Exists(LibraryBox.Text))
            await LoadLibraryAsync(LibraryBox.Text, showErrors: false);
        if (File.Exists(TargetBox.Text))
            await LoadTargetAsync(TargetBox.Text, showErrors: false);
        if (File.Exists(SourceBox.Text))
            await InspectSourceAsync(SourceBox.Text, showErrors: false);
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_busy)
        {
            MessageBox.Show(this,
                "A transfer is still running.\n\nClick Cancel and wait for it to stop before closing.",
                "Vidya Book Transfer", MessageBoxButton.OK, MessageBoxImage.Information);
            e.Cancel = true;
            return;
        }

        SaveSettings();
    }

    // ------------------------------------------------------------------ export

    private async void BrowseLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Choose a .vidya library",
            Filter = VidyaFilter,
            CheckFileExists = true,
            InitialDirectory = StartFolder(LibraryBox.Text),
        };
        if (dialog.ShowDialog(this) != true)
            return;

        LibraryBox.Text = dialog.FileName;
        await LoadLibraryAsync(dialog.FileName, showErrors: true);
    }

    private async void RefreshLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && !string.IsNullOrWhiteSpace(LibraryBox.Text))
            await LoadLibraryAsync(LibraryBox.Text.Trim(), showErrors: true);
    }

    private async Task LoadLibraryAsync(string path, bool showErrors)
    {
        try
        {
            SetReading("Reading library…");
            var books = await Task.Run(() => _service.ListBooks(path));
            _exportBooks.Clear();
            foreach (var book in books)
                _exportBooks.Add(ToRow(book));
            ExportCountText.Text = books.Count == 1 ? "1 book" : $"{books.Count} books";
            AppendLog($"library: {books.Count} book(s) in {path}");
        }
        catch (Exception ex)
        {
            AppendLog("error reading library: " + ex.Message);
            if (showErrors)
                ShowError($"Could not read the library:\n\n{ex.Message}");
        }
        finally
        {
            EndReading();
        }
    }

    private void BookGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BookGrid.SelectedItem is BookRow book && string.IsNullOrWhiteSpace(ExportOutputBox.Text))
        {
            var leaf = book.UrlPath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
                       ?? $"book-{book.Id}";
            var libraryFolder = Path.GetDirectoryName(SafeFullPath(LibraryBox.Text)) ?? string.Empty;
            ExportOutputBox.Text = Path.Combine(libraryFolder, leaf + ".vidya");
        }
    }

    private void BrowseExportOutput_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Save the book as",
            Filter = VidyaFilter,
            DefaultExt = ".vidya",
            AddExtension = true,
            OverwritePrompt = false,
            InitialDirectory = StartFolder(ExportOutputBox.Text),
            FileName = Path.GetFileName(ExportOutputBox.Text),
        };
        if (dialog.ShowDialog(this) == true)
            ExportOutputBox.Text = dialog.FileName;
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var library = LibraryBox.Text.Trim();
        if (!File.Exists(library))
        {
            ShowError("Choose an existing .vidya library.");
            return;
        }
        if (BookGrid.SelectedItem is not BookRow book)
        {
            ShowError("Choose the book you want to export.");
            return;
        }

        var output = ExportOutputBox.Text.Trim();
        if (output.Length == 0)
        {
            ShowError("Choose where to save the single-book file.");
            return;
        }

        if (File.Exists(output))
        {
            var replace = MessageBox.Show(this,
                $"The file already exists:\n\n{output}\n\nReplace it?",
                "Export", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (replace != MessageBoxResult.Yes)
                return;
            try
            {
                File.Delete(output);
            }
            catch (Exception ex)
            {
                ShowError($"Could not replace the existing file:\n\n{ex.Message}");
                return;
            }
        }

        AppendLog($"exporting '{book.Title}'…");
        var result = await RunAsync("Exporting", (progress, token) =>
            _service.Export(library, book.Id.ToString(CultureInfo.InvariantCulture), output, progress, token));

        if (result != null)
        {
            _settings.ExportLibrary = library;
            _settings.ExportOutput = output;
        }
    }

    // ------------------------------------------------------------------ import

    private async void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Choose the single-book .vidya file",
            Filter = VidyaFilter,
            CheckFileExists = true,
            InitialDirectory = StartFolder(SourceBox.Text),
        };
        if (dialog.ShowDialog(this) != true)
            return;

        SourceBox.Text = dialog.FileName;
        await InspectSourceAsync(dialog.FileName, showErrors: true);
    }

    private async void BrowseTarget_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Choose the target .vidya library",
            Filter = VidyaFilter,
            CheckFileExists = true,
            InitialDirectory = StartFolder(TargetBox.Text),
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var oldTarget = TargetBox.Text;
        TargetBox.Text = dialog.FileName;
        TargetChanged(oldTarget);
        await LoadTargetAsync(dialog.FileName, showErrors: true);
    }

    private async void RefreshTarget_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || string.IsNullOrWhiteSpace(TargetBox.Text))
            return;

        TargetChanged(TargetBox.Text);
        await LoadTargetAsync(TargetBox.Text.Trim(), showErrors: true);
    }

    private async Task LoadTargetAsync(string path, bool showErrors, long? keepId = null)
    {
        try
        {
            SetReading("Reading target library…");
            var books = await Task.Run(() => _service.ListBooks(path));
            _targetBooks.Clear();
            foreach (var book in books)
                _targetBooks.Add(ToRow(book));
            if (keepId is { } id)
                TargetGrid.SelectedItem = _targetBooks.FirstOrDefault(b => b.Id == id);
            AppendLog($"target: {books.Count} book(s) in {path}");
        }
        catch (Exception ex)
        {
            AppendLog("error reading target: " + ex.Message);
            if (showErrors)
                ShowError($"Could not read the target library:\n\n{ex.Message}");
        }
        finally
        {
            EndReading();
        }
    }

    private async Task InspectSourceAsync(string path, bool showErrors)
    {
        try
        {
            var books = await Task.Run(() => _service.ListBooks(path));
            var titles = string.Join(", ", books.Select(b => b.Title));
            AppendLog($"source: {books.Count} book(s){(titles.Length == 0 ? string.Empty : " — " + titles)}");
        }
        catch (Exception ex)
        {
            AppendLog("error reading source: " + ex.Message);
            if (showErrors)
                ShowError($"Could not read the source file:\n\n{ex.Message}");
        }
    }

    private void ImportMode_Changed(object sender, RoutedEventArgs e) => UpdateModeHint();

    private void TargetGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Selection is validated when Import is pressed; this handler exists so the grid can
        // expose the same interaction as the export list.
    }

    private void UpdateModeHint()
    {
        if (ModeHint == null)
            return;

        var fill = FillPlaceholderRadio.IsChecked == true;
        ModeHint.Text = fill
            ? "Keeps the placeholder's title, slug and cover. Its stub entries (if any) are removed first."
            : InsideBookRadio?.IsChecked == true
                ? "Adds the new book as a child inside the selected book; the title and slug come from the source book."
                : "Adds the new book next to the selected book, in the same place of the tree and directly below it; the title and slug come from the source book.";
        if (StubCheck != null)
            StubCheck.IsEnabled = fill && !_busy;
    }

    private void ResultBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_updatingResult)
            _resultAuto = false;
    }

    private void BrowseResult_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || OverwriteCheck.IsChecked == true)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Write the merged library as",
            Filter = VidyaFilter,
            DefaultExt = ".vidya",
            AddExtension = true,
            OverwritePrompt = false,
            InitialDirectory = StartFolder(ResultBox.Text),
            FileName = Path.GetFileName(ResultBox.Text),
        };
        if (dialog.ShowDialog(this) == true)
            ResultBox.Text = dialog.FileName;
    }

    private void OverwriteCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ResultBox == null)
            return;

        var overwrite = OverwriteCheck.IsChecked == true;
        ResultBox.IsEnabled = !overwrite;
        BrowseResultButton.IsEnabled = !overwrite;

        if (!overwrite && string.IsNullOrWhiteSpace(ResultBox.Text))
        {
            _resultAuto = true;
            UpdateDefaultResult();
        }
    }

    private void UpdateDefaultResult()
    {
        if (!_resultAuto)
            return;

        var defaultResult = DefaultResult(TargetBox.Text);
        if (defaultResult == null)
            return;

        _updatingResult = true;
        ResultBox.Text = defaultResult;
        _updatingResult = false;
    }

    /// <summary>Keep the suggested output in step with a newly chosen target.</summary>
    private void TargetChanged(string? oldTarget)
    {
        if (_resultAuto ||
            string.IsNullOrWhiteSpace(ResultBox.Text) ||
            string.Equals(ResultBox.Text.Trim(), DefaultResult(oldTarget),
                StringComparison.OrdinalIgnoreCase))
        {
            _resultAuto = true;
            UpdateDefaultResult();
        }
    }

    private static string? DefaultResult(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return null;

        try
        {
            var full = Path.GetFullPath(target.Trim());
            return Path.Combine(
                Path.GetDirectoryName(full) ?? string.Empty,
                Path.GetFileNameWithoutExtension(full) + "_merged.vidya");
        }
        catch
        {
            return null;
        }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var source = SourceBox.Text.Trim();
        var target = TargetBox.Text.Trim();
        if (!File.Exists(source))
        {
            ShowError("Choose the single-book .vidya file to import.");
            return;
        }
        if (!File.Exists(target))
        {
            ShowError("Choose the target .vidya library.");
            return;
        }
        if (TargetGrid.SelectedItem is not BookRow selection)
        {
            ShowError(FillPlaceholderRadio.IsChecked == true
                ? "Choose the empty placeholder book to fill."
                : "Choose the book or category that will hold the new book.");
            return;
        }

        var fill = FillPlaceholderRadio.IsChecked == true;
        var overwrite = OverwriteCheck.IsChecked == true;
        var output = overwrite ? target : ResultBox.Text.Trim();

        if (!overwrite)
        {
            if (output.Length == 0)
            {
                ShowError("Choose the result file.");
                return;
            }
            if (File.Exists(output))
            {
                ShowError($"The result file already exists:\n\n{output}\n\nChoose another name; the target library and existing files are never overwritten here.");
                return;
            }
        }
        else
        {
            var answer = MessageBox.Show(this,
                "This will change the target library itself:\n\n" + target +
                "\n\nA backup named\n" + Path.GetFileName(target) + ".bak-YYYYMMDD-HHMMSS\n" +
                "is written next to it first.\n\nContinue?",
                "Overwrite target", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes)
                return;
        }

        // Read UI state here: the work below runs on a background thread, which must not touch controls.
        var replaceStub = fill && StubCheck.IsChecked == true;
        var inside = !fill && InsideBookRadio.IsChecked == true;
        var selectionId = selection.Id.ToString(CultureInfo.InvariantCulture);

        AppendLog($"importing '{selection.Title}'…");
        var result = await RunAsync("Importing", (progress, token) =>
            _service.Import(
                source,
                target,
                output,
                sourceBook: null,
                into: fill ? selectionId : null,
                parent: inside ? selectionId : null,
                after: (!fill && !inside) ? selectionId : null,
                replaceStub: replaceStub,
                inPlace: overwrite,
                progress: progress,
                cancellationToken: token));

        if (result != null)
        {
            _settings.ImportSource = source;
            _settings.ImportTarget = target;
            _settings.ImportResult = overwrite ? null : output;
            if (overwrite)
                await LoadTargetAsync(target, showErrors: false, keepId: selection.Id);
        }
    }

    // ------------------------------------------------------------------ run/log

    private async Task<TransferResult?> RunAsync(string action,
        Func<IProgress<TransferProgress>?, CancellationToken, TransferResult> work)
    {
        if (_busy)
            return null;

        _cts = new CancellationTokenSource();
        SetBusy(true);
        TransferProgress.Value = 0;
        PercentText.Text = "0%";
        StatusText.Text = action + "…";

        try
        {
            var progress = new Progress<TransferProgress>(update =>
            {
                TransferProgress.Value = update.Percent;
                PercentText.Text = update.Percent + "%";
                StatusText.Text = update.Message;
            });

            var result = await Task.Run(() => work(progress, _cts.Token));

            foreach (var line in result.Log)
                AppendLog(line);
            AppendLog(result.Message);

            if (result.Problems.Count == 0)
            {
                AppendLog("validation: OK");
            }
            else
            {
                var problems = "validation problems: " + string.Join("; ", result.Problems);
                AppendLog(problems);
                MessageBox.Show(this, problems, "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            StatusText.Text = "Done.";
            return result;
        }
        catch (OperationCanceledException)
        {
            AppendLog("canceled");
            StatusText.Text = "Canceled.";
            return null;
        }
        catch (VidyaTransferException ex)
        {
            ReportError(ex.Message);
            return null;
        }
        catch (SqliteException ex)
        {
            ReportError(ex.Message);
            return null;
        }
        catch (Exception ex)
        {
            AppendLog(ex.ToString());
            ReportError(ex.Message);
            return null;
        }
        finally
        {
            SetBusy(false);
            _cts.Dispose();
            _cts = null;
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Tabs.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;
        Cursor = busy ? Cursors.Wait : Cursors.Arrow;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_cts == null)
            return;
        AppendLog("canceling…");
        CancelButton.IsEnabled = false;
        _cts.Cancel();
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e) => LogBox.Clear();

    private void AppendLog(string message)
    {
        if (string.IsNullOrEmpty(message) || LogBox == null)
            return;
        LogBox.AppendText(message + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    private void ReportError(string message)
    {
        AppendLog("error: " + message);
        StatusText.Text = "Error.";
        ShowError(message);
    }

    private void ShowError(string message)
        => MessageBox.Show(this, message, "Vidya Book Transfer", MessageBoxButton.OK, MessageBoxImage.Error);

    private void SetReading(string status)
    {
        Cursor = Cursors.Wait;
        StatusText.Text = status;
    }

    private void EndReading()
    {
        Cursor = Cursors.Arrow;
        if (!_busy)
            StatusText.Text = "Ready.";
    }

    private static BookRow ToRow(BookInfo book) => new()
    {
        Id = book.Id,
        Title = book.Title,
        UrlPath = book.UrlPath,
        Entries = book.Entries,
    };

    // ------------------------------------------------------------------ drag/drop

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_busy && DroppedVidya(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_busy)
            return;
        var path = DroppedVidya(e);
        if (path == null)
            return;

        e.Handled = true;
        if (Tabs.SelectedIndex == 0)
        {
            LibraryBox.Text = path;
            await LoadLibraryAsync(path, showErrors: true);
            return;
        }

        if (string.IsNullOrWhiteSpace(SourceBox.Text) || !File.Exists(SourceBox.Text))
        {
            SourceBox.Text = path;
            await InspectSourceAsync(path, showErrors: true);
        }
        else
        {
            var oldTarget = TargetBox.Text;
            TargetBox.Text = path;
            TargetChanged(oldTarget);
            await LoadTargetAsync(path, showErrors: true);
        }
    }

    private void PathBox_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_busy && DroppedVidya(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void PathBox_Drop(object sender, DragEventArgs e)
    {
        if (_busy || sender is not TextBox box)
            return;

        var path = DroppedVidya(e);
        if (path == null)
            return;

        e.Handled = true;
        var previous = box.Text;
        box.Text = path;

        if (ReferenceEquals(box, LibraryBox))
            await LoadLibraryAsync(path, showErrors: true);
        else if (ReferenceEquals(box, TargetBox))
        {
            TargetChanged(previous);
            await LoadTargetAsync(path, showErrors: true);
        }
        else if (ReferenceEquals(box, SourceBox))
            await InspectSourceAsync(path, showErrors: true);
    }

    private static string? DroppedVidya(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return null;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files)
            return null;
        return files.FirstOrDefault(file =>
            file.EndsWith(".vidya", StringComparison.OrdinalIgnoreCase) && File.Exists(file));
    }

    // ------------------------------------------------------------------ helpers

    private void SaveSettings()
    {
        _settings.ExportLibrary = NullIfEmpty(LibraryBox.Text);
        _settings.ExportOutput = NullIfEmpty(ExportOutputBox.Text);
        _settings.ImportSource = NullIfEmpty(SourceBox.Text);
        _settings.ImportTarget = NullIfEmpty(TargetBox.Text);
        _settings.ImportResult = NullIfEmpty(ResultBox.Text);
        _settings.Save();
    }

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch
        {
            return path;
        }
    }

    private static string StartFolder(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                var full = Path.GetFullPath(path.Trim());
                var directory = File.Exists(full) || !Directory.Exists(full)
                    ? Path.GetDirectoryName(full)
                    : full;
                while (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    directory = Path.GetDirectoryName(directory);
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    return directory;
            }
        }
        catch
        {
            // fall through to My Documents
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }
}
