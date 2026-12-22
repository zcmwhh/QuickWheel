using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickWheel.Core;

namespace QuickWheel.UI;

/// <summary>
/// Draws the complete radial launcher in one retained visual: a white iOS-style frosted-glass
/// disc over a blurred desktop snapshot, icon-only selection tiles, a light hub with mouse-icon
/// click hints, and a one-shot spring/lift/glow/ripple animation on the selected icon.
/// Selection geometry is still driven only by WheelMath; this control performs no hit testing.
/// </summary>
internal sealed class WheelControl : FrameworkElement
{
    private static readonly FontFamily UiFont = new("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI");
    private static readonly Typeface RegularTypeface = new(UiFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface SemiBoldTypeface = new(UiFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface BoldTypeface = new(UiFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly CultureInfo TextCulture = CultureInfo.GetCultureInfo("zh-CN");

    private static readonly Color AccentColor = Color.FromRgb(10, 132, 255);
    private static readonly SolidColorBrush TextPrimaryBrush = Frozen(new SolidColorBrush(Color.FromRgb(20, 32, 48)));
    private static readonly SolidColorBrush TextSecondaryBrush = Frozen(new SolidColorBrush(Color.FromRgb(76, 95, 116)));
    private static readonly SolidColorBrush TextTertiaryBrush = Frozen(new SolidColorBrush(Color.FromRgb(103, 121, 143)));
    private static readonly SolidColorBrush WhiteBrush = Frozen(new SolidColorBrush(Color.FromRgb(255, 255, 255)));
    private static readonly SolidColorBrush MouseOutlineBrush = Frozen(new SolidColorBrush(Color.FromRgb(62, 83, 106)));
    private static readonly SolidColorBrush AccentBrush = Frozen(new SolidColorBrush(AccentColor));
    private static readonly ImageBrush GrainBrush = CreateGrainBrush();

    public static readonly DependencyProperty OpenProgressProperty = DependencyProperty.Register(
        nameof(OpenProgress),
        typeof(double),
        typeof(WheelControl),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private IReadOnlyList<WheelItem> _items = Array.Empty<WheelItem>();
    private int _selectedIndex = -1;
    private double _radius = AppConfig.DefaultWheelRadiusDip;
    private double _deadZone = AppConfig.DefaultDeadZoneDip;
    private bool _isPreview;
    private string _pageTitle = string.Empty;
    private int _pageIndex;
    private int _pageCount;
    private string _emptyTitle = "未找到任务栏应用";
    private string _emptyHint = "请固定或打开应用后再试";

    private ImageSource? _backdrop;
    private double _backdropExtentDip;
    private double? _animationProgressOverride;
    private long _selectionAnimationStartTicks = -1;
    private bool _renderingHooked;

    public WheelControl()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Unloaded += (_, _) =>
        {
            _selectionAnimationStartTicks = -1;
            StopRenderingHook();
        };
    }

    public double OpenProgress
    {
        get => (double)GetValue(OpenProgressProperty);
        set => SetValue(OpenProgressProperty, value);
    }

    public IReadOnlyList<WheelItem> Items
    {
        get => _items;
        set
        {
            _items = value ?? Array.Empty<WheelItem>();
            if (_selectedIndex >= _items.Count)
                _selectedIndex = -1;
            if (_selectedIndex < 0)
            {
                _selectionAnimationStartTicks = -1;
                StopRenderingHook();
            }
            InvalidateVisual();
        }
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var clamped = value >= 0 && value < _items.Count ? value : -1;
            if (_selectedIndex == clamped)
                return;
            _selectedIndex = clamped;
            _selectionAnimationStartTicks = -1;
            if (clamped >= 0 && !_isPreview && !_animationProgressOverride.HasValue && SystemParameters.ClientAreaAnimation)
            {
                _selectionAnimationStartTicks = Stopwatch.GetTimestamp();
                StartRenderingHook();
            }
            else
            {
                StopRenderingHook();
            }
            InvalidateVisual();
        }
    }

    public double Radius
    {
        get => _radius;
        set
        {
            var next = Math.Max(80, value);
            if (Math.Abs(_radius - next) < 0.01)
                return;
            _radius = next;
            InvalidateVisual();
        }
    }

    public double DeadZone
    {
        get => _deadZone;
        set
        {
            var next = Math.Max(16, value);
            if (Math.Abs(_deadZone - next) < 0.01)
                return;
            _deadZone = next;
            InvalidateVisual();
        }
    }

    /// <summary>Static settings preview: no animation ticker; selection is drawn at its settled state.</summary>
    public bool IsPreview
    {
        get => _isPreview;
        set
        {
            if (_isPreview == value)
                return;
            _isPreview = value;
            _selectionAnimationStartTicks = -1;
            StopRenderingHook();
            InvalidateVisual();
        }
    }

    public string EmptyTitle
    {
        get => _emptyTitle;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "未找到任务栏应用" : value;
            if (string.Equals(_emptyTitle, next, StringComparison.Ordinal))
                return;
            _emptyTitle = next;
            InvalidateVisual();
        }
    }

    public string EmptyHint
    {
        get => _emptyHint;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "请固定或打开应用后再试" : value;
            if (string.Equals(_emptyHint, next, StringComparison.Ordinal))
                return;
            _emptyHint = next;
            InvalidateVisual();
        }
    }

