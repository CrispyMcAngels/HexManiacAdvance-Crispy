using HavenSoft.HexManiac.Core.Models.TilesetStudio;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy Tileset Studio: block by block placement. The tray shows the picture's blocks; pick one (or drag a rectangle) and click its place in the blockset.
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public partial class TilesetStudioViewModel {
      private record struct BlockRect(int X, int Y, int W, int H) {
         public IEnumerable<(int bx, int by)> Cells() { for (int y = Y; y < Y + H; y++) for (int x = X; x < X + W; x++) yield return (x, y); }
         public bool Has(int x, int y) => x >= X && y >= Y && x < X + W && y < Y + H;
      }

      private BlockRect? held;                     // blocks of the tray waiting for a place
      private (int x, int y)? trayDrag;
      private int sheetDrag = -1, lastGhost = -2;
      private int trayZoom = 2;
      private readonly Stack<Dictionary<int, (Dictionary<(int, int), int> manual, HashSet<(int, int)> skip)>> placeUndo = new();

      private void InitPlaceCommands() {
         PlaceRestCommand = new StudioCommand(PlaceRest);
         PlaceNoneCommand = new StudioCommand(() => { var im = PlaceTargetObj(); if (im == null || im.Img.Manual.Count == 0) return; PushPlace(); im.Img.Manual.Clear(); held = null; Recompute(); });
         PlaceUndoCommand = new StudioCommand(UndoPlace);
         SkipHeldCommand = new StudioCommand(SkipHeld);
      }

      public ICommand PlaceRestCommand { get; private set; }
      public ICommand PlaceNoneCommand { get; private set; }
      public ICommand PlaceUndoCommand { get; private set; }
      public ICommand SkipHeldCommand { get; private set; }
      public bool CanPlaceUndo => placeUndo.Count > 0;
      public bool PlaceManual { get => placeMode == PlaceMode.Manual; set { if (value) SetPlaceMode(PlaceMode.Manual); } }
      private void SetPlaceMode(PlaceMode mode) {
         if (placeMode == mode) return;
         placeMode = mode; held = null; sheetDrag = -1;
         if (mode == PlaceMode.Manual) sheetKind = "blocks";
         Recompute();
      }

      public bool KeepBehavior { get => keepBehavior; set { if (keepBehavior == value) return; keepBehavior = value; NotifyPropertyChanged(); Recompute(); } }

      public bool ShowTray { get; private set; }
      public StudioBitmap TrayBitmap { get; private set; }
      public string TrayInfo { get; private set; }
      private string trayTip;
      public string TrayTip { get => trayTip; private set { if (trayTip == value) return; trayTip = value; NotifyPropertyChanged(); } }

      private bool ManualActive => placeMode == PlaceMode.Manual && result != null && result.Add;
      private bool PlaceUndoAvailable => ManualActive && rightTab == 2 && view != "edit" && placeUndo.Count > 0;

      private void PushPlace() {
         placeUndo.Push(images.ToDictionary(i => i.Id, i => (new Dictionary<(int, int), int>(i.Manual), new HashSet<(int, int)>(i.Skip))));
         undo.RaiseCanExecuteChanged();
      }
      private void UndoPlace() {
         if (placeUndo.Count == 0) return;
         var state = placeUndo.Pop();
         foreach (var img in images) if (state.TryGetValue(img.Id, out var s)) { img.Manual = s.manual; img.Skip = s.skip; }
         held = null;
         Recompute();
         undo.RaiseCanExecuteChanged();
      }

      private static bool Exported(ImgResult im, int bx, int by) => bx >= 0 && by >= 0 && bx < im.Bw && by < im.Bh && im.Blocks[by * im.Bw + bx] != null;
      private static bool Placed(ImgResult im, int bx, int by) => Exported(im, bx, by) && im.Blocks[by * im.Bw + bx].Ref != null;

      // the next block without a place, in reading order after the given one
      private static BlockRect? NextToPlace(ImgResult im, int from = -1) {
         int n = im.Blocks.Length;
         for (int k = 1; k <= n; k++) { var i = (from + k + n) % n; if (im.Blocks[i] != null && im.Blocks[i].Ref == null) return new BlockRect(i % im.Bw, i / im.Bw, 1, 1); }
         return null;
      }

      private void RenderTray() {
         var im = ManualActive && sheetKind == "blocks" && !pickExBg ? PlaceTargetObj() : null;
         ShowTray = im != null;
         if (im == null) { TrayBitmap = null; TrayInfo = null; }
         else {
            if (held is BlockRect h0 && (h0.X + h0.W > im.Bw || h0.Y + h0.H > im.Bh)) held = null;
            held ??= NextToPlace(im);
            trayZoom = Math.Max(1, Math.Min(4, 384 / im.W));
            if (trayZoom > 2 && im.H * trayZoom > 230) trayZoom = 2;
            var px = BlocksWithSkipped(im);
            var ov = new List<StudioOverlay>();
            int todo = 0, done = 0, B = 16 * trayZoom;
            for (int by = 0; by < im.Bh; by++) for (int bx = 0; bx < im.Bw; bx++) {
               int x = bx * 16, y = by * 16;
               if (im.Img.Skip.Contains((bx, by))) { SkipOverlay(ov, x, y, trayZoom); continue; }
               var b = im.Blocks[by * im.Bw + bx];
               if (b == null) { ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = x, Y = y, W = 16, H = 16, Color = A(Black, .35) }); continue; }
               if (b.Ref == null) { todo++; ov.Add(new StudioOverlay { Kind = OverlayKind.Dash, X = x, Y = y, W = 16, H = 16, Color = C("#4CC38A", .9), Thickness = 1 }); continue; }
               done++;
               ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = x, Y = y, W = 16, H = 16, Color = A(Black, .5) });
               if (B >= 32) ov.Add(new StudioOverlay { Kind = OverlayKind.Text, X = x, Y = y, W = 16, H = 16, Text = StudioEngine.BlockNum(Input(), b.Ref.Value).ToString("X3"), FontSize = B >= 48 ? 13 : 11, Bold = true, Color = White });
            }
            if (held is BlockRect h) ov.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = h.X * 16, Y = h.Y * 16, W = h.W * 16, H = h.H * 16, Color = C("#FFD400"), Thickness = 3 });
            TrayBitmap = new StudioBitmap { Width = im.W, Height = im.H, Pixels = px, Scale = trayZoom, Checker = true, Overlays = ov };
            TrayInfo = todo == 0 ? $"Tutti i {done} blocchi hanno un posto. Trascinali nel blockset per spostarli." : $"{done} piazzati, {todo} da piazzare";
         }
         NotifyPropertiesChanged(nameof(ShowTray), nameof(TrayBitmap), nameof(TrayInfo), nameof(PlaceManual), nameof(KeepBehavior), nameof(CanPlaceUndo));
      }

      private void SkipOverlay(List<StudioOverlay> ov, int x, int y, int z) {
         ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = x, Y = y, W = 16, H = 16, Color = A(Black, .72) });
         ov.Add(new StudioOverlay { Kind = OverlayKind.Text, X = x, Y = y, W = 16, H = 16, Text = "✕", FontSize = Math.Max(9, 8 * z), Bold = true, Color = C("#F2555A") });
      }

      // the blocks as they will be, with the ones left out drawn from the picture
      private int[] BlocksWithSkipped(ImgResult im) {
         var px = StudioEngine.RenderBlocksView(Input(), result, im);
         if (im.Img.Skip.Count == 0) return px;
         var q = im.Img.GetQuant();
         foreach (var (bx, by) in im.Img.Skip) for (int y = by * 16; y < by * 16 + 16 && y < im.H; y++) for (int x = bx * 16; x < bx * 16 + 16 && x < im.W; x++) {
            var c = q.Px[y * im.W + x];
            px[y * im.W + x] = c == Transparent ? 0 : GbaToArgb(c);
         }
         return px;
      }

      #region Tray mouse

      public void TrayMouseDown(double x, double y) {
         var im = ShowTray ? PlaceTargetObj() : null;
         if (im == null) return;
         int bx = (int)Math.Floor(x / 16), by = (int)Math.Floor(y / 16);
         if (bx < 0 || by < 0 || bx >= im.Bw || by >= im.Bh) return;
         trayDrag = (bx, by); held = new BlockRect(bx, by, 1, 1);
         RenderTray();
      }

      public void TrayMouseMove(double x, double y) {
         var im = ShowTray ? PlaceTargetObj() : null;
         if (im == null) { TrayTip = null; return; }
         int bx = Math.Clamp((int)Math.Floor(x / 16), 0, im.Bw - 1), by = Math.Clamp((int)Math.Floor(y / 16), 0, im.Bh - 1);
         if (trayDrag is (int sx, int sy)) {
            var rect = new BlockRect(Math.Min(sx, bx), Math.Min(sy, by), Math.Abs(sx - bx) + 1, Math.Abs(sy - by) + 1);
            if (rect != held) { held = rect; RenderTray(); }
            TrayTip = $"{rect.W}×{rect.H} blocchi: clicca dove metterli nel blockset";
            return;
         }
         var b = im.Blocks[by * im.Bw + bx];
         TrayTip = im.Img.Skip.Contains((bx, by)) ? "non importato (\"Non importare\" lo rimette)" : b == null ? "vuoto: non viene importato"
            : $"blocco ({bx},{by})" + (b.Ref != null ? $" → {Hex3(StudioEngine.BlockNum(Input(), b.Ref.Value))}" + (im.Img.Manual.ContainsKey((bx, by)) ? "\nclic: riprendilo per spostarlo" : "\nuguale a un blocco già piazzato: usa lo stesso posto") : "\nclic: prendilo, poi clicca dove metterlo\ntrascina: prendine più di uno");
      }

      public void TrayMouseUp() { trayDrag = null; }
      public void TrayMouseLeave() { if (trayDrag == null) TrayTip = null; }

      #endregion

      #region Placing

      // the held blocks go to the blockset, the first one at slot s; new blocks that were there go back to the tray
      private void PlaceHeld(ImgResult im, int s) {
         if (held is not BlockRect h) { RaiseMessage("Prendi prima un blocco dal riquadro dell'immagine."); return; }
         var cells = h.Cells().Where(c => Exported(im, c.bx, c.by)).ToList();
         if (cells.Count == 0) { RaiseError("Questi blocchi non vengono importati: scegline altri."); return; }
         var g = sheetGroup;
         if (cells.Any(c => s % 8 + c.bx - h.X > 7)) { RaiseError($"Da questa colonna {h.W} blocchi in fila uscirebbero dalla riga (8 blocchi)."); return; }
         int Slot((int bx, int by) c) => s + (c.by - h.Y) * 8 + c.bx - h.X;
         if (cells.Any(c => Slot(c) >= limits.MaxBlocks(g))) { RaiseError($"Uscirebbero dal blockset (l'ultimo blocco è {Hex3(limits.BlockBase(g) + limits.MaxBlocks(g) - 1)})."); return; }
         PushPlace();
         foreach (var c in cells) im.Img.Manual.Remove(c);
         var targets = new HashSet<int>(cells.Select(Slot));
         int back = 0;
         foreach (var other in images.Where(i => i.Target == g)) foreach (var key in other.Manual.Where(k => targets.Contains(k.Value)).Select(k => k.Key).ToList()) { other.Manual.Remove(key); back++; }
         foreach (var c in cells) im.Img.Manual[c] = Slot(c);
         var last = cells[^1];
         held = null;
         Recompute();
         if (result != null && result.ById.TryGetValue(im.Id, out var now)) { held = NextToPlace(now, last.by * now.Bw + last.bx); RenderTray(); }
         if (back > 0) RaiseMessage($"{back} {(back == 1 ? "blocco nuovo che era lì torna" : "blocchi nuovi che erano lì tornano")} da piazzare.");
      }

      private void MoveOrSwap(int from, int to) {
         var g = sheetGroup;
         var pl = result?.Blocks.Places[g];
         if (pl == null || from == to || to < 0 || to >= limits.MaxBlocks(g) || !pl.Taken.ContainsKey(from)) return;
         PushPlace();
         foreach (var img in images.Where(i => i.Target == g)) foreach (var (key, slot) in img.Manual.ToList())
            if (slot == from) img.Manual[key] = to; else if (slot == to) img.Manual[key] = from;
         held = null;
         Recompute();
      }

      // the blocks still without a place: together in a free rectangle if there is one, else in the first free slots
      private void PlaceRest() {
         if (!ManualActive) return;
         var g = sheetGroup;
         var pl = result.Blocks.Places[g];
         var used = new HashSet<int>(pl.Taken.Keys);
         bool Free(int s) => s < limits.MaxBlocks(g) && !used.Contains(s) && !StudioEngine.IsOccupied(existing, g, s);
         var known = new Dictionary<string, int>();
         int placed = 0, missing = 0;
         PushPlace();
         foreach (var im in PlaceableObjects()) {
            var todo = Enumerable.Range(0, im.Blocks.Length).Where(i => im.Blocks[i] != null && im.Blocks[i].Ref == null).ToList();
            if (todo.Count == 0) continue;
            int x0 = todo.Min(i => i % im.Bw), x1 = todo.Max(i => i % im.Bw), y0 = todo.Min(i => i / im.Bw);
            int At(int a, int i) => a + (i / im.Bw - y0) * 8 + i % im.Bw - x0;
            int anchor = -1;
            if (x1 - x0 < 8) for (int a = 0; a < limits.MaxBlocks(g) && anchor < 0; a++) if (a % 8 + x1 - x0 < 8 && todo.All(i => Free(At(a, i)))) anchor = a;
            foreach (var i in todo) {
               var key = im.Blocks[i].Content.Key;
               int s;
               if (anchor >= 0) s = At(anchor, i);
               else if (!known.TryGetValue(key, out s)) { s = 0; while (s < limits.MaxBlocks(g) && !Free(s)) s++; if (s >= limits.MaxBlocks(g)) { missing++; continue; } known[key] = s; }
               im.Img.Manual[(i % im.Bw, i / im.Bw)] = s; used.Add(s); placed++;
            }
         }
         if (placed == 0) { placeUndo.Pop(); undo.RaiseCanExecuteChanged(); }
         held = null;
         Recompute();
         if (missing > 0) RaiseError($"{missing} blocchi non trovano posto: non ci sono più blocchi liberi. Mettili sopra blocchi esistenti che non ti servono.");
         else if (placed > 0) RaiseMessage($"{placed} blocchi messi nei posti liberi.");
      }

      // the held blocks are left out of the import (or taken back)
      private void SkipHeld() {
         var im = PlaceTargetObj();
         if (im == null || held is not BlockRect h) { RaiseMessage("Scegli prima i blocchi nel riquadro dell'immagine."); return; }
         PushPlace();
         var skip = im.Img.Skip;
         var cells = h.Cells().ToList();
         if (cells.All(c => skip.Contains(c) || !Exported(im, c.bx, c.by)) && cells.Any(skip.Contains)) skip.ExceptWith(cells);
         else foreach (var c in cells) if (Exported(im, c.bx, c.by)) { skip.Add(c); im.Img.Manual.Remove(c); }
         held = null;
         Recompute();
      }

      public void SheetMouseUp(double x, double y) {
         var from = sheetDrag; sheetDrag = -1;
         if (from < 0 || !ManualActive || sheetKind != "blocks") return;
         var to = SlotAt(x, y);
         if (to >= 0 && to != from) MoveOrSwap(from, to);
      }

      public void SheetRightDown(double x, double y) {
         if (pickExBg) { CancelPickCommand.Execute(null); return; }
         if (!ManualActive || sheetKind != "blocks") return;
         var s = SlotAt(x, y);
         if (!result.Blocks.Places[sheetGroup].Taken.TryGetValue(s, out var t)) return;
         PushPlace();
         foreach (var img in images.Where(i => i.Target == sheetGroup)) foreach (var key in img.Manual.Where(k => k.Value == s).Select(k => k.Key).ToList()) img.Manual.Remove(key);
         placeObj = t.im.Id; held = new BlockRect(t.i % t.im.Bw, t.i / t.im.Bw, 1, 1);
         Recompute();
      }

      private void ManualMouseDown(int s) {
         var pl = result.Blocks.Places[sheetGroup];
         if (pl.Taken.TryGetValue(s, out var t)) {   // pick up a block already placed: drag it, or click its new place
            placeObj = t.im.Id; held = new BlockRect(t.i % t.im.Bw, t.i / t.im.Bw, 1, 1); sheetDrag = s;
            RenderSheet();
            return;
         }
         var im = PlaceTargetObj();
         if (im != null) PlaceHeld(im, s);
      }

      // the held blocks drawn where they would go
      private void DrawManualGhost(int a) {
         if (a == lastGhost) return;
         lastGhost = a;
         var im = PlaceTargetObj();
         if (sheetBase == null || im == null || a < 0 || held is not BlockRect h) { ShowGhost(sheetBase); return; }
         var g = sheetGroup;
         var pl = result.Blocks.Places[g];
         if (sheetDrag < 0 && pl.Taken.ContainsKey(a)) { ShowGhost(sheetBase); return; }   // a click here picks that block up
         var px = (int[])sheetBase.Pixels.Clone();
         var ov = new List<StudioOverlay>(sheetBase.Overlays);
         var input = Input();
         foreach (var (bx, by) in h.Cells()) {
            if (!Exported(im, bx, by)) continue;
            int col = a % 8 + bx - h.X, s = a + (by - h.Y) * 8 + bx - h.X, x = s % 8 * 16, y = s / 8 * 16;
            if (col > 7 || s >= limits.MaxBlocks(g) || y + 16 > sheetBase.Height) continue;
            for (int k = 0; k < 16; k++) Array.Clear(px, (y + k) * 128 + x, 16);
            StudioEngine.DrawBlock(input, result, px, 128, x, y, im.Blocks[by * im.Bw + bx].Content);
            var color = pl.Taken.ContainsKey(s) ? "#FFAA00" : StudioEngine.IsOccupied(existing, g, s) ? "#F2555A" : "#4CC38A";
            ov.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = x, Y = y, W = 16, H = 16, Color = C(color), Thickness = 3 });
         }
         ShowGhost(new StudioBitmap { Width = sheetBase.Width, Height = sheetBase.Height, Pixels = px, Scale = sheetBase.Scale, Checker = sheetBase.Checker, Overlays = ov });
      }
      private void ShowGhost(StudioBitmap bmp) { if (SheetBitmap == bmp) return; SheetBitmap = bmp; NotifyPropertyChanged(nameof(SheetBitmap)); }

      /// <summary> "used in 24 cells of 3 maps", for the tooltips and the cards. </summary>
      private string UsageText(int g, int slot) {
         var (cells, maps) = existing.BlockUsage(g, slot);
         return cells == 0 ? "nessuna mappa lo usa" : $"usato in {cells} {(cells == 1 ? "casella" : "caselle")} di {maps} {(maps == 1 ? "mappa" : "mappe")}";
      }

      #endregion
   }
}
