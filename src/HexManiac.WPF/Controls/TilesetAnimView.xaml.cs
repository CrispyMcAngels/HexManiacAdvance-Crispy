using HavenSoft.HexManiac.Core.ViewModels.TilesetStudio;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace HavenSoft.HexManiac.WPF.Controls {
   /// <summary> Crispy tileset animations tab. </summary>
   public partial class TilesetAnimView : UserControl {
      private const string Caption = "Animazioni dei tileset";
      private readonly DispatcherTimer timer;
      private readonly Stopwatch watch = new();
      private TilesetAnimViewModel ViewModel => DataContext as TilesetAnimViewModel;

      public TilesetAnimView() {
         InitializeComponent();
         timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
         timer.Tick += (s, e) => { var ms = watch.Elapsed.TotalMilliseconds; watch.Restart(); ViewModel?.Advance(ms); };
         // the clock runs only while the tab is on screen
         IsVisibleChanged += (s, e) => { if (IsVisible) { watch.Restart(); timer.Start(); } else timer.Stop(); };
         Unloaded += (s, e) => timer.Stop();
      }

      #region Pictures

      private void ImportReplaceClick(object sender, RoutedEventArgs e) => Import(true);
      private void ImportAppendClick(object sender, RoutedEventArgs e) => Import(false);
      private void Import(bool replace) {
         var dialog = new OpenFileDialog { Title = Caption + ": scegli i fotogrammi", Filter = "Immagini PNG|*.png|Tutte le immagini|*.png;*.bmp;*.gif", Multiselect = true };
         if (dialog.ShowDialog(Window.GetWindow(this)) == true) LoadFiles(dialog.FileNames, replace);
      }

      private void OnDragOver(object sender, DragEventArgs e) {
         e.Effects = ViewModel?.HasFrames == true && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
         e.Handled = true;
      }
      private void OnDrop(object sender, DragEventArgs e) {
         if (ViewModel?.HasFrames == true && e.Data.GetData(DataFormats.FileDrop) is string[] files) LoadFiles(files, true);
         e.Handled = true;
      }

      private void LoadFiles(IEnumerable<string> files, bool replace) {
         var list = new List<(string, int, int, byte[])>(); var errors = new List<string>();
         foreach (var file in files) {
            try { var (w, h, rgba) = TilesetStudioView.Decode(file); list.Add((Path.GetFileNameWithoutExtension(file), w, h, rgba)); }
            catch (Exception ex) { errors.Add(Path.GetFileName(file) + " (" + ex.Message + ")"); }
         }
         if (errors.Count > 0) { MessageBox.Show(Window.GetWindow(this), "Non ho potuto caricare:\n" + string.Join("\n", errors), Caption, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
         ViewModel?.ImportFrames(list, replace);
      }

      private void ExportClick(object sender, RoutedEventArgs e) {
         if (ViewModel?.ExportFrames() is not var (name, w, h, rgba)) return;
         var dialog = new SaveFileDialog { Title = Caption + ": esporta i fotogrammi", Filter = "Immagine PNG|*.png", FileName = name + ".png" };
         if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
         for (int i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
         var encoder = new PngBitmapEncoder();
         encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, rgba, w * 4)));
         try { using var stream = File.Create(dialog.FileName); encoder.Save(stream); }
         catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), "Non riesco a salvare: " + ex.Message, Caption, MessageBoxButton.OK, MessageBoxImage.Warning); }
      }

      #endregion

      #region Mouse

      private void CommitOnEnter(object sender, KeyEventArgs e) {
         if (e.Key != Key.Enter) return;
         ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
         e.Handled = true;
      }

      private static Point At(StudioCanvas canvas, MouseEventArgs e) => canvas.ToBitmap(e.GetPosition(canvas));

      private void FrameDown(object sender, MouseButtonEventArgs e) { var p = At(FrameCanvas, e); ViewModel?.FrameMouseDown(p.X, p.Y); FrameCanvas.CaptureMouse(); e.Handled = true; }
      private void FrameMove(object sender, MouseEventArgs e) { var p = At(FrameCanvas, e); ViewModel?.FrameMouseMove(p.X, p.Y); }
      private void FrameUp(object sender, MouseButtonEventArgs e) => FrameCanvas.ReleaseMouseCapture();
      private void FrameLost(object sender, MouseEventArgs e) => ViewModel?.FrameMouseUp();
      private void FrameRight(object sender, MouseButtonEventArgs e) { var p = At(FrameCanvas, e); ViewModel?.FrameRightDown(p.X, p.Y); e.Handled = true; }

      private void PreviewDown(object sender, MouseButtonEventArgs e) { var p = At(PreviewCanvas, e); ViewModel?.PreviewMouseDown(p.X, p.Y); PreviewCanvas.CaptureMouse(); e.Handled = true; }
      private void PreviewMove(object sender, MouseEventArgs e) { var p = At(PreviewCanvas, e); ViewModel?.PreviewMouseMove(p.X, p.Y); }
      private void PreviewUp(object sender, MouseButtonEventArgs e) => PreviewCanvas.ReleaseMouseCapture();
      private void PreviewLost(object sender, MouseEventArgs e) => ViewModel?.PreviewMouseUp();

      private void SheetDown(object sender, MouseButtonEventArgs e) { var p = At(SheetCanvas, e); ViewModel?.SheetMouseDown(p.X, p.Y); SheetCanvas.CaptureMouse(); e.Handled = true; }
      private void SheetMove(object sender, MouseEventArgs e) {
         var vm = ViewModel; if (vm == null) return;
         var p = At(SheetCanvas, e); vm.SheetMouseMove(p.X, p.Y);
         if (string.IsNullOrEmpty(vm.SheetTip)) { TipPopup.IsOpen = false; return; }
         TipText.Text = vm.SheetTip;
         var here = e.GetPosition(this);
         TipPopup.HorizontalOffset = here.X + 16; TipPopup.VerticalOffset = here.Y + 18; TipPopup.IsOpen = true;
      }
      private void SheetUp(object sender, MouseButtonEventArgs e) => SheetCanvas.ReleaseMouseCapture();
      private void SheetLost(object sender, MouseEventArgs e) => ViewModel?.SheetMouseUp();
      private void HideTip(object sender, MouseEventArgs e) => TipPopup.IsOpen = false;

      #endregion
   }
}
