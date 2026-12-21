// Media Viewer — просмотрщик изображений и видео для Windows (WPF).
// Код совместим с C# 5 (без интерполяции строк и современных синтаксических сахаров),
// поэтому собирается и встроенным компилятором csc.exe (build.cmd), и Visual Studio (MediaViewer.sln).

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace MediaViewer
{
    internal static class Program
    {
        // Один экземпляр приложения: повторный запуск (в т.ч. открытие файла из Проводника)
        // передаёт путь в уже работающее окно через именованный канал и завершается.
        private const string PipeName = "VieNMedia_SingleInstance";
        private const string MutexName = "Local\\VieNMedia_SingleInstance_Mutex";

        [STAThread]
        private static void Main(string[] args)
        {
            // Один экземпляр гарантируется именованным мьютексом: при одновременном
            // запуске нескольких копий только одна завладеет мьютексом, остальные
            // передадут пути ей через канал и завершатся.
            Mutex mutex = null;
            bool owned = false;
            for (int attempt = 0; attempt < 6 && !owned; attempt++)
            {
                try
                {
                    mutex = new Mutex(false, MutexName);
                    owned = mutex.WaitOne(0);
                    if (!owned) { mutex.Dispose(); mutex = null; }
                }
                catch (AbandonedMutexException)
                {
                    owned = true; // предыдущий экземпляр завершился аварийно — мьютекс теперь наш
                }
                catch
                {
                    owned = true; // не удалось создать мьютекс — не блокируем запуск
                    break;
                }

                if (owned) break;
                if (TrySendToInstance(args)) return;
                Thread.Sleep(150); // существующий экземпляр ещё стартует или закрывается — пробуем ещё раз
            }

            if (!owned) return; // экземпляр есть, но не отвечает — не открываем второе окно

            try
            {
                RunSelf(args);
            }
            finally
            {
                try
                {
                    if (mutex != null)
                    {
                        mutex.ReleaseMutex();
                        mutex.Dispose();
                    }
                }
                catch { }
            }
        }

        private static bool TrySendToInstance(string[] args)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    pipe.Connect(1500);
                    var payload = string.Join("|", args ?? new string[0]);
                    var bytes = Encoding.UTF8.GetBytes(payload);
                    var len = BitConverter.GetBytes(bytes.Length);
                    pipe.Write(len, 0, len.Length);
                    pipe.Write(bytes, 0, bytes.Length);
                    pipe.Flush();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void RunSelf(string[] args)
        {
            var app = new Application();
            app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
            {
                MessageBox.Show("Произошла ошибка:\n\n" + e.Exception.Message, "VieNMedia",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                e.Handled = true;
            };

            // Гонка при быстром двойном запуске: оба процесса видят "канала нет" и оба
            // оказываются здесь. Второй NamedPipeServerStream бросает IOException — ретраим и
            // при неудаче работаем без приёма путей (окно всё равно открывается).
            var server = TryCreatePipeServer(PipeName);
            if (server != null)
                AcceptNext(app, server);

            var win = new MainWindow(args);
            app.Exit += delegate
            {
                try { if (server != null) server.Dispose(); } catch { }
            };
            app.Run(win);
        }

        // Принимает очередной запуск: читает путь(и), открывает их в существующем окне,
        // отключает клиента и снова встаёт на ожидание (иначе single-instance работал бы
        // только один раз за сессию).
        private static void AcceptNext(Application app, NamedPipeServerStream server)
        {
            try
            {
                server.BeginWaitForConnection(delegate(IAsyncResult ar)
                {
                    bool connected = false;
                    try
                    {
                        server.EndWaitForConnection(ar);
                        connected = true;
                    }
                    catch
                    {
                    }
                    if (!connected) return;

                    string[] received = ReadPayload(server);
                    try
                    {
                        app.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            var win = app.MainWindow as MainWindow;
                            if (win == null) return;
                            if (received != null && received.Length > 0 && received[0].Length > 0)
                                win.OpenPaths(received);
                            else
                                win.BringToFront(); // повторный запуск без аргументов — активируем окно
                        }));
                    }
                    catch
                    {
                    }

                    try { server.Disconnect(); } catch { }
                    AcceptNext(app, server);
                }, null);
            }
            catch
            {
                // сервер уже закрыт (выход из приложения) — больше не ждём
            }
        }

        private static NamedPipeServerStream TryCreatePipeServer(string name)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    return new NamedPipeServerStream(name, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                }
                catch (Exception)
                {
                    Thread.Sleep(150);
                }
            }
            return null;
        }

        private static string[] ReadPayload(NamedPipeServerStream server)
        {
            try
            {
                var lenBuf = new byte[4];
                if (!ReadExact(server, lenBuf, 4)) return null;
                int len = BitConverter.ToInt32(lenBuf, 0);
                if (len <= 0 || len > 64 * 1024 * 1024) return null;
                var buf = new byte[len];
                if (!ReadExact(server, buf, len)) return null;
                var payload = Encoding.UTF8.GetString(buf, 0, len);
                if (payload.Length == 0) return new string[0];
                return payload.Split('|');
            }
            catch
            {
                return null;
            }
        }

        private static bool ReadExact(Stream s, byte[] buf, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = s.Read(buf, read, count - read);
                if (n <= 0) return false;
                read += n;
            }
            return true;
        }
    }

    internal static class NativeMethods
    {
        // Естественная сортировка как в Проводнике Windows.
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int StrCmpLogicalW(string a, string b);

        // Тёмный заголовок окна (PLAN §5): DWMWA_USE_IMMERSIVE_DARK_MODE = 20 (Win10 2004+), 19 на старых сборках.
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int cb);

        // Single-instance: восстановить свёрнутое окно и вывести его на передний план.
        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        // Мигание иконки в панели задач (SW_RESTORE + FlashWindowEx).
        [StructLayout(LayoutKind.Sequential)]
        public struct FLASHWINFO
        {
            public uint cbSize;
            public IntPtr hwnd;
            public uint dwFlags;
            public uint uCount;
            public uint dwTimeout;
        }

        [DllImport("user32.dll")]
        public static extern bool FlashWindowEx(ref FLASHWINFO pwfi);
    }

    internal static class MediaTypes
    {
        private static readonly HashSet<string> _img = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _vid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static MediaTypes()
        {
            foreach (var e in new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".dib", ".tif", ".tiff",
                ".ico", ".webp", ".heic", ".heif", ".jfif", ".avif" }) _img.Add(e);
            foreach (var e in new[] { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".mpg",
                ".mpeg", ".asf", ".ts", ".m2ts", ".3gp", ".3g2", ".flv", ".vob", ".ogv" }) _vid.Add(e);
        }

        public static string ExtOf(string path) { return Path.GetExtension(path); }
        public static bool IsImageFile(string name) { return _img.Contains(ExtOf(name)); }
        public static bool IsVideoFile(string name) { return _vid.Contains(ExtOf(name)); }
        public static bool IsMediaFile(string name) { return _img.Contains(ExtOf(name)) || _vid.Contains(ExtOf(name)); }
    }

    internal sealed class FileItem : INotifyPropertyChanged
    {
        private BitmapSource _thumb;

        public string FilePath { get; private set; }
        public string Name { get; private set; }
        public bool IsVideo { get; private set; }
        public long Size { get; private set; }
        public string SizeText { get; private set; }

        public BitmapSource Thumb
        {
            get { return _thumb; }
            set
            {
                _thumb = value;
                var h = PropertyChanged;
                if (h != null) h(this, new PropertyChangedEventArgs("Thumb"));
            }
        }

        public FileItem(string path)
        {
            FilePath = path;
            Name = Path.GetFileName(path);
            IsVideo = MediaTypes.IsVideoFile(Name);
            try { Size = new FileInfo(path).Length; }
            catch { Size = 0; }
            SizeText = FormatSize(Size);
        }

        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "—";
            string[] units = { "Б", "КБ", "МБ", "ГБ" };
            double v = bytes;
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return v.ToString(u == 0 ? "0" : "0.0") + " " + units[u];
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public sealed class MainWindow : Window
    {
        private readonly ObservableCollection<FileItem> _files = new ObservableCollection<FileItem>();
        private readonly string[] _args;
        private string _lastFolder = "";
        private int _slideIntervalSec = 4;
        private double _winW = 1180, _winH = 720;
        private double _listWidth = 260;
        private WindowState _prevWindowState = WindowState.Normal;

        private ListBox _list;
        private Image _image;
        private MediaElement _media;
        private Grid _viewerGrid;
        private TextBlock _statusText;
        private TextBlock _folderText;
        private Border _dropOverlay;
        private StackPanel _videoBar;
        private Button _playBtn;
        private Button _slideBtn;
        private Slider _seek;
        private TextBlock _timeText;
        private Slider _volume;
        private Button _muteBtn;
        private ColumnDefinition _listCol;
        private GridSplitter _splitter;
        private bool _listCollapsed;

        private DispatcherTimer _slideshowTimer;
        private DispatcherTimer _videoTimer;
        private bool _muted;
        private bool _updatingSeek;
        private bool _videoPlaying;
        private bool _fullscreen;

        private int _current = -1;
        private Matrix _imgMatrix = Matrix.Identity;
        private MatrixTransform _imgTransform;
        private Matrix _panSnapshot;
        private Point _panStart;
        private bool _panning;
        private int _thumbToken;

        public MainWindow(string[] args)
        {
            _args = args ?? new string[0];
            LoadSettings();

            Title = "VieNMedia — просмотр медиафайлов";
            Width = _winW; Height = _winH;
            MinWidth = 640; MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            AllowDrop = true;
            Background = Theme.BgWindowBrush;

            BuildUi();
            SourceInitialized += OnSourceInitialized;

            DragOver += delegate(object s, DragEventArgs e)
            {
                e.Effects = DragDropEffects.Copy;
                _dropOverlay.Visibility = Visibility.Visible;
                e.Handled = true;
            };
            DragLeave += delegate(object s, DragEventArgs e)
            {
                // DragLeave всплывает и при переходе курсора на дочерний элемент:
                // скрываем оверлей только когда мышь реально вышла за пределы окна.
                var p = e.GetPosition(this);
                if (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight)
                    _dropOverlay.Visibility = Visibility.Collapsed;
            };
            Drop += OnDrop;
            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += OnLoaded;
            Closing += OnClosing;

            _slideshowTimer = new DispatcherTimer();
            _slideshowTimer.Tick += delegate { SlideshowTick(); };

            _videoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _videoTimer.Tick += delegate { UpdateVideoProgress(false); };
        }

        // ===== построение интерфейса (PLAN_modern_ui.md §3: тёмная тема, плавающие «пилюли») =====

        private void BuildUi()
        {
            var root = new Grid { Background = Theme.BgWindowBrush };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });  // контент (+ плавающие панели поверх)
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                        // статус-полоса

            // --- контент: список файлов | разделитель | просмотр ---
            var content = new Grid();
            content.ColumnDefinitions.Add(_listCol = new ColumnDefinition { Width = new GridLength(_listWidth) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var listPanel = new DockPanel { Margin = new Thickness(8, 8, 0, 8) };
            _folderText = new TextBlock
            {
                Foreground = Theme.TextSecondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(4, 0, 4, 6),
                FontSize = Theme.FontSecondary
            };
            DockPanel.SetDock(_folderText, Dock.Top);
            listPanel.Children.Add(_folderText);

            _list = new ListBox
            {
                ItemTemplate = CreateItemTemplate(),
                Background = Theme.BgSurfaceBrush,
                BorderBrush = Theme.StrokeBrush,
                BorderThickness = new Thickness(1),
                Foreground = Theme.TextPrimaryBrush,
                ItemContainerStyle = CreateListItemStyle(),
                FontFamily = Theme.UiFont
            };
            _list.ItemsSource = _files;
            _list.SelectionChanged += OnListSelectionChanged;
            _list.SizeChanged += OnListSizeChanged;
            _list.PreviewMouseRightButtonDown += OnListRightButtonDown;
            BuildListContextMenu();
            listPanel.Children.Add(_list); // последний элемент DockPanel заполняет остаток
            Grid.SetColumn(listPanel, 0);
            content.Children.Add(listPanel);

            _splitter = new GridSplitter
            {
                Width = 5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = Brushes.Transparent,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext
            };
            Grid.SetColumn(_splitter, 1);
            content.Children.Add(_splitter);

            _viewerGrid = new Grid { ClipToBounds = true, Background = Theme.BgWindowBrush };
            _viewerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _viewerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _viewerGrid.MouseWheel += OnViewerWheel;

            _image = new Image
            {
                Stretch = Stretch.Uniform,
                Visibility = Visibility.Collapsed,
                Cursor = Cursors.Arrow
            };
            _imgTransform = new MatrixTransform();
            _image.RenderTransform = _imgTransform;
            _image.MouseLeftButtonDown += OnImageMouseDown;
            _image.MouseMove += OnImageMouseMove;
            _image.MouseLeftButtonUp += OnImageMouseUp;
            _image.LostMouseCapture += OnImageLostMouseCapture;
            Grid.SetRow(_image, 0);
            _viewerGrid.Children.Add(_image);

            _media = new MediaElement
            {
                Stretch = Stretch.Uniform,
                Visibility = Visibility.Collapsed,
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Volume = 0.6
            };
            _media.MediaEnded += delegate { _videoPlaying = false; Step(1); };
            _media.MediaFailed += delegate(object s, ExceptionRoutedEventArgs e)
            {
                _videoPlaying = false;
                SetStatus("Не удалось воспроизвести этот формат. Правый клик по файлу в списке → «Открыть файл».");
            };
            _media.MediaOpened += delegate { UpdateVideoProgress(true); };
            Grid.SetRow(_media, 0);
            _viewerGrid.Children.Add(_media);

            // управление видео (seek/время/звук): живёт внутри нижней «пилюли», для картинок скрыто
            _videoBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Visibility = Visibility.Collapsed
            };
            _videoBar.Children.Add(Sep());
            _seek = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Width = 200,
                Margin = new Thickness(8, 4, 8, 4),
                VerticalAlignment = VerticalAlignment.Center,
                IsMoveToPointEnabled = true,
                IsEnabled = false
            };
            // перемотка применяется сразу при любом изменении значения пользователем
            // (клик по треку, перетаскивание ползунка, клавиатура); программные
            // обновления позиции из таймера помечены флагом _updatingSeek
            _seek.ValueChanged += delegate
            {
                if (_updatingSeek || !_seek.IsEnabled) return;
                SeekToSlider();
            };
            _timeText = new TextBlock
            {
                Foreground = Theme.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0),
                FontFamily = Theme.MonoFont
            };
            _muteBtn = Theme.MakeIconButton("Выключить/включить звук (M)", Icons.Volume, true, false, delegate { ToggleMute(); });
            _volume = new Slider
            {
                Minimum = 0,
                Maximum = 1,
                Value = 0.6,
                Width = 90,
                VerticalAlignment = VerticalAlignment.Center,
                IsMoveToPointEnabled = true,
                Margin = new Thickness(0, 4, 8, 4)
            };
            _volume.ValueChanged += delegate
            {
                if (_media != null) _media.Volume = _muted ? 0 : _volume.Value;
            };
            _videoBar.Children.Add(_seek);
            _videoBar.Children.Add(_timeText);
            _videoBar.Children.Add(_muteBtn);
            _videoBar.Children.Add(_volume);

            Grid.SetColumn(_viewerGrid, 2);
            content.Children.Add(_viewerGrid);
            Grid.SetRow(content, 0);
            root.Children.Add(content);

            // --- правая верхняя «пилюля»: папка, слайд-шоу,FullScreen, список, зум, поворот (PLAN §3) ---
            var topPill = Theme.MakePill();
            topPill.HorizontalAlignment = HorizontalAlignment.Right;
            topPill.VerticalAlignment = VerticalAlignment.Top;
            topPill.Margin = new Thickness(0, 8, 8, 0);
            var topRow = new StackPanel { Orientation = Orientation.Horizontal };
            topRow.Children.Add(Theme.MakeIconButton("Открыть папку… (Ctrl+O)", Icons.Folder, false, true, delegate { ChooseFolder(); }));
            topRow.Children.Add(Sep());
            _slideBtn = Theme.MakeIconButton("Слайд-шоу из изображений (F5)", Icons.Play, false, false, delegate { ToggleSlideshow(); });
            topRow.Children.Add(_slideBtn);
            topRow.Children.Add(Theme.MakeIconButton("Полноэкранный режим (F), выход — Esc", Icons.Fullscreen, true, false, delegate { SetFullscreen(!_fullscreen); }));
            topRow.Children.Add(Theme.MakeIconButton("Свернуть/развернуть список файлов", Icons.Sidebar, true, false, delegate { ToggleList(); }));
            topRow.Children.Add(Sep());
            topRow.Children.Add(Theme.MakeIconButton("Уменьшить масштаб (−)", Icons.Minus, false, false, delegate { ZoomImage(1 / 1.25); }));
            topRow.Children.Add(Theme.MakeTextButton("Сбросить масштаб (0)", "1:1", delegate { ResetTransform(); }));
            topRow.Children.Add(Theme.MakeIconButton("Увеличить масштаб (+)", Icons.Plus, false, false, delegate { ZoomImage(1.25); }));
            topRow.Children.Add(Sep());
            topRow.Children.Add(Theme.MakeIconButton("Повернуть изображение на 90° (R)", Icons.Rotate, true, false, delegate { RotateImage(); }));
            topPill.Child = topRow;
            Grid.SetRow(topPill, 0);
            root.Children.Add(topPill);

            // --- нижняя центральная транспортная «пилюля»: ◀ воспроизв./пауза ▶ + видеоконтролы ---
            var transport = Theme.MakePill();
            transport.HorizontalAlignment = HorizontalAlignment.Center;
            transport.VerticalAlignment = VerticalAlignment.Bottom;
            transport.Margin = new Thickness(0, 0, 0, 12);
            var tRow = new StackPanel { Orientation = Orientation.Horizontal };
            tRow.Children.Add(Theme.MakeIconButton("Предыдущий файл (← / ↑)", Icons.Prev, false, false, delegate { Step(-1); }));
            _playBtn = Theme.MakeIconButton("Воспроизвести / пауза видео (Пробел)", Icons.Play, false, false, delegate { TogglePlay(); });
            tRow.Children.Add(_playBtn);
            tRow.Children.Add(Theme.MakeIconButton("Следующий файл (→ / ↓)", Icons.Next, false, false, delegate { Step(1); }));
            tRow.Children.Add(_videoBar); // seek/время/звук — скрыто для картинок
            transport.Child = tRow;
            Grid.SetRow(transport, 0);
            root.Children.Add(transport);

            // --- статус-полоса (тонкая, тёмная) ---
            var status = new DockPanel { Background = Theme.BgSurfaceBrush };
            _statusText = new TextBlock
            {
                Margin = new Thickness(8, 3, 8, 3),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Theme.TextSecondaryBrush,
                FontSize = Theme.FontSecondary
            };
            var hint = new TextBlock
            {
                Text = "← → — файлы • F5 — слайд-шоу • F — весь экран • колесо — масштаб • R — поворот",
                Foreground = Theme.TextSecondaryBrush,
                Margin = new Thickness(8, 3, 8, 3),
                FontSize = 11
            };
            DockPanel.SetDock(hint, Dock.Right);
            status.Children.Add(hint);
            status.Children.Add(_statusText); // заполняет остаток
            Grid.SetRow(status, 1);
            root.Children.Add(status);

            // оверлей при перетаскивании файлов (акцент 20%, PLAN §2)
            _dropOverlay = new Border
            {
                Background = Theme.AccentSoftBrush,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            _dropOverlay.Child = new TextBlock
            {
                Text = "Отпустите файлы или папку, чтобы открыть",
                Foreground = Brushes.White,
                FontSize = 22,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(_dropOverlay, 0);
            Grid.SetRowSpan(_dropOverlay, 2);
            root.Children.Add(_dropOverlay);

            Content = root;
            SetStatus("Откройте папку с медиафайлами (кнопка в правом верхнем углу или перетащите файлы в окно).");
        }

        // тонкий разделитель внутри «пилюль»
        private static UIElement Sep()
        {
            return new Border { Width = 1, Background = Theme.StrokeBrush, Margin = new Thickness(4, 9, 4, 9) };
        }

        private static DataTemplate CreateItemTemplate()
        {
            var tpl = new DataTemplate();
            var rootSp = new FrameworkElementFactory(typeof(StackPanel));
            rootSp.SetValue(StackPanel.OrientationProperty, Orientation.Vertical);
            var sp = new FrameworkElementFactory(typeof(StackPanel));
            sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

            var img = new FrameworkElementFactory(typeof(Image));
            img.SetValue(Image.WidthProperty, 34.0);
            img.SetValue(Image.HeightProperty, 34.0);
            img.SetValue(Image.StretchProperty, Stretch.Uniform);
            img.SetValue(Image.MarginProperty, new Thickness(0, 2, 10, 2));
            img.SetValue(UIElement.OpacityMaskProperty, Theme.ThumbRoundMask); // скруглённые миниатюры
            img.SetBinding(Image.SourceProperty, new Binding("Thumb"));

            var name = new FrameworkElementFactory(typeof(TextBlock));
            name.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            name.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);

            var size = new FrameworkElementFactory(typeof(TextBlock));
            size.SetBinding(TextBlock.TextProperty, new Binding("SizeText"));
            size.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            size.SetValue(TextBlock.ForegroundProperty, Theme.TextSecondaryBrush);
            size.SetValue(TextBlock.MarginProperty, new Thickness(8, 0, 0, 0));
            size.SetValue(TextBlock.FontSizeProperty, 11.0);

            sp.AppendChild(img);
            sp.AppendChild(name);
            sp.AppendChild(size);
            var line = new FrameworkElementFactory(typeof(Border));
            line.SetValue(Border.HeightProperty, 1.0);
            line.SetValue(Border.BackgroundProperty, Theme.HairlineBrush);
            line.SetValue(Border.MarginProperty, new Thickness(10, 0, 10, 0));
            rootSp.AppendChild(sp);
            rootSp.AppendChild(line);
            tpl.VisualTree = rootSp;
            return tpl;
        }

        // тёмная тема элементов списка (PLAN §3): hover — подложка BgElevated, выбор — акцент 20%;
        // строки скруглённые и с отступами (inset) — собственный шаблон ListBoxItem
        private static Style CreateListItemStyle()
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(Control.TemplateProperty, CreateListItemTemplate()));
            style.Setters.Add(new Setter(Control.ForegroundProperty, Theme.TextPrimaryBrush));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
            style.Setters.Add(new Setter(Control.MarginProperty, new Thickness(4, 1, 4, 1)));
            style.Setters.Add(new Setter(Control.FontSizeProperty, Theme.FontPrimary));
            style.Setters.Add(new Setter(Control.FontFamilyProperty, Theme.UiFont));

            var hov = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hov.Setters.Add(new Setter(Control.BackgroundProperty, Theme.BgElevatedBrush));
            style.Triggers.Add(hov);

            var sel = new Trigger { Property = System.Windows.Controls.Primitives.Selector.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Control.BackgroundProperty, Theme.AccentSoftBrush));
            sel.Setters.Add(new Setter(Control.BorderBrushProperty, Theme.AccentBrush));
            sel.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(3, 0, 0, 0)));
            style.Triggers.Add(sel);
            return style;
        }

        // скругление всего блока списка под текущий размер (маска пересоздаётся на размер)
        private void OnListSizeChanged(object sender, SizeChangedEventArgs e)
        {
            _list.OpacityMask = Theme.BlockMask(e.NewSize.Width, e.NewSize.Height);
        }

        // шаблон строки списка: Border со скруглением 8; фон берёт триггерами у самой строки
        // (Binding с RelativeSource.TemplatedParent — надёжнее TemplateBindingExtension в коде)
        private static ControlTemplate CreateListItemTemplate()
        {
            var tpl = new ControlTemplate(typeof(ListBoxItem));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            bd.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            return tpl;
        }

        private void BuildListContextMenu()
        {
            var menu = new ContextMenu
            {
                Background = Theme.BgSurfaceBrush,
                Foreground = Theme.TextPrimaryBrush,
                BorderBrush = Theme.StrokeBrush,
                FontFamily = Theme.UiFont
            };
            menu.Items.Add(MakeMenuItem("Открыть файл (в сторонней программе)", delegate { OpenSelectedExternally(); }));
            menu.Items.Add(MakeMenuItem("Показать в Проводнике", delegate { RevealSelected(); }));
            menu.Items.Add(MakeMenuItem("Копировать путь", delegate { CopySelectedPath(); }));
            _list.ContextMenu = menu;
        }

        private static MenuItem MakeMenuItem(string header, RoutedEventHandler click)
        {
            var mi = new MenuItem
            {
                Header = header,
                Foreground = Theme.TextPrimaryBrush,
                Background = Brushes.Transparent
            };
            mi.MouseEnter += delegate { mi.Background = Theme.BgElevatedBrush; };
            mi.MouseLeave += delegate { mi.Background = Brushes.Transparent; };
            mi.Click += click;
            return mi;
        }

        // ===== загрузка и навигация =====

        // Публичный вход для single-instance: другой процесс передал путь к файлу —
        // открываем его в уже работающем окне.
        public void OpenPaths(string[] paths)
        {
            if (paths == null || paths.Length == 0) return;
            var p = paths[0];
            try
            {
                if (Directory.Exists(p))
                {
                    LoadFolder(p);
                }
                else if (File.Exists(p))
                {
                    var dir = Path.GetDirectoryName(p);
                    if (!string.IsNullOrEmpty(dir)) LoadFolder(dir);
                    SelectFileByName(Path.GetFileName(p));
                }
            }
            catch (Exception ex)
            {
                SetStatus("Ошибка при открытии: " + ex.Message);
            }
            BringToFront();
        }

        // Разворачивает свёрнутое окно и выводит его на передний план;
        // если окно на другом виртуальном рабочем столе — мигает иконкой в панели задач.
        public void BringToFront()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                if (NativeMethods.IsIconic(hwnd))
                    NativeMethods.ShowWindow(hwnd, 9 /* SW_RESTORE */);
                else
                    NativeMethods.ShowWindow(hwnd, 5 /* SW_SHOW */);
                if (!NativeMethods.SetForegroundWindow(hwnd))
                {
                    // Another virtual desktop: flash the taskbar button instead.
                    var fi = new NativeMethods.FLASHWINFO();
                    fi.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.FLASHWINFO));
                    fi.hwnd = hwnd;
                    fi.dwFlags = 3 /* FLASHW_ALL | FLASHW_TIMERNOFG */;
                    fi.uCount = 3;
                    fi.dwTimeout = 0;
                    NativeMethods.FlashWindowEx(ref fi);
                }
            }
            catch
            {
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_args.Length > 0)
            {
                var p = _args[0];
                if (Directory.Exists(p)) LoadFolder(p);
                else if (File.Exists(p))
                {
                    var dir = Path.GetDirectoryName(p);
                    if (!string.IsNullOrEmpty(dir)) LoadFolder(dir);
                    SelectFileByName(Path.GetFileName(p));
                }
                else
                {
                    SetStatus("Файл или папка не найдены: " + p);
                }
            }
            else if (!string.IsNullOrEmpty(_lastFolder) && Directory.Exists(_lastFolder))
            {
                LoadFolder(_lastFolder);
            }
            else
            {
                var pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (Directory.Exists(pics)) LoadFolder(pics);
            }
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            _dropOverlay.Visibility = Visibility.Collapsed;
            try
            {
                var files = e.Data.GetData(DataFormats.FileDrop, false) as string[];
                if (files == null || files.Length == 0) return;
                foreach (var f in files)
                {
                    if (Directory.Exists(f)) { LoadFolder(f); return; }
                }
                var existing = files.Where(File.Exists).ToList();
                var media = existing.Where(f => MediaTypes.IsMediaFile(f)).ToList();
                if (media.Count == 0)
                {
                    SetStatus("Среди перетащенных файлов нет поддерживаемых медиафайлов.");
                    return;
                }
                if (media.Count == 1)
                {
                    var d = Path.GetDirectoryName(media[0]);
                    if (!string.IsNullOrEmpty(d)) LoadFolder(d);
                    SelectFileByName(Path.GetFileName(media[0]));
                }
                else
                {
                    LoadFileList(media);
                }
            }
            catch (Exception ex)
            {
                SetStatus("Ошибка при открытии: " + ex.Message);
            }
        }

        private void ChooseFolder()
        {
            using (var dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "Выберите папку с медиафайлами";
                if (!string.IsNullOrEmpty(_lastFolder) && Directory.Exists(_lastFolder)) dlg.SelectedPath = _lastFolder;
                if (dlg.ShowDialog() == WinForms.DialogResult.OK) LoadFolder(dlg.SelectedPath);
            }
        }

        private void LoadFolder(string path)
        {
            try
            {
                var all = Directory.EnumerateFiles(path).ToList();
                var media = all.Where(f => MediaTypes.IsMediaFile(f)).ToList();
                media.Sort((a, b) => NativeMethods.StrCmpLogicalW(Path.GetFileName(a), Path.GetFileName(b)));
                LoadFileList(media);
                _lastFolder = path;
                _folderText.Text = path;
                _folderText.ToolTip = path;
            }
            catch (Exception ex)
            {
                SetStatus("Не удалось открыть папку: " + ex.Message);
            }
        }

        // Полностью освобождает видеофайл: Stop() сам по себе не закрывает источник,
        // и файл остаётся заблокированным для удаления/переименования.
        private void ReleaseMedia()
        {
            try { _media.Stop(); } catch { }
            try { _media.Close(); } catch { }
            try { _media.Source = null; } catch { }
        }

        private void LoadFileList(List<string> paths)
        {
            ReleaseMedia();
            _files.Clear();
            foreach (var p in paths) _files.Add(new FileItem(p));
            if (_files.Count > 0)
            {
                SetStatus(string.Format("Файлов: {0}", _files.Count));
                ShowFile(0, false);
                StartThumbnailLoading();
            }
            else
            {
                _current = -1;
                _image.Source = null;
                _media.Source = null;
                SetStatus("В этой папке нет медиафайлов.");
            }
        }

        private void SelectFileByName(string name)
        {
            for (int i = 0; i < _files.Count; i++)
            {
                if (string.Equals(_files[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    ShowFile(i, false);
                    return;
                }
            }
        }

        private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var item = _list.SelectedItem as FileItem;
            if (item == null) return;
            int idx = _files.IndexOf(item);
            if (idx >= 0 && idx != _current) ShowFile(idx, false);
        }

        private void OnListRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var lbi = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (lbi != null) _list.SelectedItem = lbi.Content;
        }

        private static T FindAncestor<T>(DependencyObject start) where T : class
        {
            DependencyObject cur = start;
            while (cur != null)
            {
                if (cur is T) return cur as T;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return null;
        }

        private void Step(int delta)
        {
            if (_files.Count == 0) return;
            int idx = _current + delta;
            if (idx < 0) idx = _files.Count - 1;
            if (idx >= _files.Count) idx = 0;
            ShowFile(idx, false);
        }

        private void ShowFile(int index, bool fromSlideshow)
        {
            if (_files.Count == 0) return;
            if (index < 0) index = 0;
            if (index >= _files.Count) index = _files.Count - 1;

            if (!fromSlideshow && _slideshowTimer.IsEnabled)
            {
                _slideshowTimer.Stop();
                Theme.SetIconButton(_slideBtn, Icons.Play, false);
            }

            _current = index;
            var item = _files[index];

            _list.SelectedIndex = index;
            _list.ScrollIntoView(item);

            Title = item.Name + " — VieNMedia";
            ResetTransform();
            ReleaseMedia();
            _videoPlaying = false;
            Theme.SetIconButton(_playBtn, Icons.Play, false);

            if (item.IsVideo) ShowVideo(item);
            else ShowImage(item);

            UpdateStatus();
        }

        private void ShowImage(FileItem item)
        {
            _videoBar.Visibility = Visibility.Collapsed;
            _videoTimer.Stop();
            _media.Visibility = Visibility.Collapsed;
            _image.Visibility = Visibility.Visible;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.DelayCreation;
                bmp.UriSource = new Uri(item.FilePath, UriKind.Absolute);
                bmp.EndInit();
                _image.Source = bmp;
            }
            catch (Exception ex)
            {
                _image.Source = null;
                SetStatus("Не удалось открыть изображение: " + ex.Message);
            }
        }

        private void ShowVideo(FileItem item)
        {
            _image.Visibility = Visibility.Collapsed;
            _image.Source = null;
            _media.Visibility = Visibility.Visible;
            _videoBar.Visibility = Visibility.Visible;
            _seek.Value = 0;
            _seek.Maximum = 100;
            _seek.IsEnabled = false;
            _timeText.Text = "00:00 / —";
            Theme.SetIconButton(_playBtn, Icons.Pause, false);
            try
            {
                _media.Source = new Uri(item.FilePath, UriKind.Absolute);
                _media.Volume = _muted ? 0 : _volume.Value;
                _media.Play();
                _videoPlaying = true;
                _videoTimer.Start();
            }
            catch (Exception ex)
            {
                SetStatus("Ошибка воспроизведения: " + ex.Message);
            }
        }

        private void TogglePlay()
        {
            if (_media.Visibility != Visibility.Visible) return;
            if (_videoPlaying)
            {
                _media.Pause();
                _videoPlaying = false;
                Theme.SetIconButton(_playBtn, Icons.Play, false);
            }
            else
            {
                _media.Play();
                _videoPlaying = true;
                Theme.SetIconButton(_playBtn, Icons.Pause, false);
            }
        }

        private void ToggleMute()
        {
            _muted = !_muted;
            Theme.SetIconButton(_muteBtn, _muted ? Icons.Mute : Icons.Volume, true);
            if (_media != null) _media.Volume = _muted ? 0 : _volume.Value;
        }

        private void SeekToSlider()
        {
            try
            {
                if (_media.Source != null && _seek.IsEnabled)
                {
                    double sec = _seek.Value;
                    if (sec < 0) sec = 0;
                    _media.Position = TimeSpan.FromSeconds(sec);
                }
            }
            catch { }
        }

        private void UpdateVideoProgress(bool force)
        {
            if (_media.Visibility != Visibility.Visible || _media.Source == null) return;
            try
            {
                TimeSpan dur = TimeSpan.Zero;
                if (_media.NaturalDuration.HasTimeSpan) dur = _media.NaturalDuration.TimeSpan;
                bool valid = dur.TotalSeconds > 0;

                // пользователь тянет ползунок (мышь захвачена внутри слайдера) —
                // не перебиваем его значение позицией из таймера
                bool interacting = _seek.IsMouseCaptureWithin;
                _updatingSeek = true;
                try
                {
                    _seek.IsEnabled = valid;
                    _seek.Maximum = valid ? dur.TotalSeconds : 100;
                    if (force || !interacting)
                    {
                        double pos = _media.Position.TotalSeconds;
                        if (pos < 0) pos = 0;
                        if (pos > _seek.Maximum) pos = _seek.Maximum;
                        _seek.Value = pos;
                    }
                }
                finally
                {
                    _updatingSeek = false;
                }

                _timeText.Text = FormatTime(_media.Position) + " / " + (valid ? FormatTime(dur) : "—");
                Theme.SetIconButton(_playBtn, _videoPlaying ? Icons.Pause : Icons.Play, false);
            }
            catch { }
        }

        private static string FormatTime(TimeSpan t)
        {
            if (t.TotalHours >= 1) return string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds);
            return string.Format("{0:00}:{1:00}", (int)t.TotalMinutes, t.Seconds);
        }

        // ===== миниатюры =====

        private void StartThumbnailLoading()
        {
            int token = ++_thumbToken;
            var items = _files.Where(f => !f.IsVideo).Take(1500).ToList();
            if (items.Count == 0) return;
            Task.Run(delegate
            {
                foreach (var item in items)
                {
                    if (token != _thumbToken) return;
                    try
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.DecodePixelWidth = 96;
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.CreateOptions = BitmapCreateOptions.DelayCreation;
                        bmp.UriSource = new Uri(item.FilePath, UriKind.Absolute);
                        bmp.EndInit();
                        bmp.Freeze();
                        var captured = item;
                        Dispatcher.BeginInvoke(new Action(delegate { if (token == _thumbToken) captured.Thumb = bmp; }));
                    }
                    catch { }
                }
            });
        }

        // ===== масштаб / поворот изображения =====

        private void ResetTransform()
        {
            _imgMatrix = Matrix.Identity;
            _imgTransform.Matrix = _imgMatrix;
        }

        private void ZoomImage(double factor)
        {
            if (_image.Visibility != Visibility.Visible) return;
            ApplyZoom(factor, new Point(_viewerGrid.ActualWidth / 2, _viewerGrid.ActualHeight / 2));
        }

        private void OnViewerWheel(object sender, MouseWheelEventArgs e)
        {
            if (_image.Visibility != Visibility.Visible) return;
            double factor = e.Delta > 0 ? 1.2 : 1 / 1.2;
            ApplyZoom(factor, e.GetPosition(_viewerGrid));
            e.Handled = true;
        }

        // Масштабирует изображение вокруг точки p (координаты контейнера просмотра).
        private void ApplyZoom(double factor, Point p)
        {
            double oldZoom = GetZoom();
            double newZoom = Clamp(oldZoom * factor, 0.02, 40);
            double f = newZoom / oldZoom;
            if (Math.Abs(f - 1.0) < 1e-9) return;
            Matrix A = new Matrix();
            A.Translate(-p.X, -p.Y);
            A.Scale(f, f);
            A.Translate(p.X, p.Y);
            _imgMatrix = _imgMatrix * A;
            _imgTransform.Matrix = _imgMatrix;
        }

        private double GetZoom()
        {
            return Math.Sqrt(Math.Abs(_imgMatrix.M11 * _imgMatrix.M11 + _imgMatrix.M12 * _imgMatrix.M12));
        }

        private void RotateImage()
        {
            if (_image.Visibility != Visibility.Visible) return;
            double cx = _viewerGrid.ActualWidth / 2, cy = _viewerGrid.ActualHeight / 2;
            Matrix A = new Matrix();
            A.Translate(-cx, -cy);
            A.Rotate(90);
            A.Translate(cx, cy);
            _imgMatrix = _imgMatrix * A;
            _imgTransform.Matrix = _imgMatrix;
        }

        private static double Clamp(double v, double min, double max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        // перетаскивание изображения мышью
        private void OnImageMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_image.Visibility != Visibility.Visible) return;
            if (e.ChangedButton == MouseButton.Left)
            {
                _panning = true;
                _panSnapshot = _imgMatrix;
                _panStart = e.GetPosition(_viewerGrid);
                _image.CaptureMouse();
                _image.Cursor = Cursors.Hand;
                e.Handled = true;
            }
            else if (e.ChangedButton == MouseButton.Right)
            {
                ResetTransform();
                e.Handled = true;
            }
        }

        private void OnImageMouseMove(object sender, MouseEventArgs e)
        {
            if (!_panning || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(_viewerGrid);
            double dx = p.X - _panStart.X, dy = p.Y - _panStart.Y;
            Matrix Tr = new Matrix();
            Tr.Translate(dx, dy);
            _imgMatrix = _panSnapshot * Tr;
            _imgTransform.Matrix = _imgMatrix;
        }

        private void OnImageMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_panning) return;
            _panning = false;
            _image.ReleaseMouseCapture();
            _image.Cursor = Cursors.Arrow;
        }

        // Захват мыши может быть потерян без MouseUp (Alt+Tab, смена окна и т.п.) —
        // иначе _panning навсегда остаётся true и курсор «залипает» на Hand.
        private void OnImageLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (!_panning) return;
            _panning = false;
            _image.Cursor = Cursors.Arrow;
        }

        // ===== слайд-шоу =====

        private void ToggleSlideshow()
        {
            if (_slideshowTimer.IsEnabled)
            {
                _slideshowTimer.Stop();
                Theme.SetIconButton(_slideBtn, Icons.Play, false);
                SetStatus("Слайд-шоу остановлено.");
            }
            else
            {
                if (_files.Count == 0) return;
                _slideshowTimer.Interval = TimeSpan.FromSeconds(_slideIntervalSec);
                _slideshowTimer.Start();
                Theme.SetIconButton(_slideBtn, Icons.Stop, false);
                SetStatus("Слайд-шоу: интервал " + _slideIntervalSec + " с.");
            }
        }

        private void SlideshowTick()
        {
            // следующий файл-картинка после текущего (видео пропускаются)
            int idx = _current;
            for (int i = 1; i <= _files.Count; i++)
            {
                int cand = (_current + i) % _files.Count;
                if (!_files[cand].IsVideo) { idx = cand; break; }
            }
            ShowFile(idx, true);
        }

        // ===== полноэкранный режим / видимость списка =====

        // единая видимость списка: скрыт и в полноэкранном режиме, и по кнопке «свернуть список»
        private void ApplyListVisibility()
        {
            bool show = !_listCollapsed && !_fullscreen;
            if (!show && _listCol.Width.IsAbsolute && _listCol.Width.Value > 0)
                _listWidth = _listCol.Width.Value; // запоминаем ширину, заданную сплиттером
            _list.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _splitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _listCol.Width = show ? new GridLength(_listWidth) : new GridLength(0);
        }

        private void ToggleList()
        {
            _listCollapsed = !_listCollapsed;
            ApplyListVisibility();
        }

        private void SetFullscreen(bool fs)
        {
            if (fs == _fullscreen) return;
            _fullscreen = fs;
            if (fs)
            {
                _prevWindowState = WindowState;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
                ApplyListVisibility();
                SetStatus("Полноэкранный режим. Esc — выход, ← → — файлы, Пробел — пауза.");
            }
            else
            {
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
                WindowState = _prevWindowState == WindowState.Maximized
                    ? WindowState.Maximized : WindowState.Normal;
                ApplyListVisibility();
                UpdateStatus();
            }
        }

        // Тёмный заголовок окна (PLAN §5): 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Win10 2004+),
        // на старых сборках attr может отличаться (19); ошибку молча игнорируем.
        private void OnSourceInitialized(object sender, EventArgs e)
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int on = 1;
                int hr = NativeMethods.DwmSetWindowAttribute(hwnd, 20, ref on, 4);
                if (hr != 0) NativeMethods.DwmSetWindowAttribute(hwnd, 19, ref on, 4);
            }
            catch { }
        }

        // ===== клавиатура =====

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Когда фокус на слайдере (перемотка/громкость), стрелки, Home/End и PageUp/PageDown
            // должны управлять слайдером, а не листать файлы.
            if (Keyboard.FocusedElement is Slider)
            {
                switch (e.Key)
                {
                    case Key.Left:
                    case Key.Right:
                    case Key.Up:
                    case Key.Down:
                    case Key.Home:
                    case Key.End:
                    case Key.PageUp:
                    case Key.PageDown:
                        return;
                }
            }

            bool noMods = Keyboard.Modifiers == ModifierKeys.None;
            switch (e.Key)
            {
                case Key.Left:
                case Key.Up:
                    Step(-1); e.Handled = true; break;
                case Key.Right:
                case Key.Down:
                    Step(1); e.Handled = true; break;
                case Key.Home:
                    if (_files.Count > 0) { ShowFile(0, false); e.Handled = true; }
                    break;
                case Key.End:
                    if (_files.Count > 0) { ShowFile(_files.Count - 1, false); e.Handled = true; }
                    break;
                case Key.Space:
                    if (noMods && _media.Visibility == Visibility.Visible) { TogglePlay(); e.Handled = true; }
                    break;
                case Key.F5:
                    if (noMods) { ToggleSlideshow(); e.Handled = true; }
                    break;
                case Key.F:
                    if (noMods) { SetFullscreen(!_fullscreen); e.Handled = true; }
                    break;
                case Key.Escape:
                    if (_fullscreen) { SetFullscreen(false); e.Handled = true; }
                    break;
                case Key.R:
                    if (noMods) { RotateImage(); e.Handled = true; }
                    break;
                case Key.OemPlus:
                case Key.Add:
                    if (noMods) { ZoomImage(1.25); e.Handled = true; }
                    break;
                case Key.OemMinus:
                case Key.Subtract:
                    if (noMods) { ZoomImage(1 / 1.25); e.Handled = true; }
                    break;
                case Key.D0:
                    if (noMods) { ResetTransform(); e.Handled = true; }
                    break;
                case Key.M:
                    if (noMods) { ToggleMute(); e.Handled = true; }
                    break;
                case Key.O:
                    if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    {
                        ChooseFolder(); e.Handled = true;
                    }
                    break;
            }
        }

        // ===== контекстные действия =====

        private FileItem SelectedItem()
        {
            return _list.SelectedItem as FileItem;
        }

        private void OpenSelectedExternally()
        {
            var it = SelectedItem();
            if (it == null) return;
            try { Process.Start(it.FilePath); } catch (Exception ex) { SetStatus("Ошибка: " + ex.Message); }
        }

        private void RevealSelected()
        {
            var it = SelectedItem();
            if (it == null) return;
            try { Process.Start("explorer.exe", "/select,\"" + it.FilePath + "\""); }
            catch { try { Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(it.FilePath) + "\""); } catch { } }
        }

        private void CopySelectedPath()
        {
            var it = SelectedItem();
            if (it == null) return;
            try { Clipboard.SetText(it.FilePath); SetStatus("Путь скопирован в буфер обмена."); }
            catch { }
        }

        // ===== статус и настройки =====

        private void SetStatus(string text)
        {
            _statusText.Text = text;
        }

        private void UpdateStatus()
        {
            if (_current < 0 || _files.Count == 0)
            {
                SetStatus("Откройте папку с медиафайлами (кнопка в правом верхнем углу или перетащите файлы в окно).");
                return;
            }
            var it = _files[_current];
            string extra = "";
            var src = _image.Source as BitmapSource;
            if (!it.IsVideo && src != null)
                extra = " • " + src.PixelWidth + "×" + src.PixelHeight;
            SetStatus(string.Format("{0} / {1} — {2} ({3}){4}", _current + 1, _files.Count, it.Name, it.SizeText, extra));
        }

        private static string SettingsPath
        {
            get
            {
                var dir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(Path.Combine(dir, "VieNMedia"), "settings.txt");
            }
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return;
                foreach (var line in File.ReadAllLines(SettingsPath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    if (key == "LastFolder") _lastFolder = val;
                    else if (key == "WinW") { double d; if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) && d >= 640) _winW = d; }
                    else if (key == "WinH") { double d; if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) && d >= 400) _winH = d; }
                    else if (key == "SlideSec") { int i; if (int.TryParse(val, out i) && i >= 1) _slideIntervalSec = i; }
                }
            }
            catch { }
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            try
            {
                ReleaseMedia();
                _slideshowTimer.Stop();
                _videoTimer.Stop();
                var dir = Path.GetDirectoryName(SettingsPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var lines = new List<string>();
                if (!string.IsNullOrEmpty(_lastFolder)) lines.Add("LastFolder=" + _lastFolder);
                if (WindowState == WindowState.Normal)
                {
                    lines.Add("WinW=" + Width.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    lines.Add("WinH=" + Height.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                lines.Add("SlideSec=" + _slideIntervalSec);
                File.WriteAllLines(SettingsPath, lines.ToArray());
            }
            catch { }
        }
    }
}