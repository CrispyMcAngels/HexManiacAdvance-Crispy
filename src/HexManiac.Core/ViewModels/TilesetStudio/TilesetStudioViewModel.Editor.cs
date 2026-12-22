using HavenSoft.HexManiac.Core.Models.TilesetStudio;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy Tileset Studio: a small pixel editor for touch-ups on the loaded pictures
// (pencil, eraser, colour picker, fill). Edits change the picture in memory; "Salva PNG" keeps them.
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public partial class TilesetStudioViewModel {
      private const int MaxUndo = 200;
      private string tool = "pencil";
      private int editRgb = 0x303030;   // colour to paint with (RGB of a GBA colour)
      private string editColorText;
      private readonly List<(int id, byte[] rgba)> pixUndo = new(), pixRedo = new();
      private bool stroking, strokeChanged;
      private byte[] strokeBefore;
      private int lastPx = -1, lastPy = -1;

      public bool ViewEdit { get => view == "edit"; set { if (value) SetView("edit"); } }
      public bool ShowEditTools { get; private set; }
      public bool ToolPencil { get => tool == "pencil"; set { if (value) SetTool("pencil"); } }
      public bool ToolEraser { get => tool == "eraser"; set { if (value) SetTool("eraser"); } }
      public bool ToolPicker { get => tool == "picker"; set { if (value) SetTool("picker"); } }
      public bool ToolFill { get => tool == "fill"; set { if (value) SetTool("fill"); } }
      private void SetTool(string t) { tool = t; NotifyPropertiesChanged(nameof(ToolPencil), nameof(ToolEraser), nameof(ToolPicker), nameof(ToolFill)); }

      public string EditColor => $"#{editRgb:X6}";
      public string EditColorText {
         get => editColorText ?? EditColor;
         set {
            editColorText = value;
            if (TryParseColor(value, out var rgb)) SetEditColor(rgb, keepText: true);
         }
      }
      public List<SwatchGroupVM> EditSwatches { get; private set; } = new();
      public string EditInfo { get; private set; }
      public ICommand EditUndoCommand { get; private set; }
      public ICommand EditRedoCommand { get; private set; }
      public bool CanEditUndo => pixUndo.Count > 0;
      public bool CanEditRedo => pixRedo.Count > 0;
      private bool EditUndoAvailable => view == "edit" && pixUndo.Count > 0;
      private bool EditRedoAvailable => view == "edit" && pixRedo.Count > 0;

      private void InitEditorCommands() {
         EditUndoCommand = new StudioCommand(EditUndo);
         EditRedoCommand = new StudioCommand(EditRedo);
      }

      private StudioImage EditImage() => selected == AllId ? null : images.FirstOrDefault(i => i.Id == selected);

      private static bool TryParseColor(string text, out int rgb) {
         rgb = 0;
         if (string.IsNullOrWhiteSpace(text)) return false;
         var t = text.Trim().TrimStart('#');
         return t.Length == 6 && int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb);
      }

      private static int SnapRgb(int rgb) {
         var (r, g, b) = GbaToRgb(RgbToGba((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255));
         return (r << 16) | (g << 8) | b;
      }

      private void SetEditColor(int rgb, bool keepText = false) {
         editRgb = SnapRgb(rgb);   // only colours the GBA can show
         if (!keepText) editColorText = null;
         if (tool == "eraser" || tool == "picker") SetTool("pencil");
         RenderEditTools();
      }

      private void RenderEditTools() {
         var img = EditImage();
         ShowEditTools = view == "edit" && img != null;
         var groups = new List<SwatchGroupVM>();
         EditInfo = null;
         if (ShowEditTools) {
            var cols = img.GetQuant().Px.Where(c => c != Transparent).Distinct().OrderBy(c => Lum(c)).ThenBy(c => c).ToList();
            groups.Add(new SwatchGroupVM { Title = $"Colori dell'immagine ({cols.Count})", Chips = cols.Take(96).Select(Chip).ToList() });
            var im = result != null && result.ById.TryGetValue(img.Id, out var x) ? x : null;
            if (im != null) {
               var input = Input();
               foreach (var b in im.PalsUsed) {
                  var gr = result.Groups[b.G];
                  if (b.B >= gr.Pals.Count) continue;
                  var fixedSlot = result.Add && b.G == G.S && b.B < limits.TotalPals;
                  var n = fixedSlot ? 15 : Math.Min(15, b.B < gr.Bins.Count ? gr.Bins[b.B].Length : 15);
                  var label = fixedSlot || StudioEngine.SlotOf(input, b.G, b.B) >= 0 ? "pal " + StudioEngine.SlotLabel(input, b.G, b.B) : StudioEngine.SlotLabel(input, b.G, b.B);
                  groups.Add(new SwatchGroupVM { Title = label, Chips = Enumerable.Range(1, n).Select(i => Chip(gr.Pals[b.B][i])).ToList() });
               }
            }
            EditInfo = $"{cols.Count} colori · " + (cols.Count <= Cap ? "entra in una palette" : $"servono almeno {(cols.Count + Cap - 1) / Cap} palette");
         }
         EditSwatches = groups;
         NotifyPropertiesChanged(nameof(ShowEditTools), nameof(EditSwatches), nameof(EditColor), nameof(EditColorText), nameof(EditInfo), nameof(CanEditUndo), nameof(CanEditRedo),
            nameof(ToolPencil), nameof(ToolEraser), nameof(ToolPicker), nameof(ToolFill));
      }

      private ColorChipVM Chip(int gba) {
         var (r, g, b) = GbaToRgb(gba);
         var rgb = (r << 16) | (g << 8) | b;
         return new ColorChipVM { Hex = $"#{rgb:X6}", Tip = $"#{rgb:X6} · GBA {gba:X4}", Selected = rgb == editRgb, Pick = new StudioCommand(() => SetEditColor(rgb)) };
      }

      #region Mouse

      private (StudioImage img, int x, int y)? EditHit(double x, double y) {
         var img = EditImage();
         if (img == null) return null;
         int px = (int)Math.Floor(x), py = (int)Math.Floor(y);
         if (px < 0 || py < 0 || px >= img.W || py >= img.H) return null;
         return (img, px, py);
      }

      private void EditMouseDown(double x, double y, bool right) {
         var h = EditHit(x, y);
         if (h == null) return;
         var (img, px, py) = h.Value;
         if (right || tool == "picker") { PickColor(img, px, py); return; }
         var before = (byte[])img.Rgba.Clone();
         if (tool == "fill") {
            if (Fill(img, px, py)) { PushUndo(img.Id, before); CommitEdit(img); }
            return;
         }
         stroking = true; strokeChanged = false; strokeBefore = before;
         Plot(img, px, py);
         (lastPx, lastPy) = (px, py);
         RenderViewer();
      }

      private void EditMouseMove(double x, double y) {
         var img = EditImage();
         int px = (int)Math.Floor(x), py = (int)Math.Floor(y);
         if (img == null || px < 0 || py < 0 || px >= img.W || py >= img.H) { ViewerTip = null; return; }
         var i = (py * img.W + px) * 4;
         var what = img.Rgba[i + 3] < 128 ? "trasparente" : $"#{img.Rgba[i]:X2}{img.Rgba[i + 1]:X2}{img.Rgba[i + 2]:X2}";
         ViewerTip = $"Pixel ({px},{py}) · {what}\ntile 8×8 ({px >> 3},{py >> 3}) · blocco ({px >> 4},{py >> 4})";
         if (!stroking) return;
         Line(img, lastPx, lastPy, px, py);
         (lastPx, lastPy) = (px, py);
         RenderViewer();
      }

      private void EditMouseUp() {
         if (!stroking) return;
         stroking = false;
         var img = EditImage();
         if (img == null || !strokeChanged) return;
         PushUndo(img.Id, strokeBefore);
         CommitEdit(img);
      }

      /// <summary> Right click in the editor: take the colour under the mouse. </summary>
      public void ViewerRightDown(double x, double y) {
         if (view != "edit") return;
         EditMouseDown(x, y, true);
      }

      private void PickColor(StudioImage img, int px, int py) {
         var i = (py * img.W + px) * 4;
         if (img.Rgba[i + 3] < 128) { RaiseMessage("Quel pixel è trasparente: scegli un pixel colorato."); return; }
         SetEditColor((img.Rgba[i] << 16) | (img.Rgba[i + 1] << 8) | img.Rgba[i + 2]);
      }

      #endregion

      #region Drawing

      private (byte r, byte g, byte b, byte a) Pen() => tool == "eraser" ? ((byte)0, (byte)0, (byte)0, (byte)0) : ((byte)(editRgb >> 16), (byte)(editRgb >> 8), (byte)editRgb, (byte)255);

      private void Plot(StudioImage img, int x, int y) {
         if (x < 0 || y < 0 || x >= img.W || y >= img.H) return;
         var (r, g, b, a) = Pen();
         var i = (y * img.W + x) * 4;
         var d = img.Rgba;
         if (a == 0 ? d[i + 3] == 0 : d[i] == r && d[i + 1] == g && d[i + 2] == b && d[i + 3] == 255) return;
         d[i] = r; d[i + 1] = g; d[i + 2] = b; d[i + 3] = a;
         strokeChanged = true;
      }

      private void Line(StudioImage img, int x0, int y0, int x1, int y1) {
         int dx = Math.Abs(x1 - x0), dy = -Math.Abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1, err = dx + dy;
         while (true) {
            Plot(img, x0, y0);
            if (x0 == x1 && y0 == y1) break;
            var e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
         }
      }

      // flood fill of the area with the same colour (4 directions); every transparent pixel counts as the same colour
      private bool Fill(StudioImage img, int x, int y) {
         var d = img.Rgba;
         int W = img.W, H = img.H;
         int Key(int k) => d[k * 4 + 3] < 128 ? -1 : (d[k * 4] << 16) | (d[k * 4 + 1] << 8) | d[k * 4 + 2];
         var (r, g, b, a) = Pen();
         var start = y * W + x;
         var target = Key(start);
         var pen = a == 0 ? -1 : (r << 16) | (g << 8) | b;
         if (target == pen) return false;
         var seen = new bool[W * H];
         var stack = new Stack<int>();
         stack.Push(start); seen[start] = true;
         while (stack.Count > 0) {
            var k = stack.Pop();
            d[k * 4] = r; d[k * 4 + 1] = g; d[k * 4 + 2] = b; d[k * 4 + 3] = a;
            int kx = k % W, ky = k / W;
            void Try(int nx, int ny) {
               if (nx < 0 || ny < 0 || nx >= W || ny >= H) return;
               var n = ny * W + nx;
               if (seen[n] || Key(n) != target) return;
               seen[n] = true; stack.Push(n);
            }
            Try(kx - 1, ky); Try(kx + 1, ky); Try(kx, ky - 1); Try(kx, ky + 1);
         }
         return true;
      }

      #endregion

      #region Undo

      private void PushUndo(int id, byte[] before) {
         pixUndo.Add((id, before));
         if (pixUndo.Count > MaxUndo) pixUndo.RemoveAt(0);
         pixRedo.Clear();
      }

      private void CommitEdit(StudioImage img) {
         img.Version++;   // the converted pixels are cached per version
         Recompute();
         undo.RaiseCanExecuteChanged(); redo.RaiseCanExecuteChanged();
      }

      private void EditUndo() => Swap(pixUndo, pixRedo, "annullato");
      private void EditRedo() => Swap(pixRedo, pixUndo, "ripristinato");

      private void Swap(List<(int id, byte[] rgba)> from, List<(int id, byte[] rgba)> to, string verb) {
         while (from.Count > 0) {
            var (id, rgba) = from[^1];
            from.RemoveAt(from.Count - 1);
            var img = images.FirstOrDefault(i => i.Id == id);
            if (img == null || img.Rgba.Length != rgba.Length) continue;
            to.Add((id, (byte[])img.Rgba.Clone()));
            Array.Copy(rgba, img.Rgba, rgba.Length);
            selected = id;
            CommitEdit(img);
            RaiseMessage($"Tratto {verb} ({img.Name}).");
            return;
         }
         undo.RaiseCanExecuteChanged(); redo.RaiseCanExecuteChanged();
      }

      private void ForgetEdits(int imageId) {
         pixUndo.RemoveAll(u => u.id == imageId);
         pixRedo.RemoveAll(u => u.id == imageId);
      }

      /// <summary> The picture being edited, for "Salva PNG". </summary>
      public (string name, int width, int height, byte[] rgba)? EditImageForSave() {
         var img = EditImage();
         return img == null ? null : (img.Name, img.W, img.H, (byte[])img.Rgba.Clone());
      }

      #endregion
   }
}
