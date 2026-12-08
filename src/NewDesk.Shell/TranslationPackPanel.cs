using System.IO;
using System.Net.Http;
using System.Globalization;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using NewDesk.Platform;
using NewDesk.Shell.Translation;

namespace NewDesk.Shell;

/// <summary>
/// The translation pack's state with its buttons (download, load from a file, remove), the same in Settings and in
/// the snip text window when the pack is missing.
/// </summary>
internal sealed class TranslationPackPanel : StackPanel
{
    /// <summary>Where NewDesk downloads the pack from (built by the translation-pack workflow).</summary>
    public static readonly Uri PackAddress = new("https://github.com/tp-yp/new-desk/releases/download/translation-pack/newdesk-translation-pack.zip");

    /// <summary>
    /// Whether the pack is published at <see cref="PackAddress"/> yet. Off for now (the owner chose loading from a
    /// file, 2026-12-08): the download button stays hidden until a pack is published there.
    /// </summary>
    public static readonly bool CanDownload;

    /// <summary>About how big the download is, in MB (both directions).</summary>
    public const int DownloadMb = 190;

    private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Height = 4, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed, Minimum = 0, Maximum = 1 };
    private readonly WrapPanel _buttons = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _download;
    private readonly Button _load;
    private readonly Button _remove;
    private CancellationTokenSource? _work;

    /// <summary>Raised on the UI thread when the pack was installed.</summary>
    public event Action? Installed;

    public TranslationPackPanel()
    {
        _download = MakeButton(Strings.TrDownload, () => _ = Download());
        _load = MakeButton(Strings.TrLoadFile, () => _ = LoadFile());
        _remove = MakeButton(Strings.TrRemove, Remove);
        Children.Add(_state);
        Children.Add(_progress);
        Children.Add(_buttons);
        _buttons.Children.Add(_download);
        _buttons.Children.Add(_load);
        _buttons.Children.Add(_remove);
        Unloaded += (_, _) => _work?.Cancel();
        Refresh();
    }

    private static Button MakeButton(string text, Action click)
    {
        var button = new Button { Content = text, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 6) };
        button.Click += (_, _) => click();
        return button;
    }

    private void Refresh(string? message = null)
    {
        var installed = OfflineTranslator.IsInstalled;
        _state.Text = message ?? (installed
            ? string.Format(CultureInfo.CurrentCulture, Strings.TrInstalled, OfflineTranslator.SizeOnDisk() / (1024 * 1024))
            : CanDownload ? string.Format(CultureInfo.CurrentCulture, Strings.TrNotInstalled, DownloadMb) : Strings.TrNotInstalledFile);
        _download.Visibility = installed || !CanDownload ? Visibility.Collapsed : Visibility.Visible;
        _remove.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        _download.IsEnabled = _load.IsEnabled = _remove.IsEnabled = _work is null;
    }

    private async Task Download()
    {
        if (_work is not null) return;
        _work = new CancellationTokenSource();
        _progress.Visibility = Visibility.Visible;
        Refresh(string.Format(CultureInfo.CurrentCulture, Strings.TrDownloading, 0));
        long seen = 0;
        var progress = new Progress<double>(p =>
        {
            if (p < 0)
            {
                _progress.IsIndeterminate = true;
                _state.Text = string.Format(CultureInfo.CurrentCulture, Strings.TrDownloadingNoSize, ++seen / 16);
                return;
            }
            _progress.IsIndeterminate = false;
            _progress.Value = p;
            _state.Text = p >= 1 ? Strings.TrInstalling : string.Format(CultureInfo.CurrentCulture, Strings.TrDownloading, (int)(p * 100));
        });
        string? message;
        try
        {
            Log.Write($"Translation: downloading the pack from {PackAddress}");
            await OfflineTranslator.DownloadAsync(PackAddress, progress, _work.Token);
            Log.Write("Translation: pack installed.");
            message = null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            message = Strings.TrNotAvailable;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            Log.Write($"Translation: download failed: {ex.GetType().Name}: {ex.Message}");
            message = string.Format(CultureInfo.CurrentCulture, Strings.TrDownloadFailed, ex.Message);
        }
        Finish(message);
    }

    private async Task LoadFile()
    {
        if (_work is not null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Strings.TrPickFile, CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        _work = new CancellationTokenSource();
        _progress.Visibility = Visibility.Visible;
        _progress.IsIndeterminate = true;
        Refresh(Strings.TrInstalling);
        string? message;
        try
        {
            await OfflineTranslator.InstallFromZipAsync(dialog.FileName, _work.Token);
            Log.Write($"Translation: pack installed from {dialog.FileName}");
            message = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            Log.Write($"Translation: installing from a file failed: {ex.GetType().Name}: {ex.Message}");
            message = string.Format(CultureInfo.CurrentCulture, Strings.TrInstallFailed, ex.Message);
        }
        Finish(message);
    }

    private void Finish(string? message)
    {
        _work?.Dispose();
        _work = null;
        _progress.Visibility = Visibility.Collapsed;
        _progress.IsIndeterminate = false;
        var installed = OfflineTranslator.IsInstalled;
        Refresh(message ?? (installed ? Strings.TrDone : null));
        if (message is null && installed) Installed?.Invoke();
    }

    private void Remove()
    {
        try
        {
            OfflineTranslator.Remove();
            Log.Write("Translation: pack removed.");
            Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Refresh(ex.Message);
        }
    }
}
