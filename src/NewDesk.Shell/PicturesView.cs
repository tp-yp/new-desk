using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

internal static partial class WidgetViews
{
    /// <summary>How long each picture can stay, as offered in the widget's menu (seconds, and the words for it).</summary>
    public static readonly (int Seconds, string Text)[] PictureTimes =
    [
        (5, "5 שניות"), (10, "10 שניות"), (30, "30 שניות"), (60, "דקה"), (300, "5 דקות"), (900, "רבע שעה"), (3600, "שעה"),
    ];

    private static readonly HashSet<string> PictureTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".png", ".bmp", ".gif", ".tif", ".tiff", ".jfif", ".webp", ".heic",
    };

    /// <summary>Asks for the folder of a pictures widget. Returns true when the user picked one.</summary>
    public static bool ChoosePictureFolder(PlacedWidget widget)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Strings.WidgetPicturesChoose,
            InitialDirectory = widget.Folder is { } f && Directory.Exists(f) ? f : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog() != true) return false;
        widget.Folder = dialog.FolderName;
        Log.Write($"Desktop: pictures widget shows {widget.Folder}.");
        return true;
    }

    /// <summary>
    /// The pictures of a folder on the computer (and its sub-folders), one after another, each for the time the
    /// user chose. Pictures are read in the background, a screen-sized copy at most; the timer runs only while
    /// the widget is on screen.
    /// </summary>
    private sealed class PicturesView : StackPanel
    {
        private readonly PlacedWidget _widget;
        private readonly Action _changed;
        private readonly bool _small;
        private readonly Border _picture;
        private readonly TextBlock _message;
        private readonly Button _choose;
        private readonly DispatcherTimer _next = new(DispatcherPriority.Background);
        private List<string> _files = [];
        private int _at = -1;
        private int _generation;

        public PicturesView(PlacedWidget widget, bool small, Action changed)
        {
            _widget = widget;
            _changed = changed;
            _small = small;
            var medium = widget.Size == WidgetSize.Medium;
            Children.Add(Heading(WidgetKind.Pictures));
            _picture = new Border
            {
                Height = small ? 132 : medium ? 192 : 250,
                CornerRadius = new CornerRadius(Look.IsMaterial ? 18 : Look.IsMac ? 12 : 6),
                Background = Look.Hover,
                // The card is laid out right to left in Hebrew, which would show the picture mirrored.
                FlowDirection = FlowDirection.LeftToRight,
            };
            Children.Add(_picture);
            _message = Text("", 12, subtle: true);
            _message.TextWrapping = TextWrapping.Wrap;
            _message.Margin = new Thickness(0, 6, 0, 0);
            Children.Add(_message);
            _choose = FlatButton(Text(Strings.WidgetPicturesChoose, 12), () =>
            {
                if (!ChoosePictureFolder(_widget)) return;
                _changed();
                Load();
            });
            _choose.Background = Look.AccentSoft;
            _choose.Margin = new Thickness(0, 6, 0, 0);
            Children.Add(_choose);

            _next.Tick += (_, _) => Show(_at + 1);
            Loaded += (_, _) => Load();
            Unloaded += (_, _) => { _next.Stop(); _generation++; };
        }

        private void Load()
        {
            _next.Stop();
            var generation = ++_generation;
            var folder = _widget.Folder;
            _next.Interval = TimeSpan.FromSeconds(Math.Clamp(_widget.Seconds, 2, 24 * 3600));
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                Say(Strings.WidgetPicturesNone, choose: true);
                return;
            }
            Task.Run(() => FindPictures(folder)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
            {
                if (generation != _generation) return;
                _files = t.IsCompletedSuccessfully ? t.Result : [];
                if (_files.Count == 0)
                {
                    Say(Strings.WidgetPicturesEmpty, choose: true);
                    return;
                }
                Say(null, choose: false);
                Show(0);
                _next.Start();
            }), TaskScheduler.Default);
        }

        private static List<string> FindPictures(string folder)
        {
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                return Directory.EnumerateFiles(folder, "*", options)
                    .Where(f => PictureTypes.Contains(Path.GetExtension(f)))
                    .Take(5000)
                    .Order(StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Log.Write($"Desktop: pictures widget could not read {folder}: {ex.Message}");
                return [];
            }
        }

        private void Say(string? message, bool choose)
        {
            _message.Text = message ?? "";
            _message.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
            _choose.Visibility = choose ? Visibility.Visible : Visibility.Collapsed;
            if (choose) _picture.Background = Look.Hover;
        }

        /// <summary>Shows picture number <paramref name="index"/> (round again after the last); one that can't be read is skipped.</summary>
        private void Show(int index, int tries = 0)
        {
            if (_files.Count == 0 || tries >= Math.Min(_files.Count, 20)) return;
            _at = (index % _files.Count + _files.Count) % _files.Count;
            var file = _files[_at];
            var generation = _generation;
            var width = _small ? 400 : 800;
            Task.Run(() => Read(file, width)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
            {
                if (generation != _generation) return;
                if (t.IsCompletedSuccessfully && t.Result is { } bitmap)
                {
                    _picture.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
                    _picture.ToolTip = Path.GetFileName(file);
                }
                else Show(_at + 1, tries + 1);
            }), TaskScheduler.Default);
        }

        private static BitmapSource? Read(string file, int width)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = stream;
                bitmap.DecodePixelWidth = width;
                bitmap.CacheOption = BitmapCacheOption.OnLoad; // read now, so the file is not kept open
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.Rotation = RotationOf(file);
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                           or InvalidOperationException or System.Runtime.InteropServices.COMException or FileFormatException)
            {
                Log.Write($"Desktop: pictures widget skipped {file}: {ex.Message}");
                return null;
            }
        }

        /// <summary>Photos from a phone keep their turn in the EXIF orientation; turn them upright.</summary>
        private static Rotation RotationOf(string file)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (frame.Metadata is BitmapMetadata meta && meta.ContainsQuery("System.Photo.Orientation")
                    && meta.GetQuery("System.Photo.Orientation") is ushort orientation)
                    return orientation switch { 6 => Rotation.Rotate90, 3 => Rotation.Rotate180, 8 => Rotation.Rotate270, _ => Rotation.Rotate0 };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                           or InvalidOperationException or System.Runtime.InteropServices.COMException or FileFormatException) { }
            return Rotation.Rotate0;
        }
    }
}