    /// <summary>Shows which page of the wheel deck is being displayed.</summary>
    public void SetPageInfo(string? title, int pageIndex, int pageCount)
    {
        _pageTitle = title ?? string.Empty;
        _pageIndex = pageCount > 0 ? Math.Clamp(pageIndex, 0, pageCount - 1) : 0;
        _pageCount = Math.Max(0, pageCount);
        InvalidateVisual();
    }

    /// <summary>
    /// Supplies the already-blurred desktop image captured before the overlay appeared. The
    /// image is drawn over <paramref name="extentDip"/> square DIP around the wheel center.
    /// </summary>
    internal void SetBackdrop(ImageSource? image, double extentDip)
    {
        _backdrop = image;
        _backdropExtentDip = Math.Max(0, extentDip);
        InvalidateVisual();
    }

    /// <summary>Offscreen renderer/test hook: freeze the selection animation at a normalized time.</summary>
    internal void SetAnimationPreviewProgress(double? progress)
    {
        _animationProgressOverride = progress.HasValue ? WheelMotion.Clamp01(progress.Value) : null;
        _selectionAnimationStartTicks = -1;
        StopRenderingHook();
        InvalidateVisual();
    }

    internal void CancelSelectionAnimation()
    {
        _selectionAnimationStartTicks = -1;
        StopRenderingHook();
        InvalidateVisual();
    }

    internal bool IsSelectionAnimating => _renderingHooked && _selectionAnimationStartTicks >= 0;

    private void StartRenderingHook()
    {
        if (_renderingHooked)
            return;
        CompositionTarget.Rendering += OnCompositionRendering;
        _renderingHooked = true;
    }

