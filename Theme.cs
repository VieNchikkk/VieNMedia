// Theme.cs — дизайн-токены, векторные иконки и фабрики UI для VieNMedia.
// Синтаксис C# 5 только (PLAN_modern_ui.md §0.1): без $"...", ?., expression-bodied членов.
// весь UI строится кодом; внешних зависимостей нет.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MediaViewer
{
    // ===== дизайн-токены (PLAN §2) =====
    internal static class Theme
    {
        // цвета
        internal static readonly Color CBgWindow      = Color.FromRgb(0x14, 0x15, 0x1A);
        internal static readonly Color CBgSurface     = Color.FromRgb(0x1E, 0x20, 0x28);
        internal static readonly Color CBgElevated    = Color.FromRgb(0x2A, 0x2E, 0x3A);
        internal static readonly Color CStroke        = Color.FromRgb(0x3A, 0x3F, 0x4E);
        internal static readonly Color CTextPrimary   = Color.FromRgb(0xEC, 0xEC, 0xF1);
        internal static readonly Color CTextSecondary = Color.FromRgb(0x9B, 0xA0, 0xAE);
        internal static readonly Color CAccent        = Color.FromRgb(0x8B, 0x5C, 0xF6);
        internal static readonly Color CAccent2       = Color.FromRgb(0xEC, 0x48, 0x99);

        internal static readonly Brush BgWindowBrush      = Freeze(CBgWindow);
        internal static readonly Brush BgSurfaceBrush     = Freeze(CBgSurface);
        internal static readonly Brush BgElevatedBrush    = Freeze(CBgElevated);
        internal static readonly Brush StrokeBrush        = Freeze(CStroke);
        internal static readonly Brush TextPrimaryBrush   = Freeze(CTextPrimary);
        internal static readonly Brush TextSecondaryBrush = Freeze(CTextSecondary);
        internal static readonly Brush AccentBrush        = Freeze(CAccent);
        internal static readonly Brush TransparentBrush   = Brushes.Transparent;

        // подложка «акцент 20%» (выбор в списке, оверлей дропа)
        internal static readonly Brush AccentSoftBrush = Freeze(Color.FromArgb(0x33, CAccent.R, CAccent.G, CAccent.B));

        // маска скругления миниатюр списка (OpacityMask): DrawingBrush со скруглённым прямоугольником,
        // Stretch=Fill растягивает его на размеры элемента => скругление 8px у миниатюр 34px
        internal static readonly Brush ThumbRoundMask = MakeRoundMask();

        // хайрлайн-разделитель строк списка (тонкая, приглушённая)
        internal static readonly Brush HairlineBrush = Freeze(Color.FromArgb(0x55, CStroke.R, CStroke.G, CStroke.B));

        // градиент акцентных кнопок при наведении (Accent -> Accent2)
        internal static readonly Brush AccentGradientBrush = MakeAccentGradient();

        // радиусы (§2): кнопки 10; пилюля = высота/2 (см. PillRadius); карточки/список 12
        internal const double RadiusButton = 10;
        internal const double RadiusCard = 12;

        // отступы кратны 4; шрифт: Segoe UI 14 основной, 12 вторичный
        internal const double FontPrimary = 14;
        internal const double FontSecondary = 12;
        internal static readonly FontFamily UiFont = new FontFamily("Segoe UI");
        internal static readonly FontFamily MonoFont = new FontFamily("Consolas");

        private static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static Brush MakeAccentGradient()
        {
            var g = new LinearGradientBrush(CAccent, CAccent2, 45);
            g.Freeze();
            return g;
        }

        private static Brush MakeRoundMask()
        {
            var geo = RoundedRectGeometry(new Rect(0, 0, 100, 100), 24);
            var drawing = new GeometryDrawing(Brushes.White, null, geo);
            drawing.Freeze();
            var brush = new DrawingBrush(drawing);
            brush.Stretch = Stretch.Fill;
            brush.Freeze();
            return brush;
        }

        // маска для скругления всего блока (список) под текущий размер: геометрия в пикселях элемента,
        // Stretch=None => равномерный радиус углов при любой форме. Кэш на размер (resize дёргает SizeChanged часто).
        private static Brush _blockMask;
        private static double _blockMaskW = -1, _blockMaskH = -1;
        internal static Brush BlockMask(double w, double h)
        {
            if (w <= 0 || h <= 0) return Brushes.Transparent;
            if (w != _blockMaskW || h != _blockMaskH)
            {
                var geo = RoundedRectGeometry(new Rect(0, 0, w, h), RadiusCard);
                var drawing = new GeometryDrawing(Brushes.White, null, geo);
                drawing.Freeze();
                var brush = new DrawingBrush(drawing);
                brush.Stretch = Stretch.None;
                brush.Freeze();
                _blockMask = brush;
                _blockMaskW = w;
                _blockMaskH = h;
            }
            return _blockMask;
        }

        // скруглённый прямоугольник как PathGeometry (4 линии + 4 дуги)
        private static Geometry RoundedRectGeometry(Rect r, double radius)
        {
            var fig = new PathFigure { StartPoint = new Point(r.Left + radius, r.Top), IsClosed = true };
            fig.Segments.Add(new LineSegment(new Point(r.Right - radius, r.Top), true));
            fig.Segments.Add(new ArcSegment(new Point(r.Right, r.Top + radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true));
            fig.Segments.Add(new LineSegment(new Point(r.Right, r.Bottom - radius), true));
            fig.Segments.Add(new ArcSegment(new Point(r.Right - radius, r.Bottom), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true));
            fig.Segments.Add(new LineSegment(new Point(r.Left + radius, r.Bottom), true));
            fig.Segments.Add(new ArcSegment(new Point(r.Left, r.Bottom - radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true));
            fig.Segments.Add(new LineSegment(new Point(r.Left, r.Top + radius), true));
            fig.Segments.Add(new ArcSegment(new Point(r.Left + radius, r.Top), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true));
            var pg = new PathGeometry();
            pg.Figures.Add(fig);
            return pg;
        }

        // ===== пилюля-панель (§3): Border-«таблетка» с полупрозрачным тёмным фоном =====
        internal static Border MakePill()
        {
            var pill = new Border
            {
                CornerRadius = new CornerRadius(999), //clamp'ится в половину высоты => идеальная «пилюля»
                Background = new SolidColorBrush(Color.FromArgb(0xCC, CBgSurface.R, CBgSurface.G, CBgSurface.B)),
                BorderBrush = StrokeBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 5, 6, 5),
                SnapsToDevicePixels = true
            };
            ((SolidColorBrush)pill.Background).Freeze();
            return pill;
        }

        // ===== иконка-кнопка (§4): 36×36, иконка 20×20, hover/press в коде (без триггеров шаблона) =====
        internal static Button MakeIconButton(string tooltip, Geometry icon, bool stroke, bool accentOnHover, RoutedEventHandler click)
        {
            var b = new Button
            {
                ToolTip = DarkTip(tooltip),
                Width = 36,
                Height = 36,
                Cursor = Cursors.Hand,
                Background = TransparentBrush,
                BorderThickness = new Thickness(0),
                Focusable = false,
                FontFamily = UiFont,
                Template = ButtonTemplate()
            };

            var path = new System.Windows.Shapes.Path
            {
                Data = icon,
                Stretch = Stretch.Uniform,
                Width = 20,
                Height = 20
            };
            ApplyIconShape(path, stroke);
            b.Content = path;
            b.Margin = new Thickness(1, 0, 1, 0);

            WireButtonStates(b, accentOnHover ? AccentGradientBrush : (Brush)BgElevatedBrush);
            b.Click += click;
            return b;
        }

        // текстовая кнопка на месте иконки (например «1:1») — тот же размер и состояния
        internal static Button MakeTextButton(string tooltip, string text, RoutedEventHandler click)
        {
            var b = new Button
            {
                ToolTip = DarkTip(tooltip),
                Width = 36,
                Height = 36,
                Cursor = Cursors.Hand,
                Background = TransparentBrush,
                BorderThickness = new Thickness(0),
                Focusable = false,
                FontFamily = UiFont,
                FontSize = FontSecondary,
                Foreground = TextPrimaryBrush,
                Content = text,
                Margin = new Thickness(1, 0, 1, 0),
                Template = ButtonTemplate()
            };
            WireButtonStates(b, BgElevatedBrush);
            b.Click += click;
            return b;
        }

        // шаблон кнопки со скруглением 10 (§2/§7): фон-состояние красится внутренним Border шаблона
        private static ControlTemplate _buttonTemplate;
        private static ControlTemplate ButtonTemplate()
        {
            if (_buttonTemplate != null) return _buttonTemplate;
            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "Bd";
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(RadiusButton));
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            _buttonTemplate = tpl;
            return tpl;
        }

        // состояние кнопки одной логикой с приоритетом: press > hover > покой (§8 плана)
        private static void WireButtonStates(Button b, Brush hover)
        {
            b.ApplyTemplate();
            Border host = b.Template.FindName("Bd", b) as Border ?? new Border(); // фолбэк недостижим, но тип единый
            bool pressed = false;
            b.MouseEnter += delegate { if (!pressed) host.Background = hover; };
            b.MouseLeave += delegate { pressed = false; host.Background = TransparentBrush; };
            b.PreviewMouseDown += delegate { pressed = true; host.Background = AccentBrush; };
            b.PreviewMouseUp += delegate
            {
                pressed = false;
                host.Background = b.IsMouseOver ? hover : TransparentBrush;
            };
        }

        // меняет иконку у уже собранной кнопки (play/pause, mute/volume, slideshow/stop)
        internal static void SetIconButton(Button b, Geometry icon, bool stroke)
        {
            var path = b.Content as System.Windows.Shapes.Path;
            if (path == null) return;
            path.Data = icon;
            ApplyIconShape(path, stroke);
        }

        private static void ApplyIconShape(System.Windows.Shapes.Path path, bool stroke)
        {
            if (stroke)
            {
                path.Fill = null;
                path.Stroke = TextPrimaryBrush;
                path.StrokeThickness = 2;
                path.StrokeLineJoin = PenLineJoin.Round;
                path.StrokeStartLineCap = PenLineCap.Round;
                path.StrokeEndLineCap = PenLineCap.Round;
            }
            else
            {
                path.Fill = TextPrimaryBrush;
                path.Stroke = null;
            }
        }

        // тёмный тултип (§6 шаг 4)
        internal static ToolTip DarkTip(string text)
        {
            return new ToolTip
            {
                Content = text,
                Background = BgElevatedBrush,
                Foreground = TextPrimaryBrush,
                BorderBrush = StrokeBrush,
                BorderThickness = new Thickness(1),
                FontSize = FontSecondary,
                FontFamily = UiFont,
                HasDropShadow = false
            };
        }
    }

    // ===== векторные иконки (§2): Geometry.Parse, поле 24×24. НЕ эмодзи и НЕ шрифты. =====
    internal static class Icons
    {
        internal static readonly Geometry Play   = Geometry.Parse("M8,5 L8,19 L19,12 Z");
        internal static readonly Geometry Pause  = Geometry.Parse("M7,5 h3 v14 h-3 Z M14,5 h3 v14 h-3 Z");
        internal static readonly Geometry Stop   = Geometry.Parse("M6,6 h12 v12 h-12 Z");
        internal static readonly Geometry Prev   = Geometry.Parse("M18,5 L9,12 L18,19 Z M7,5 h2 v14 h-2 Z");
        internal static readonly Geometry Next   = Geometry.Parse("M6,5 L15,12 L6,19 Z M17,5 h2 v14 h-2 Z");
        internal static readonly Geometry Plus   = Geometry.Parse("M11,5 h2 v6 h6 v2 h-6 v6 h-2 v-6 h-6 v-2 h6 Z");
        internal static readonly Geometry Minus  = Geometry.Parse("M5,11 h14 v2 h-14 Z");
        internal static readonly Geometry Folder = Geometry.Parse("M3,6 h6 l2,2 h10 v11 h-18 Z");
        // уголки полноэкранного режима (штрих)
        internal static readonly Geometry Fullscreen = Geometry.Parse("M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15");
        // дуга со стрелкой (штрих)
        internal static readonly Geometry Rotate = Geometry.Parse("M19,12 a7,7 0 1 1 -7,-7 M12,5 l-3,-3 M12,5 l-3,3");
        // громкость: треугольник + дуга (штрих)
        internal static readonly Geometry Volume = Geometry.Parse("M4,9 h4 l5,-4 v14 l-5,-4 h-4 Z M16,9 a5,5 0 0 1 0,6");
        // беззвучно: треугольник + крест (штрих)
        internal static readonly Geometry Mute = Geometry.Parse("M4,9 h4 l5,-4 v14 l-5,-4 h-4 Z M16,9 l5,6 M21,9 l-5,6");
        // боковая панель (штрих): прямоугольник + разделитель
        internal static readonly Geometry Sidebar = Geometry.Parse("M3,5 h18 v14 h-18 Z M9,5 v14");
    }
}