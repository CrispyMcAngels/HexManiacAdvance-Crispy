using HavenSoft.HexManiac.Core.ViewModels.TilesetStudio;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HavenSoft.HexManiac.WPF.Controls {
   /// <summary>
   /// Crispy Tileset Studio: draws a StudioBitmap (ARGB pixels, nearest-neighbour zoom) with its overlays.
   /// </summary>
   public class StudioCanvas : FrameworkElement {
      public static readonly DependencyProperty BitmapProperty = DependencyProperty.Register(nameof(Bitmap), typeof(StudioBitmap), typeof(StudioCanvas),
         new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
      public StudioBitmap Bitmap { get => (StudioBitmap)GetValue(BitmapProperty); set => SetValue(BitmapProperty, value); }

      private static readonly Brush CheckerBrush = MakeChecker();
      private int[] cachedPixels;
      private int cachedWidth, cachedHeight;
      private WriteableBitmap cachedBitmap;

      public StudioCanvas() {
         RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
         RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
         SnapsToDevicePixels = true;
      }

      private static Brush MakeChecker() {
         var group = new DrawingGroup();
         group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x44)), null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
         group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x32)), null, new GeometryGroup { Children = { new RectangleGeometry(new Rect(0, 0, 8, 8)), new RectangleGeometry(new Rect(8, 8, 8, 8)) } }));
         var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 16, 16), ViewportUnits = BrushMappingMode.Absolute };
         brush.Freeze();
         return brush;
      }

      /// <summary> Mouse position (relative to this control) in bitmap pixels. </summary>
      public Point ToBitmap(Point p) {
         var b = Bitmap;
         var s = b == null ? 1 : Math.Max(1, b.Scale);
         return new Point(p.X / s, p.Y / s);
      }

      protected override Size MeasureOverride(Size availableSize) {
         var b = Bitmap;
         if (b == null) return new Size(0, 0);
         return new Size(b.Width * b.Scale, b.Height * b.Scale);
      }

      private static Brush BrushOf(int argb) {
         var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
         brush.Freeze();
         return brush;
      }

      private WriteableBitmap GetBitmap(StudioBitmap b) {
         if (cachedBitmap != null && ReferenceEquals(cachedPixels, b.Pixels) && cachedWidth == b.Width && cachedHeight == b.Height) return cachedBitmap;
         if (b.Width <= 0 || b.Height <= 0 || b.Pixels == null || b.Pixels.Length < b.Width * b.Height) return null;
         var wb = new WriteableBitmap(b.Width, b.Height, 96, 96, PixelFormats.Bgra32, null);
         wb.WritePixels(new Int32Rect(0, 0, b.Width, b.Height), b.Pixels, b.Width * 4, 0);
         wb.Freeze();
         (cachedBitmap, cachedPixels, cachedWidth, cachedHeight) = (wb, b.Pixels, b.Width, b.Height);
         return wb;
      }

      protected override void OnRender(DrawingContext dc) {
         var b = Bitmap;
         if (b == null) return;
         double s = Math.Max(1, b.Scale), w = b.Width * s, h = b.Height * s;
         var full = new Rect(0, 0, w, h);
         if (b.Background != 0) dc.DrawRectangle(BrushOf(b.Background), null, full);
         else if (b.Checker) dc.DrawRectangle(CheckerBrush, null, full);
         var bmp = GetBitmap(b);
         if (bmp != null) dc.DrawImage(bmp, full);
         if (b.Overlays == null) return;
         var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
         foreach (var o in b.Overlays) {
            var r = new Rect(o.X * s, o.Y * s, Math.Max(0, o.W * s), Math.Max(0, o.H * s));
            switch (o.Kind) {
               case OverlayKind.Fill:
                  dc.DrawRectangle(BrushOf(o.Color), null, r);
                  break;
               case OverlayKind.Stroke:
               case OverlayKind.Dash: {
                  var pen = new Pen(BrushOf(o.Color), o.Thickness);
                  if (o.Kind == OverlayKind.Dash) pen.DashStyle = new DashStyle(new double[] { 4 / Math.Max(1, o.Thickness), 3 / Math.Max(1, o.Thickness) }, 0);
                  pen.Freeze();
                  var t = o.Thickness / 2;
                  if (r.Width > o.Thickness && r.Height > o.Thickness) dc.DrawRectangle(null, pen, new Rect(r.X + t, r.Y + t, r.Width - o.Thickness, r.Height - o.Thickness));
                  break;
               }
               case OverlayKind.TriangleTopLeft:
               case OverlayKind.TriangleBottomRight: {
                  var g = new StreamGeometry();
                  using (var ctx = g.Open()) {
                     if (o.Kind == OverlayKind.TriangleTopLeft) {
                        ctx.BeginFigure(r.TopLeft, true, true);
                        ctx.LineTo(r.TopRight, false, false);
                        ctx.LineTo(r.BottomLeft, false, false);
                     } else {
                        ctx.BeginFigure(r.TopRight, true, true);
                        ctx.LineTo(r.BottomRight, false, false);
                        ctx.LineTo(r.BottomLeft, false, false);
                     }
                  }
                  g.Freeze();
                  dc.DrawGeometry(BrushOf(o.Color), null, g);
                  break;
               }
               case OverlayKind.Text: {
                  if (string.IsNullOrEmpty(o.Text)) break;
                  var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, o.Bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
                  var ft = new FormattedText(o.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, o.FontSize, BrushOf(o.Color), dpi);
                  var x = o.Center ? r.X + (r.Width - ft.Width) / 2 : r.X;
                  var y = r.Y + (r.Height - ft.Height) / 2;
                  if (o.Shadow) {
                     var sh = new FormattedText(o.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, o.FontSize, Brushes.Black, dpi);
                     dc.DrawText(sh, new Point(x + 1, y + 1));
                  }
                  dc.DrawText(ft, new Point(x, y));
                  break;
               }
            }
         }
      }
   }
}
