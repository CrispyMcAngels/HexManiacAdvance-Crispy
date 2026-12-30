using HavenSoft.HexManiac.Core.ViewModels.TilesetStudio;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HavenSoft.HexManiac.WPF.Controls {
   /// <summary> Crispy Tileset Studio tab. </summary>
   public partial class TilesetStudioView : UserControl {
      private TilesetStudioViewModel ViewModel => DataContext as TilesetStudioViewModel;

      public TilesetStudioView() {
         InitializeComponent();
      }

      #region Loading images

      private static readonly string[] Extensions = { ".png", ".bmp", ".gif" };

      private void AddImagesClick(object sender, RoutedEventArgs e) {
         var dialog = new OpenFileDialog {
            Title = "Crispy Tileset Studio: scegli le immagini",
            Filter = "Immagini PNG|*.png|Tutte le immagini|*.png;*.bmp;*.gif",
            Multiselect = true,
         };
         if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
         LoadFiles(dialog.FileNames);
      }

      private void OnDragOver(object sender, DragEventArgs e) {
         e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
         e.Handled = true;
      }

      private void OnDrop(object sender, DragEventArgs e) {
         if (e.Data.GetData(DataFormats.FileDrop) is string[] files) LoadFiles(files);
         e.Handled = true;
      }

      private void LoadFiles(IEnumerable<string> files) {
         var vm = ViewModel;
         if (vm == null) return;
         var errors = new List<string>();
         int added = 0;
         foreach (var file in files) {
            if (!Extensions.Contains(Path.GetExtension(file).ToLowerInvariant())) { errors.Add(Path.GetFileName(file) + " (non è un'immagine)"); continue; }
            try {
               var (w, h, rgba) = Decode(file);
               vm.AddImage(Path.GetFileNameWithoutExtension(file), w, h, rgba);
               added++;
            } catch (Exception ex) {
               errors.Add(Path.GetFileName(file) + " (" + ex.Message + ")");
            }
         }
         if (added > 0) vm.ImagesAdded();
         if (errors.Count > 0) MessageBox.Show(Window.GetWindow(this), "Non ho potuto caricare:\n" + string.Join("\n", errors), "Crispy Tileset Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
      }

      /// <summary> Pixels exactly as stored in the file (no colour profile), as RGBA bytes. </summary>
      public static (int width, int height, byte[] rgba) Decode(string path) {
         using var stream = File.OpenRead(path);
         var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
         BitmapSource source = decoder.Frames[0];
         if (source.Format != PixelFormats.Bgra32) source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
         int w = source.PixelWidth, h = source.PixelHeight;
         var data = new byte[w * h * 4];
         source.CopyPixels(data, w * 4, 0);
         for (int i = 0; i < data.Length; i += 4) (data[i], data[i + 2]) = (data[i + 2], data[i]);
         return (w, h, data);
      }

      #endregion

      #region Tooltip

      private void ShowTip(string text, MouseEventArgs e) {
         if (string.IsNullOrEmpty(text)) { TipPopup.IsOpen = false; return; }
         TipText.Text = text;
         var p = e.GetPosition(this);
         TipPopup.HorizontalOffset = Math.Min(Math.Max(0, ActualWidth - 330), p.X + 16);
         TipPopup.VerticalOffset = p.Y + 18;
         TipPopup.IsOpen = true;
      }

      private void HideTip() => TipPopup.IsOpen = false;

      #endregion

      #region Viewer

      private void ViewerSizeChanged(object sender, SizeChangedEventArgs e) => ViewModel?.SetViewerSize(ViewerScroll.ActualWidth, ViewerScroll.ActualHeight);

      private void ViewerMouseMove(object sender, MouseEventArgs e) {
         var vm = ViewModel; if (vm == null) return;
         var p = ViewerCanvas.ToBitmap(e.GetPosition(ViewerCanvas));
         vm.ViewerMouseMove(p.X, p.Y);
         ShowTip(vm.ViewerTip, e);
      }

      private void ViewerMouseDown(object sender, MouseButtonEventArgs e) {
         var vm = ViewModel; if (vm == null) return;
         var p = ViewerCanvas.ToBitmap(e.GetPosition(ViewerCanvas));
         var wasPainting = vm.IsPainting && !vm.IsPicking;
         vm.ViewerMouseDown(p.X, p.Y);
         if (wasPainting) ViewerCanvas.CaptureMouse();
         e.Handled = true;
      }

      private void ViewerMouseUp(object sender, MouseButtonEventArgs e) {
         if (ViewerCanvas.IsMouseCaptured) ViewerCanvas.ReleaseMouseCapture();
         ViewModel?.ViewerMouseUp();
      }

      private void ViewerLostCapture(object sender, MouseEventArgs e) => ViewModel?.ViewerMouseUp();

      private void ViewerRightDown(object sender, MouseButtonEventArgs e) {
         var vm = ViewModel; if (vm == null) return;
         var p = ViewerCanvas.ToBitmap(e.GetPosition(ViewerCanvas));
         vm.ViewerRightDown(p.X, p.Y);
         e.Handled = true;
      }

      private void SaveImageClick(object sender, RoutedEventArgs e) {
         var img = ViewModel?.EditImageForSave();
         if (img == null) return;
         var (name, w, h, rgba) = img.Value;
         var dialog = new SaveFileDialog { Title = "Crispy Tileset Studio: salva l'immagine modificata", Filter = "Immagine PNG|*.png", FileName = name + ".png" };
         if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
         var bgra = (byte[])rgba.Clone();
         for (int i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
         var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
         var encoder = new PngBitmapEncoder();
         encoder.Frames.Add(BitmapFrame.Create(source));
         try {
            using var stream = File.Create(dialog.FileName);
            encoder.Save(stream);
         } catch (Exception ex) {
            MessageBox.Show(Window.GetWindow(this), "Non riesco a salvare: " + ex.Message, "Crispy Tileset Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
         }
      }

      private void ViewerMouseLeave(object sender, MouseEventArgs e) {
         ViewModel?.ViewerMouseLeave();
         HideTip();
      }

      #endregion

      #region Sheet

      private void SheetMouseMove(object sender, MouseEventArgs e) {
         var vm = ViewModel; if (vm == null) return;
         var p = SheetCanvas.ToBitmap(e.GetPosition(SheetCanvas));
         vm.SheetMouseMove(p.X, p.Y);
         ShowTip(vm.SheetTip, e);
      }

      private void SheetMouseDown(object sender, MouseButtonEventArgs e) {
         var vm = ViewModel; if (vm == null) return;
         var p = SheetCanvas.ToBitmap(e.GetPosition(SheetCanvas));
         vm.SheetMouseDown(p.X, p.Y);
         e.Handled = true;
      }

      private void SheetMouseUp(object sender, MouseButtonEventArgs e) {
         var p = SheetCanvas.ToBitmap(e.GetPosition(SheetCanvas));
         ViewModel?.SheetMouseUp(p.X, p.Y);
      }

      private void SheetRightDown(object sender, MouseButtonEventArgs e) {
         var p = SheetCanvas.ToBitmap(e.GetPosition(SheetCanvas));
         ViewModel?.SheetRightDown(p.X, p.Y);
         e.Handled = true;
      }

      private void TrayMouseMove(object sender, MouseEventArgs e) {
         var vm = ViewModel; if (vm == null) return;
         var p = TrayCanvas.ToBitmap(e.GetPosition(TrayCanvas));
         vm.TrayMouseMove(p.X, p.Y);
         ShowTip(vm.TrayTip, e);
      }

      private void TrayMouseDown(object sender, MouseButtonEventArgs e) {
         var vm = ViewModel; if (vm == null) return;
         var p = TrayCanvas.ToBitmap(e.GetPosition(TrayCanvas));
         vm.TrayMouseDown(p.X, p.Y);
         TrayCanvas.CaptureMouse();
         e.Handled = true;
      }

      private void TrayMouseUp(object sender, MouseButtonEventArgs e) {
         if (TrayCanvas.IsMouseCaptured) TrayCanvas.ReleaseMouseCapture();
         ViewModel?.TrayMouseUp();
      }

      private void TrayLostCapture(object sender, MouseEventArgs e) => ViewModel?.TrayMouseUp();

      private void TrayMouseLeave(object sender, MouseEventArgs e) {
         ViewModel?.TrayMouseLeave();
         HideTip();
      }

      private void SheetMouseLeave(object sender, MouseEventArgs e) {
         ViewModel?.SheetMouseLeave();
         HideTip();
      }

      #endregion

      #region Palettes

      private void PaletteRowEnter(object sender, MouseEventArgs e) {
         if (sender is FrameworkElement el && el.DataContext is PaletteRowVM row) ViewModel?.SetHighlight(row.HighlightKey);
      }

      private void PaletteRowLeave(object sender, MouseEventArgs e) => ViewModel?.SetHighlight(null);

      #endregion
   }

   /// <summary> null or empty -> Collapsed (parameter "invert": the opposite). </summary>
   public class StudioNullToVisibility : IValueConverter {
      public object Convert(object value, Type targetType, object parameter, CultureInfo culture) {
         var empty = value == null || (value is string s && s.Length == 0);
         if ((parameter as string) == "invert") empty = !empty;
         return empty ? Visibility.Collapsed : Visibility.Visible;
      }
      public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
   }

   public class StudioInverseBoolToVisibility : IValueConverter {
      public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? Visibility.Collapsed : Visibility.Visible;
      public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
   }

   /// <summary> TextBlock text with light markup: **bold** and line breaks. </summary>
   public static class StudioMarkup {
      public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(StudioMarkup), new PropertyMetadata(null, TextChanged));
      public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
      public static void SetText(DependencyObject d, string value) => d.SetValue(TextProperty, value);

      private static void TextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
         if (d is not TextBlock tb) return;
         tb.Inlines.Clear();
         var text = e.NewValue as string ?? "";
         var parts = text.Split("**");
         for (int i = 0; i < parts.Length; i++) {
            if (parts[i].Length == 0) continue;
            var run = new Run(parts[i]);
            if (i % 2 == 1) run.FontWeight = FontWeights.SemiBold;
            tb.Inlines.Add(run);
         }
      }
   }
}