    private void StopRenderingHook()
    {
        if (!_renderingHooked)
            return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _renderingHooked = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_selectionAnimationStartTicks < 0 || !SystemParameters.ClientAreaAnimation)
        {
            _selectionAnimationStartTicks = -1;
            StopRenderingHook();
            InvalidateVisual();
            return;
        }
        var elapsed = (Stopwatch.GetTimestamp() - _selectionAnimationStartTicks) / (double)Stopwatch.Frequency;
        if (elapsed >= WheelMotion.SelectionDurationSeconds)
        {
            _selectionAnimationStartTicks = -1;
            StopRenderingHook();
        }
        InvalidateVisual();
    }

    private double SelectionProgress()
    {
        if (_animationProgressOverride.HasValue)
            return WheelMotion.Clamp01(_animationProgressOverride.Value);
        if (_isPreview || _selectedIndex < 0 || _selectionAnimationStartTicks < 0 || !SystemParameters.ClientAreaAnimation)
            return 1.0;
        var elapsed = (Stopwatch.GetTimestamp() - _selectionAnimationStartTicks) / (double)Stopwatch.Frequency;
        return WheelMotion.Clamp01(elapsed / WheelMotion.SelectionDurationSeconds);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0)
            return;

        var progress = Math.Clamp(OpenProgress, 0, 1);
        var eased = 1.0 - Math.Pow(1.0 - progress, 3.0);
        if (eased <= 0.001)
            return;

        var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);
        var outer = Radius;
        var inner = Math.Clamp(DeadZone, 16, Math.Max(20, outer - 70));
        var pushedTransform = false;
        var pushedOpacity = false;

        if (eased < 0.999)
        {
            dc.PushOpacity(eased);
            pushedOpacity = true;
            var scale = 0.91 + 0.09 * eased;
            dc.PushTransform(new ScaleTransform(scale, scale, center.X, center.Y));
            pushedTransform = true;
        }

        try
        {
            DrawOuterShadow(dc, center, outer);
            DrawGlass(dc, center, outer);
            if (_items.Count == 0)
            {
                DrawGhostRing(dc, center, inner, outer);
                DrawCenterDisc(dc, center, inner);
                DrawPageCaption(dc, center, outer);
                return;
            }

            var selectionProgress = SelectionProgress();
            dc.PushClip(new EllipseGeometry(center, Math.Max(1, outer - 0.6), Math.Max(1, outer - 0.6)));
            DrawSectors(dc, center, inner, outer, selectionProgress);
            DrawItems(dc, center, inner, outer, selectionProgress);
            dc.Pop();

            DrawRim(dc, center, outer);
            DrawCenterDisc(dc, center, inner);
            DrawPageCaption(dc, center, outer);
        }
        finally
        {
            if (pushedTransform)
                dc.Pop();
            if (pushedOpacity)
                dc.Pop();
        }
    }

    private static void DrawOuterShadow(DrawingContext dc, Point center, double outer)
    {
        var shadow = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 16, 42, 74), 0.70),
                new GradientStop(Color.FromArgb(58, 16, 42, 74), 0.81),
                new GradientStop(Color.FromArgb(26, 10, 132, 255), 0.92),
                new GradientStop(Color.FromArgb(0, 10, 132, 255), 1.0),
            },
        };
        shadow.Freeze();
        var radius = outer + 28;
        dc.DrawEllipse(shadow, null, center, radius, radius);
    }

    private void DrawGlass(DrawingContext dc, Point center, double outer)
    {
        dc.PushClip(new EllipseGeometry(center, Math.Max(1, outer - 0.7), Math.Max(1, outer - 0.7)));
        if (_backdrop is not null && _backdropExtentDip > 0)
        {
            var extent = Math.Max(outer + 1, _backdropExtentDip);
            dc.DrawImage(_backdrop, new Rect(center.X - extent, center.Y - extent, extent * 2, extent * 2));
        }
        else
        {
            DrawFallbackBackdrop(dc, center, outer);
        }

        var milk = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(104, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(68, 255, 255, 255), 0.55),
                new GradientStop(Color.FromArgb(84, 247, 251, 255), 1.0),
            },
        };
        milk.Freeze();
        dc.DrawEllipse(milk, null, center, outer - 1, outer - 1);

        // Soft specular sheen at the upper-left, like light catching an iOS glass surface.
        var sheen = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = new Point(center.X - outer * 0.36, center.Y - outer * 0.42),
            GradientOrigin = new Point(center.X - outer * 0.36, center.Y - outer * 0.42),
            RadiusX = outer * 1.02,
            RadiusY = outer * 1.02,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(118, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(28, 255, 255, 255), 0.46),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0),
            },
        };
        sheen.Freeze();
        dc.DrawEllipse(sheen, null, center, outer - 1, outer - 1);

        // Very fine grain keeps large flat glass areas from looking plastic.
        dc.PushOpacity(0.035);
        dc.DrawRectangle(GrainBrush, null, new Rect(center.X - outer, center.Y - outer, outer * 2, outer * 2));
        dc.Pop();
        dc.Pop();
    }

    private static void DrawFallbackBackdrop(DrawingContext dc, Point center, double outer)
    {
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(244, 249, 255)), null, center, outer - 1, outer - 1);
        DrawSoftBlob(dc, new Point(center.X - outer * 0.34, center.Y - outer * 0.34), outer * 0.94, Color.FromArgb(155, 120, 190, 255));
        DrawSoftBlob(dc, new Point(center.X + outer * 0.32, center.Y - outer * 0.18), outer * 0.82, Color.FromArgb(120, 190, 170, 255));
        DrawSoftBlob(dc, new Point(center.X + outer * 0.25, center.Y + outer * 0.55), outer * 0.90, Color.FromArgb(116, 255, 168, 215));
        DrawSoftBlob(dc, new Point(center.X - outer * 0.52, center.Y + outer * 0.40), outer * 0.76, Color.FromArgb(102, 140, 223, 255));
    }

    private static void DrawSoftBlob(DrawingContext dc, Point center, double radius, Color color)
    {
        var brush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(color, 0.0),
                new GradientStop(Color.FromArgb((byte)(color.A * 0.62), color.R, color.G, color.B), 0.52),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0),
            },
        };
        brush.Freeze();
        dc.DrawEllipse(brush, null, center, radius, radius);
    }

    private void DrawSectors(DrawingContext dc, Point center, double inner, double outer, double selectionProgress)
    {
        var count = _items.Count;
        if (count <= 0)
            return;
        var selectionBlend = 0.62 + 0.38 * WheelMotion.EaseOutCubic(selectionProgress);
        var hasSelected = _selectedIndex >= 0 && _selectedIndex < count;

        if (count == 1)
        {
            if (_selectedIndex == 0)
            {
                dc.DrawEllipse(BuildSelectedFill(center, inner, outer, selectionBlend), null, center, outer - 0.8, outer - 0.8);
                dc.DrawEllipse(null, MakePen(Color.FromArgb(92, 10, 132, 255), 7), center, outer - 2.4, outer - 2.4);
                dc.DrawEllipse(null, MakePen(Color.FromArgb(232, 255, 255, 255), 2.0), center, outer - 1.0, outer - 1.0);
            }
            return;
        }

        var geometries = new StreamGeometry[count];
        for (var i = 0; i < count; i++)
        {
            var sector = WheelMath.GetSector(i, count);
            var geometry = BuildSectorGeometry(center, inner, outer, sector.StartDegrees, sector.SweepDegrees);
            geometries[i] = geometry;
            if (i == _selectedIndex)
                dc.DrawGeometry(BuildSelectedFill(center, inner, outer, selectionBlend), null, geometry);
            else
                dc.DrawGeometry(new SolidColorBrush(i % 2 == 0 ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(10, 255, 255, 255)), null, geometry);
        }

        // Light dividers with a barely-there cool under-stroke for definition on white glass.
        var underPen = MakePen(Color.FromArgb(24, 24, 62, 104), 2.2);
        var lightPen = MakePen(Color.FromArgb(162, 255, 255, 255), 1.15);
        foreach (var boundary in WheelMath.GetSeparatorAngles(count))
        {
            var p1 = Polar(center, inner + 0.5, boundary);
            var p2 = Polar(center, outer - 0.6, boundary);
            dc.DrawLine(underPen, p1, p2);
            dc.DrawLine(lightPen, p1, p2);
        }

        if (hasSelected)
        {
            var geometry = geometries[_selectedIndex];
            dc.DrawGeometry(null, MakePen(Color.FromArgb(105, 10, 132, 255), 8), geometry);
            dc.DrawGeometry(null, MakePen(Color.FromArgb(232, 255, 255, 255), 2.0), geometry);
        }
    }

    private static Brush BuildSelectedFill(Point center, double inner, double outer, double opacityBlend)
    {
        var start = Math.Max(0, inner / outer - 0.05);
        var mid = Math.Min(0.94, (inner / outer + 1.0) * 0.5);
        byte Alpha(double baseAlpha) => (byte)Math.Clamp(baseAlpha * opacityBlend, 0, 255);
        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = center,
            GradientOrigin = center,
            RadiusX = outer,
            RadiusY = outer,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(Alpha(128), 146, 221, 255), start),
                new GradientStop(Color.FromArgb(Alpha(202), 34, 157, 255), mid),
                new GradientStop(Color.FromArgb(Alpha(228), 10, 132, 255), 1.0),
            },
        };
        brush.Freeze();
        return brush;
    }

    private void DrawItems(DrawingContext dc, Point center, double inner, double outer, double selectionProgress)
    {
        var count = _items.Count;
        if (count <= 0)
            return;
        var thickness = outer - inner;
        var iconRadius = inner + thickness * 0.53;
        var chordAtIcon = count == 1 ? iconRadius * 2 : 2 * iconRadius * Math.Sin(Math.PI / count);
        var tileSize = Math.Clamp(chordAtIcon * 0.60, 20.0, 76.0);
        var imageInset = tileSize * 0.14;
        var tileRadius = tileSize * 0.295;

        // Unselected first, selected last so its glow and bounce are never covered by a neighbour.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < count; i++)
            {
                var isSelected = i == _selectedIndex;
                if ((pass == 0) == isSelected)
                    continue;
                var item = _items[i];
                var sector = WheelMath.GetSector(i, count);
                var direction = new Vector(
                    Math.Cos(sector.CenterDegrees * Math.PI / 180.0),
                    Math.Sin(sector.CenterDegrees * Math.PI / 180.0));
                var baseCenter = center + direction * iconRadius;

                if (!isSelected)
                {
                    var rect = new Rect(baseCenter.X - tileSize / 2.0, baseCenter.Y - tileSize / 2.0, tileSize, tileSize);
                    DrawIconTile(dc, rect, tileRadius, imageInset, item.Icon, selected: false);
                    continue;
                }

                var lift = WheelMotion.IconLift(selectionProgress);
                var scale = WheelMotion.IconScale(selectionProgress);
                var target = new Point(baseCenter.X, baseCenter.Y - lift);

                if (selectionProgress < 0.999)
                {
                    var ripplePen = MakePen(
                        Color.FromArgb((byte)Math.Clamp(WheelMotion.RippleAlpha(selectionProgress) * 255, 0, 255), 10, 132, 255),
                        1.4);
                    var rippleRadius = WheelMotion.RippleRadius(selectionProgress, tileSize * 0.58);
                    dc.DrawEllipse(null, ripplePen, target, rippleRadius, rippleRadius);
                }

                var glowAlpha = WheelMotion.GlowAlpha(selectionProgress);
                if (glowAlpha > 0.001)
                {
                    var glowBrush = new RadialGradientBrush
                    {
                        GradientStops =
                        {
                            new GradientStop(Color.FromArgb((byte)Math.Clamp(glowAlpha * 175, 0, 255), 10, 132, 255), 0.12),
                            new GradientStop(Color.FromArgb((byte)Math.Clamp(glowAlpha * 76, 0, 255), 10, 132, 255), 0.58),
                            new GradientStop(Color.FromArgb(0, 10, 132, 255), 1.0),
                        },
                    };
                    glowBrush.Freeze();
                    var glowRadius = tileSize * 1.10;
                    dc.DrawEllipse(glowBrush, null, target, glowRadius, glowRadius);
                }

                dc.PushTransform(new ScaleTransform(scale, scale, target.X, target.Y));
                var selectedRect = new Rect(target.X - tileSize / 2.0, target.Y - tileSize / 2.0, tileSize, tileSize);
                DrawIconTile(dc, selectedRect, tileRadius, imageInset, item.Icon, selected: true);
                dc.Pop();
            }
        }
    }

    private static void DrawIconTile(DrawingContext dc, Rect rect, double radius, double imageInset, ImageSource icon, bool selected)
    {
        if (selected)
        {
            var plate = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(250, 255, 255, 255), 0.0),
                    new GradientStop(Color.FromArgb(232, 238, 247, 255), 1.0),
                },
            };
            plate.Freeze();
            dc.DrawRoundedRectangle(plate, MakePen(Color.FromArgb(232, 10, 132, 255), 1.5), rect, radius, radius);
        }
        else
        {
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb(192, 255, 255, 255)),
                MakePen(Color.FromArgb(182, 208, 225, 244), 1.0),
                rect, radius, radius);
        }

        dc.DrawImage(icon, new Rect(
            rect.X + imageInset,
            rect.Y + imageInset,
            Math.Max(0, rect.Width - imageInset * 2),
            Math.Max(0, rect.Height - imageInset * 2)));
    }

    private static void DrawRim(DrawingContext dc, Point center, double outer)
    {
        dc.DrawEllipse(null, MakePen(Color.FromArgb(235, 255, 255, 255), 1.8), center, outer - 0.9, outer - 0.9);
        dc.DrawEllipse(null, MakePen(Color.FromArgb(42, 20, 60, 100), 1.0), center, outer + 0.15, outer + 0.15);
    }

    private static void DrawGhostRing(DrawingContext dc, Point center, double inner, double outer)
    {
        var dashed = new Pen(new SolidColorBrush(Color.FromArgb(80, 10, 132, 255)), 1.4)
        {
            DashStyle = new DashStyle([3.2, 4.2], 0),
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        dashed.Freeze();
        dc.DrawEllipse(null, dashed, center, (inner + outer) / 2.0, (inner + outer) / 2.0);
    }

    private void DrawCenterDisc(DrawingContext dc, Point center, double inner)
    {
        // Keep the visual hub wide enough for the state text and mouse-icon hints even at the
        // smallest dead zone. Icons are much farther out, so this only covers empty sector space.
        var radius = Math.Max(58.0, inner - 5.0);
        var selectedItem = _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

        var shadow = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(88, 16, 42, 74), 0.70),
                new GradientStop(Color.FromArgb(35, 16, 42, 74), 0.90),
                new GradientStop(Color.FromArgb(0, 16, 42, 74), 1.0),
            },
        };
        shadow.Freeze();
        dc.DrawEllipse(shadow, null, center, radius + 8, radius + 8);

        if (selectedItem is not null)
        {
            var glow = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(72, 10, 132, 255), 0.70),
                    new GradientStop(Color.FromArgb(0, 10, 132, 255), 1.0),
                },
            };
            glow.Freeze();
            dc.DrawEllipse(glow, null, center, radius + 5, radius + 5);
        }

        var disc = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(246, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(234, 253, 254, 255), 0.62),
                new GradientStop(Color.FromArgb(216, 243, 249, 255), 1.0),
            },
        };
        disc.Freeze();
        var border = selectedItem is not null
            ? MakePen(Color.FromArgb(236, 10, 132, 255), 1.85)
            : MakePen(Color.FromArgb(240, 255, 255, 255), 1.5);
        dc.DrawEllipse(disc, border, center, radius, radius);
        dc.DrawEllipse(null, MakePen(Color.FromArgb(105, 255, 255, 255), 1.0), center, radius - 3.2, radius - 3.2);

        var maxWidth = Math.Max(24, radius * 1.70);
        var selectedNameSize = Math.Clamp(radius * 0.225, 10.5, 15.5);
        var stateSize = Math.Clamp(radius * 0.185, 9.2, 13.5);
        var subSize = Math.Clamp(radius * 0.135, 8.0, 10.0);
        var hintFont = Math.Clamp(radius * 0.175, 9.2, 11.8);
        FormattedText heading;
        if (selectedItem is not null)
        {
            heading = FitText(selectedItem.DisplayName, selectedNameSize, 9.0, BoldTypeface, TextPrimaryBrush, maxWidth);
        }
        else if (_items.Count == 0)
        {
            heading = FitText(_isPreview ? "等待任务栏应用" : _emptyTitle, stateSize, 8.5, SemiBoldTypeface, TextPrimaryBrush, maxWidth);
        }
        else
        {
            heading = FitText("滑动选择", stateSize, 8.5, SemiBoldTypeface, TextSecondaryBrush, maxWidth);
        }
        FormattedText? sub = null;
        if (selectedItem is null)
        {
            if (_items.Count == 0)
            {
                sub = FitText(_isPreview ? "固定或打开应用后将自动出现" : _emptyHint, subSize, 7.3, RegularTypeface, TextSecondaryBrush, maxWidth);
            }
        }

        var subGap = Math.Clamp(radius * 0.035, 1.5, 3.0);
        var headingGap = Math.Clamp(radius * 0.08, 3.0, 5.2);
        var rowHeight = hintFont * 1.5;
        var total = heading.Height + (sub is not null ? subGap + sub.Height : 0) + headingGap + rowHeight;
        var top = center.Y - total / 2.0;
        dc.DrawText(heading, new Point(center.X - maxWidth / 2.0, top));
        top += heading.Height;
        if (sub is not null)
        {
            top += subGap;
            dc.DrawText(sub, new Point(center.X - maxWidth / 2.0, top));
            top += sub.Height;
        }
        top += headingGap;
        DrawMouseHintRow(dc, center.X, top, radius, maxWidth);
    }

    private FormattedText FitText(string text, double preferredSize, double minimumSize, Typeface typeface, Brush brush, double maxWidth)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var size = preferredSize;
        while (size > minimumSize + 0.01)
        {
            var probe = CreateUnboundedText(text, size, typeface, brush, pixelsPerDip);
            if (probe.WidthIncludingTrailingWhitespace <= maxWidth)
                return CreateText(text, size, typeface, brush, maxWidth, pixelsPerDip);
            size = Math.Max(minimumSize, size - 0.35);
        }
        return CreateText(text, minimumSize, typeface, brush, maxWidth, pixelsPerDip);
    }

    private void DrawMouseHintRow(DrawingContext dc, double centerX, double top, double radius, double maxWidth)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var size = Math.Clamp(radius * 0.175, 9.2, 11.8);
        while (true)
        {
            var leftText = CreateUnboundedText("切换", size, SemiBoldTypeface, TextSecondaryBrush, pixelsPerDip);
            var rightText = CreateUnboundedText("关闭", size, SemiBoldTypeface, TextSecondaryBrush, pixelsPerDip);
            var mouseWidth = size * 1.04;
            var mouseHeight = size * 1.44;
            var innerGap = Math.Max(2.2, size * 0.28);
            var groupGap = Math.Max(8.0, size * 1.15);
            var rowWidth = (mouseWidth + innerGap + leftText.WidthIncludingTrailingWhitespace) * 2 + groupGap;
            if (rowWidth <= maxWidth || size <= 7.3)
            {
                var rowHeight = Math.Max(mouseHeight, leftText.Height);
                var x = centerX - rowWidth / 2.0;
                var mouseY = top + (rowHeight - mouseHeight) / 2.0;
                DrawMouseIcon(dc, x, mouseY, mouseWidth, mouseHeight, leftClick: true);
                x += mouseWidth + innerGap;
                dc.DrawText(leftText, new Point(x, top + (rowHeight - leftText.Height) / 2.0));
                x += leftText.WidthIncludingTrailingWhitespace + groupGap;
                DrawMouseIcon(dc, x, mouseY, mouseWidth, mouseHeight, leftClick: false);
                x += mouseWidth + innerGap;
                dc.DrawText(rightText, new Point(x, top + (rowHeight - rightText.Height) / 2.0));
                return;
            }
            size = Math.Max(7.3, size - 0.35);
        }
    }

    private static void DrawMouseIcon(DrawingContext dc, double x, double y, double width, double height, bool leftClick)
    {
        var body = new RectangleGeometry(new Rect(x, y, width, height), width * 0.5, width * 0.5);
        var outlinePen = MakePen(Color.FromRgb(62, 83, 106), Math.Max(0.9, width * 0.085));
        dc.DrawRoundedRectangle(
            new SolidColorBrush(Color.FromArgb(236, 255, 255, 255)),
            outlinePen,
            new Rect(x, y, width, height), width * 0.5, width * 0.5);

        dc.PushClip(body);
        var pad = width * 0.16;
        var buttonWidth = width * 0.5 - pad * 1.5;
        var buttonHeight = height * 0.33;
        var buttonX = leftClick ? x + pad : x + width / 2.0 + pad * 0.5;
        var buttonY = y + pad;
        dc.DrawRoundedRectangle(AccentBrush, null, new Rect(buttonX, buttonY, buttonWidth, buttonHeight), buttonWidth * 0.45, buttonWidth * 0.45);
        dc.Pop();

        var splitPen = MakePen(Color.FromRgb(62, 83, 106), Math.Max(0.8, width * 0.07));
        dc.DrawLine(splitPen, new Point(x + width / 2.0, y + height * 0.09), new Point(x + width / 2.0, y + height * 0.43));
        dc.DrawLine(splitPen, new Point(x + width * 0.14, y + height * 0.43), new Point(x + width * 0.86, y + height * 0.43));
    }

    private void DrawPageCaption(DrawingContext dc, Point center, double outer)
    {
        if (string.IsNullOrWhiteSpace(_pageTitle) || _pageCount <= 0)
            return;
        var text = _pageCount > 1
            ? $"{_pageTitle}  ·  {_pageIndex + 1} / {_pageCount}"
            : _pageTitle;
        var fontSize = Math.Clamp(outer * 0.054, 10.5, 15.5);
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var maxAvailable = Math.Max(80.0, Math.Min(Math.Max(80.0, ActualWidth - 16.0), outer * 2.4));
        var padX = Math.Clamp(fontSize * 1.05, 12.0, 20.0);
        var padY = Math.Clamp(fontSize * 0.44, 5.0, 8.0);
        var size = fontSize;
        var probe = CreateUnboundedText(text, size, SemiBoldTypeface, TextPrimaryBrush, pixelsPerDip);
        while (probe.WidthIncludingTrailingWhitespace + padX * 2 > maxAvailable && size > 9.0)
        {
            size = Math.Max(9.0, size - 0.35);
            probe = CreateUnboundedText(text, size, SemiBoldTypeface, TextPrimaryBrush, pixelsPerDip);
        }
        var pillWidth = Math.Min(maxAvailable, probe.WidthIncludingTrailingWhitespace + padX * 2);
        var pillHeight = probe.Height + padY * 2;
        var top = Math.Max(2.0, center.Y - outer - 18.0 - pillHeight);
        var rect = new Rect(center.X - pillWidth / 2.0, top, pillWidth, pillHeight);
        dc.DrawRoundedRectangle(
            new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)),
            MakePen(Color.FromArgb(236, 255, 255, 255), 1.2),
            rect, pillHeight / 2.0, pillHeight / 2.0);
        if (probe.WidthIncludingTrailingWhitespace + padX * 2 > maxAvailable + 0.5)
        {
            probe.MaxTextWidth = Math.Max(20.0, maxAvailable - padX * 2);
            probe.MaxLineCount = 1;
            probe.TextAlignment = TextAlignment.Center;
            probe.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(probe, new Point(center.X - (maxAvailable - padX * 2) / 2.0, top + padY));
        }
        else
        {
            dc.DrawText(probe, new Point(center.X - probe.WidthIncludingTrailingWhitespace / 2.0, top + padY));
        }
    }

    private static FormattedText CreateText(string text, double size, Typeface typeface, Brush brush, double maxWidth, double pixelsPerDip)
    {
        return new FormattedText(
            text,
            TextCulture,
            FlowDirection.LeftToRight,
            typeface,
            size,
            brush,
            pixelsPerDip)
        {
            MaxTextWidth = maxWidth,
            MaxLineCount = 1,
            TextAlignment = TextAlignment.Center,
            Trimming = TextTrimming.CharacterEllipsis,
        };
    }

    private static FormattedText CreateUnboundedText(string text, double size, Typeface typeface, Brush brush, double pixelsPerDip)
    {
        return new FormattedText(
            text,
            TextCulture,
            FlowDirection.LeftToRight,
            typeface,
            size,
            brush,
            pixelsPerDip)
        {
            MaxLineCount = 1,
            TextAlignment = TextAlignment.Left,
            Trimming = TextTrimming.None,
        };
    }

    private static StreamGeometry BuildSectorGeometry(Point center, double inner, double outer, double startDegrees, double sweepDegrees)
    {
        var startInner = Polar(center, inner, startDegrees);
        var startOuter = Polar(center, outer, startDegrees);
        var endOuter = Polar(center, outer, startDegrees + sweepDegrees);
        var endInner = Polar(center, inner, startDegrees + sweepDegrees);
        var isLargeArc = sweepDegrees > 180.001;

        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var context = geometry.Open())
        {
            context.BeginFigure(startInner, isFilled: true, isClosed: true);
            context.LineTo(startOuter, isStroked: true, isSmoothJoin: false);
            context.ArcTo(endOuter, new Size(outer, outer), 0, isLargeArc, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            context.LineTo(endInner, isStroked: true, isSmoothJoin: false);
            context.ArcTo(startInner, new Size(inner, inner), 0, isLargeArc, SweepDirection.Counterclockwise, isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        return geometry;
    }

    private static Point Polar(Point center, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180.0;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }

    private static Pen MakePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness)
        {
            StartLineCap = PenLineCap.Flat,
            EndLineCap = PenLineCap.Flat,
            DashCap = PenLineCap.Flat,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }

    private static SolidColorBrush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static ImageBrush CreateGrainBrush()
    {
        const int side = 64;
        var random = new Random(0x51A7);
        var stride = side * 4;
        var bytes = new byte[stride * side];
        for (var i = 0; i < side * side; i++)
        {
            var value = (byte)(120 + random.Next(120));
            bytes[i * 4] = value;
            bytes[i * 4 + 1] = value;
            bytes[i * 4 + 2] = value;
            bytes[i * 4 + 3] = 255;
        }
        var bitmap = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgr32, null, bytes, stride);
        bitmap.Freeze();
        var brush = new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, side, side),
            Stretch = Stretch.None,
        };
        brush.Freeze();
        return brush;
    }
}
