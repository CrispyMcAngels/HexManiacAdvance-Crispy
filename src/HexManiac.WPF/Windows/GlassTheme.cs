using HavenSoft.HexManiac.Core.ViewModels;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace HavenSoft.HexManiac.WPF.Windows {
   /// <summary>
   /// The Crispy look: translucent "glass" brushes over a warm backdrop.
   /// Everything is computed from the user's theme, so custom colors (light ones too) keep working.
   /// The solid brushes of the theme are not touched: a lot of drawing code needs them to be solid.
   /// </summary>
   public static class GlassTheme {
      private static Color captionColor, captionText;
      private static bool darkCaption;

      public static void AddBrushes(ResourceDictionary dict, Theme theme) {
         if (!TryColor(theme.Background, out var background) || !TryColor(theme.Primary, out var primary) || !TryColor(theme.Accent, out var accent) || !TryColor(theme.Error, out var ember)) return;
         var dark = Light(background) < Light(primary);
         var white = Colors.White;
         var black = Colors.Black;
         var shine = dark ? 1.0 : 2.6; // light themes need more white to look like glass
         Color W(double alpha) => Alpha(white, Math.Min(alpha * shine, 1));
         Color Edge(double alpha) => dark ? Alpha(white, alpha) : Alpha(black, alpha * .7);

         // what is behind the glass
         dict["Backdrop"] = Backdrop(background, accent, Mix(ember, accent, .55), dark);

         // opaque: panels that have something else moving behind them, such as the map
         dict["GlassPanel"] = Gradient(false, (0, Mix(Mix(background, white, dark ? .07 : .3), accent, .10)), (.35, Mix(background, accent, .03)), (1, Mix(background, black, dark ? .12 : .02)));
         dict["GlassPopup"] = Gradient(true, (0, Alpha(Mix(Mix(background, white, dark ? .11 : .4), accent, .06), .97)), (1, Alpha(Mix(background, accent, .03), .97)));

         // translucent
         dict["GlassBar"] = Gradient(true, (0, W(.13)), (.5, W(.06)), (1, W(.04)));
         dict["Glass"] = Gradient(true, (0, W(.21)), (.45, W(.10)), (1, W(.13)));
         dict["GlassInset"] = dark ? Gradient(true, (0, Alpha(black, .38)), (1, Alpha(black, .22))) : Gradient(true, (0, W(.2)), (1, W(.3)));
         dict["GlassHover"] = Gradient(true, (0, Alpha(accent, .40)), (.5, Alpha(accent, .20)), (1, Alpha(accent, .30)));
         dict["GlassSelected"] = Gradient(true, (0, Alpha(accent, .62)), (.5, Alpha(accent, .34)), (1, Alpha(accent, .44)));
         dict["GlassVeil"] = Gradient(true, (0, Alpha(accent, .26)), (1, Alpha(accent, .10)));

         // the edge catches the light in two opposite corners
         dict["GlassEdge"] = Gradient(false, (0, Edge(.55)), (.3, Edge(.16)), (.7, Edge(.10)), (1, Edge(.34)));
         dict["GlassInsetEdge"] = Gradient(true, (0, Edge(.06)), (1, Edge(.36)));
         dict["GlassHotEdge"] = Gradient(false, (0, Mix(accent, white, .55)), (.5, accent), (1, Mix(accent, white, .25)));

         darkCaption = dark;
         captionColor = Mix(Mix(background, white, dark ? .05 : .2), accent, .14);
         captionText = primary;
      }

      #region Title bar

      private static readonly List<WeakReference<Window>> windows = new();

      /// <summary> Windows 11 (and the dark mode of Windows 10): the title bar follows the theme. Older versions ignore the call. </summary>
      public static void FollowTitleBars() {
         EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, e) => {
            if (sender is not Window window) return;
            windows.Add(new(window));
            PaintTitleBar(window);
         }));
      }

      public static void PaintTitleBars() {
         windows.RemoveAll(reference => !reference.TryGetTarget(out _));
         foreach (var reference in windows) {
            if (reference.TryGetTarget(out var window)) PaintTitleBar(window);
         }
      }

      private static void PaintTitleBar(Window window) {
         try {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int dark = darkCaption ? 1 : 0, caption = ColorRef(captionColor), text = ColorRef(captionText);
            DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));
            DwmSetWindowAttribute(handle, CaptionColor, ref caption, sizeof(int));
            DwmSetWindowAttribute(handle, TextColor, ref text, sizeof(int));
         } catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) {
            // no desktop composition: the title bar keeps the system colors
         }
      }

      private const int UseImmersiveDarkMode = 20, CaptionColor = 35, TextColor = 36;
      [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
      private static int ColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

      #endregion

      /// <summary>
      /// Warm light from the top left, embers in the bottom right.
      /// A single gradient on purpose: it's redrawn every time something moves above it, and layers of radial glows are 10 times slower without a graphics card.
      /// </summary>
      private static Brush Backdrop(Color background, Color accent, Color ember, bool dark) {
         var strength = dark ? 1 : .8;
         var (light, shade) = (Mix(background, Colors.White, dark ? .03 : .2), Mix(background, Colors.Black, dark ? .18 : .04));
         (double, Color) Stop(double offset, Color glow, double part) => (offset, Mix(Mix(light, shade, offset), glow, part * strength));
         return Gradient(false, Stop(0, accent, .40), Stop(.10, accent, .29), Stop(.22, accent, .17), Stop(.36, accent, .07), Stop(.52, accent, .01), Stop(.70, ember, .02), Stop(.84, ember, .08), Stop(1, ember, .22));
      }

      private static Brush Gradient(bool vertical, params (double offset, Color color)[] stops) {
         var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = vertical ? new Point(0, 1) : new Point(1, 1) };
         foreach (var (offset, color) in stops) brush.GradientStops.Add(new GradientStop(color, offset));
         brush.Freeze();
         return brush;
      }

      private static bool TryColor(string text, out Color color) {
         color = default;
         if (!Theme.TryConvertColor(text, out var rgb)) return false;
         color = Color.FromRgb(rgb.r, rgb.g, rgb.b);
         return true;
      }

      private static double Light(Color color) => color.R * .3 + color.G * .59 + color.B * .11;
      private static Color Alpha(Color color, double alpha) => Color.FromArgb((byte)(alpha * 255), color.R, color.G, color.B);
      private static Color Mix(Color a, Color b, double part) {
         byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * part);
         return Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
      }
   }
}
