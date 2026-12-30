using HavenSoft.HexManiac.Core.Models.TilesetStudio;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Input;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy tileset animations, editor tab: the frames of the open animation (timing, order, drawing, pictures in and out).
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public class AnimPaletteVM {
      public string Title { get; init; }
      public List<ColorChipVM> Chips { get; init; } = new();
   }

   public partial class TilesetAnimViewModel {
      private int penSlot = -1, penIndex = 1;
      private bool drawing;
      private (int x, int y) lastPoint;

      public List<AnimFrameVM> FrameItems { get; private set; } = new();
      public StudioBitmap FrameBitmap { get; private set; }
      public List<AnimPaletteVM> Palettes { get; private set; } = new();
      public List<NoteVM> FrameNotes { get; private set; } = new();
      public string AddColorsLabel { get; private set; }
      public bool HasCurrent => Current != null;
      public bool HasFrames => Current?.Locked == false && CanEdit;
      public bool IsLocked => Current?.Locked == true;
      public string CurrentTitle => Current == null ? "" : $"Tile 0x{Current.FirstTile:X3}–0x{Current.FirstTile + Current.TileCount - 1:X3}";

      public ICommand AddFrameCommand { get; private set; }
      public ICommand RemoveFrameCommand { get; private set; }
      public ICommand FrameLeftCommand { get; private set; }
      public ICommand FrameRightCommand { get; private set; }
      public ICommand PingPongCommand { get; private set; }
      public ICommand SplitFrameCommand { get; private set; }
      public ICommand TicksMinusCommand { get; private set; }
      public ICommand TicksPlusCommand { get; private set; }
      public ICommand WidthMinusCommand { get; private set; }
      public ICommand WidthPlusCommand { get; private set; }
      public ICommand AddColorsCommand { get; private set; }

      private void InitFrameCommands() {
         StudioCommand Edit(Action<TileAnim> action) => new(() => { if (HasFrames) Change(() => action(Current)); });
         AddFrameCommand = Edit(a => { a.Frames.Insert(frame + 1, CopyOf(a.Frames[frame])); frame++; });
         RemoveFrameCommand = new StudioCommand(() => {
            if (!HasFrames) return;
            if (Current.Frames.Count == 1) { RaiseMessage("Un'animazione ha almeno un fotogramma. Per toglierla usa ✕ nell'elenco a sinistra."); return; }
            Change(() => { Current.Frames.RemoveAt(frame); if (frame == 0) FirstChanged(Current); frame = Math.Min(frame, Current.Frames.Count - 1); });
         });
         FrameLeftCommand = new StudioCommand(() => MoveFrame(-1));
         FrameRightCommand = new StudioCommand(() => MoveFrame(1));
         PingPongCommand = new StudioCommand(() => {
            if (!HasFrames) return;
            if (Current.Frames.Count < 3) { RaiseMessage("Servono almeno 3 fotogrammi per andare avanti e indietro."); return; }
            Change(() => { for (int i = Current.Frames.Count - 2; i > 0; i--) Current.Frames.Add(Current.Frames[i]); });
         });
         SplitFrameCommand = Edit(a => a.Frames[frame] = CopyOf(a.Frames[frame]));
         TicksMinusCommand = new StudioCommand(() => StepTicks(-1));
         TicksPlusCommand = new StudioCommand(() => StepTicks(1));
         WidthMinusCommand = new StudioCommand(() => { if (Current != null) SetWidth(Current.Width - (Current.InBlocks ? 2 : 1)); });
         WidthPlusCommand = new StudioCommand(() => { if (Current != null) SetWidth(Current.Width + (Current.InBlocks ? 2 : 1)); });
         AddColorsCommand = new StudioCommand(AddColors);
      }

      private static AnimFrame CopyOf(AnimFrame f) => new() { Data = (byte[])f.Data.Clone(), Colors = f.Colors };
      private bool OwnTiles(TileAnim a) => a.FirstTile >= limits.TileBase(group) && a.FirstTile + a.TileCount <= limits.TileBase(group) + limits.MaxTiles(group);
      // the still tile is what the map editor shows, and what the game shows until the first copy: keep it equal to frame 1
      private void FirstChanged(TileAnim a) { if (OwnTiles(a)) a.SetStill = true; }

      private void MoveFrame(int step) {
         if (!HasFrames) return;
         var to = frame + step;
         if (to < 0 || to >= Current.Frames.Count) return;
         Change(() => { var f = Current.Frames; (f[frame], f[to]) = (f[to], f[frame]); if (Math.Min(frame, to) == 0) FirstChanged(Current); frame = to; });
      }

      #region Timing and shape

      public string TicksText {
         get => Current?.Ticks.ToString() ?? "";
         set { if (HasFrames && int.TryParse(value, out var n)) SetTicks(TilesetAnimWriter.NearestTicks(rom, n)); NotifyPropertyChanged(); }
      }
      private void SetTicks(int ticks) { if (HasFrames && ticks != Current.Ticks) Change(() => { Current.Ticks = ticks; Current.Phase %= ticks; }); }
      private void StepTicks(int step) {
         if (!HasFrames) return;
         var t = Current.Ticks;
         SetTicks(TilesetAnimWriter.NearestTicks(rom, rom.TableEngine ? step < 0 ? Math.Max(1, t / 2) : Math.Min(256, t * 2) : t + step));
      }
      public string TimingInfo => Current == null || Current.Locked ? "" : $"{Seconds(Current.Ticks)} a fotogramma · giro completo {Seconds(Current.Period)}" + (rom.TableEngine ? " · questo motore accetta 1, 2, 4, 8, 16, 32…" : "");
      public string WidthText => Current == null ? "" : Current.Width.ToString();
      // only how the frames are shown here, and the size of the pictures: nothing of it is in the ROM
      private void SetWidth(int width) {
         if (Current == null || width < 1 || width > Math.Min(32, Current.TileCount)) return;
         Current.Width = width; Rebuild();
      }
      public bool SetStill {
         get => Current?.SetStill == true;
         set { if (HasFrames && value != Current.SetStill) Change(() => Current.SetStill = value); }
      }
      public bool CanSetStill => HasFrames && OwnTiles(Current);

      #endregion

      private void RenderFrames() {
         var a = Current;
         var items = new List<AnimFrameVM>(); var notes = new List<NoteVM>();
         FrameBitmap = null; Palettes = new(); AddColorsLabel = null;
         if (a != null && !a.Locked && a.Frames.Count > 0) {
            frame = Math.Max(0, Math.Min(frame, a.Frames.Count - 1));
            int w = a.Width * 8, h = a.Height * 8;
            for (int i = 0; i < a.Frames.Count; i++) {
               var index = i; var f = a.Frames[i];
               var d = new int[w * h]; DrawFrame(d, w, 0, 0, a, f);
               var twins = Enumerable.Range(0, a.Frames.Count).Where(k => k != index && ReferenceEquals(a.Frames[k], f)).Select(k => k + 1).ToList();
               items.Add(new AnimFrameVM {
                  Label = (i + 1).ToString() + (twins.Count > 0 && twins[0] <= i ? " =" + twins[0] : ""), IsSelected = i == frame, Thumb = StudioBitmap.Fit(w, h, d, 96, 64),
                  Tip = $"Fotogramma {i + 1}" + (twins.Count > 0 ? $": stesso disegno del {string.Join(", ", twins)}" : ""),
                  Select = new StudioCommand(() => { frame = index; if (!playing) ShowFrameInPreview(); RenderFrames(); }),
               });
            }
            var shared = a.Frames.Count(f => ReferenceEquals(f, a.Frames[frame]));
            if (shared > 1) notes.Add(new NoteVM { Text = $"Il disegno del fotogramma {frame + 1} è usato {shared} volte: se lo cambi, cambia in tutte. «Rendi indipendente» ne fa una copia.", Kind = "faint" });
            if (a.Frames.Count == 1) notes.Add(new NoteVM { Text = "C'è un solo fotogramma, quindi non si muove niente. Importa i PNG degli altri, oppure premi «Duplica» e disegna le differenze.", Kind = "warn" });
            if (manyPalettes.Contains(a)) notes.Add(new NoteVM { Text = "Alcune di queste tile compaiono in blocchi con palette diverse: qui le vedi con quella più usata.", Kind = "faint" });
            RenderPalettes(a);
            RenderColorCost(a, notes);
            RenderCanvas();
         }
         FrameItems = items; FrameNotes = notes;
         NotifyPropertiesChanged(nameof(FrameItems), nameof(FrameNotes), nameof(FrameBitmap), nameof(Palettes), nameof(AddColorsLabel), nameof(HasCurrent), nameof(HasFrames), nameof(IsLocked), nameof(CurrentTitle),
            nameof(TicksText), nameof(TimingInfo), nameof(WidthText), nameof(SetStill), nameof(CanSetStill), nameof(PictureInfo));
      }

      private void RenderCanvas() {
         var a = Current; if (a == null || a.Locked) return;
         int w = a.Width * 8, h = a.Height * 8;
         var d = new int[w * h]; DrawFrame(d, w, 0, 0, a, a.Frames[frame]);
         var scale = Math.Max(1, Math.Min(20, Math.Min(520 / w, 340 / h)));
         var bmp = new StudioBitmap { Width = w, Height = h, Pixels = d, Scale = scale, Checker = true };
         if (scale >= 3) for (int k = 0; k < a.TileCount; k++) bmp.Overlays.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = a.Place(k).x * 8, Y = a.Place(k).y * 8, W = 8, H = 8, Color = 0x40FFFFFF });
         FrameBitmap = bmp;
         NotifyPropertyChanged(nameof(FrameBitmap));
      }

      #region Drawing

      private void RenderPalettes(TileAnim a) {
         var slots = Enumerable.Range(0, a.TileCount).Select(k => TilePalette(a, k)).Distinct().OrderBy(s => s).ToList();
         if (!slots.Contains(penSlot)) penSlot = slots[0];
         Palettes = slots.Select(s => new AnimPaletteVM {
            Title = $"Palette {s}",
            Chips = Enumerable.Range(0, 16).Select(i => new ColorChipVM {
               Hex = i == 0 ? null : GbaHex(Pal(s)[i]), Selected = s == penSlot && i == penIndex,
               Tip = i == 0 ? "0: trasparente" : $"{i}: {GbaHex(Pal(s)[i])}" + (Work.Colors.ContainsKey((s, i)) ? " · colore nuovo" : ""),
               Pick = new StudioCommand(() => { penSlot = s; penIndex = i; RenderPalettes(Current); NotifyPropertyChanged(nameof(Palettes)); }),
            }).ToList(),
         }).ToList();
      }

      private (int tile, int x, int y)? PixelAt(double px, double py) {
         var a = Current; if (a == null || a.Locked) return null;
         int x = (int)Math.Floor(px), y = (int)Math.Floor(py);
         if (x < 0 || y < 0) return null;
         var tile = a.TileAt(x / 8, y / 8);
         return tile >= 0 ? (tile, x & 7, y & 7) : null;
      }

      public void FrameMouseDown(double px, double py) {
         if (!HasFrames || PixelAt(px, py) == null) return;
         Remember();
         var old = Current.Frames[frame];
         var fresh = new AnimFrame { Data = (byte[])old.Data.Clone() };   // drawn by hand: from now on these are the pixels
         for (int i = 0; i < Current.Frames.Count; i++) if (ReferenceEquals(Current.Frames[i], old)) Current.Frames[i] = fresh;
         if (ReferenceEquals(Current.Frames[0], fresh)) FirstChanged(Current);
         drawing = true; lastPoint = ((int)Math.Floor(px), (int)Math.Floor(py));
         Dot(lastPoint.x, lastPoint.y); RenderCanvas();
      }
      public void FrameMouseMove(double px, double py) {
         if (!drawing) return;
         int x = (int)Math.Floor(px), y = (int)Math.Floor(py), steps = Math.Max(Math.Abs(x - lastPoint.x), Math.Abs(y - lastPoint.y));
         if (steps == 0) return;
         for (int i = 1; i <= steps; i++) Dot(lastPoint.x + (int)Math.Round((x - lastPoint.x) * i / (double)steps), lastPoint.y + (int)Math.Round((y - lastPoint.y) * i / (double)steps));
         lastPoint = (x, y); RenderCanvas();
      }
      public void FrameMouseUp() { if (!drawing) return; drawing = false; Rebuild(); }

      /// <summary> Right click: take the colour under the pointer. </summary>
      public void FrameRightDown(double px, double py) {
         if (PixelAt(px, py) is not var (tile, x, y)) return;
         penSlot = TilePalette(Current, tile); penIndex = Current.Frames[frame].Pixel(tile, x, y);
         RenderPalettes(Current); NotifyPropertyChanged(nameof(Palettes));
      }

      private void Dot(int px, int py) {
         if (PixelAt(px, py) is not var (tile, x, y)) return;
         var slot = TilePalette(Current, tile);
         var value = penIndex == 0 || slot == penSlot ? penIndex : Nearest(Pal(slot), Pal(penSlot)[penIndex]).index;
         var data = Current.Frames[frame].Data; var at = tile * 32 + (y * 8 + x >> 1);
         data[at] = (byte)((x & 1) == 0 ? (data[at] & 0xF0) | value : (data[at] & 0x0F) | (value << 4));
      }

      #endregion

      #region Pictures in and out

      public string PictureInfo => Current == null || Current.Locked ? "" : $"Un fotogramma è {Current.Width * 8}×{Current.Height * 8} px. Puoi importare un PNG per fotogramma, oppure una striscia con tutti i fotogrammi in fila.";

      private static (int index, double cost) Nearest(int[] pal, int color) {
         var best = (index: 1, cost: double.MaxValue);
         for (int i = 1; i < 16; i++) { if (pal[i] == color) return (i, 0); var d = DE(pal[i], color); if (d < best.cost) best = (i, d); }
         return best;
      }

      /// <summary> A picture in the palettes of the animation's tiles (colours: tile by tile, 64 pixels each). </summary>
      private AnimFrame Match(int[] colors, TileAnim a) {
         var data = new byte[a.TileCount * 32];
         var known = new Dictionary<(int, int), int>();
         for (int k = 0; k < a.TileCount; k++) {
            var slot = TilePalette(a, k);
            for (int p = 0; p < 64; p++) {
               var c = colors[k * 64 + p];
               if (c == Transparent) continue;
               if (!known.TryGetValue((slot, c), out var i)) known[(slot, c)] = i = Nearest(Pal(slot), c).index;
               data[k * 32 + (p >> 1)] |= (byte)(i << ((p & 1) * 4));
            }
         }
         return new AnimFrame { Data = data, Colors = colors };
      }

      private static readonly HashSet<int> KeyColors = new() { RgbToGba(255, 0, 255), RgbToGba(0, 255, 0) };

      private static string SortKey(string name) => Regex.Replace(name.ToLowerInvariant(), "[0-9]+", m => m.Value.PadLeft(8, '0'));

      /// <summary> PNG files -> frames: one per file, or cut from strips and sheets. </summary>
      public void ImportFrames(IReadOnlyList<(string name, int w, int h, byte[] rgba)> pictures, bool replace) {
         if (!HasFrames || pictures.Count == 0) return;
         var a = Current;
         var list = pictures.OrderBy(p => SortKey(p.name), StringComparer.Ordinal).ToList();
         // one frame, same number of tiles, other shape: take the shape of the picture
         var shape = new TileAnim { TileCount = a.TileCount, Width = a.Width, InBlocks = a.InBlocks };
         if (list.All(p => p.w % 8 == 0 && p.h % 8 == 0 && p.w * p.h == a.TileCount * 64 && (p.w, p.h) == (list[0].w, list[0].h)) && list[0].w / 8 <= 32 && (!a.InBlocks || list[0].w % 16 == 0)) shape.Width = list[0].w / 8;
         int fw = shape.Width * 8, fh = shape.Height * 8;
         var wrong = list.Where(p => p.w % fw != 0 || p.h % fh != 0).ToList();
         if (wrong.Count > 0) {
            RaiseError($"{string.Join(", ", wrong.Take(3).Select(p => $"{p.name} ({p.w}×{p.h})"))}: ogni fotogramma di questa animazione è {fw}×{fh} px. Servono immagini di quella misura, o strisce con i lati multipli.");
            return;
         }
         var frames = new List<int[]>(); var opaque = true;
         foreach (var (_, w, h, rgba) in list) {
            var alpha = false; for (int i = 3; i < rgba.Length && !alpha; i += 4) alpha = rgba[i] < 128;
            var backdrop = Pal(TilePalette(a, 0))[0];
            for (int fy = 0; fy < h / fh; fy++) for (int fx = 0; fx < w / fw; fx++) {
               var colors = new int[a.TileCount * 64];
               for (int k = 0; k < a.TileCount; k++) for (int p = 0; p < 64; p++) {
                  int x = fx * fw + shape.Place(k).x * 8 + (p & 7), y = fy * fh + shape.Place(k).y * 8 + (p >> 3), at = (y * w + x) * 4;
                  var c = RgbToGba(rgba[at], rgba[at + 1], rgba[at + 2]);
                  // no alpha channel: the usual key colours, or the palette's own colour 0
                  var clear = alpha ? rgba[at + 3] < 128 : KeyColors.Contains(c) || c == backdrop && !Pal(TilePalette(a, k)).Skip(1).Contains(c);
                  colors[k * 64 + p] = clear ? Transparent : c;
                  opaque &= !clear;
               }
               frames.Add(colors);
            }
         }
         if (frames.Count + (replace ? 0 : a.Frames.Count) > 255) { RaiseError($"{frames.Count} fotogrammi sono troppi: il massimo è 255."); return; }
         var hadClear = a.Frames[0].Data.Any(b => (b & 15) == 0 || b >> 4 == 0);
         Change(() => {
            a.Width = shape.Width;
            // the same picture twice is one drawing
            var made = new Dictionary<string, AnimFrame>();
            foreach (var f in a.Frames) made.TryAdd(Convert.ToBase64String(f.Data), f);
            var fresh = frames.Select(c => { var m = Match(c, a); var key = Convert.ToBase64String(m.Data); return made.TryGetValue(key, out var old) && !HasMissing(a, c) ? old : made[key] = m; }).ToList();
            if (replace) { a.Frames.Clear(); a.Frames.AddRange(fresh); frame = 0; FirstChanged(a); }
            else { frame = a.Frames.Count; a.Frames.AddRange(fresh); }
         });
         RaiseMessage($"{frames.Count} {(frames.Count == 1 ? "fotogramma importato" : "fotogrammi importati")}." + (opaque && hadClear ? " Nelle immagini non c'è niente di trasparente: se volevi vedere lo sfondo sotto, salvale con la trasparenza (o con lo sfondo magenta)." : ""));
      }

      private bool HasMissing(TileAnim a, int[] colors) {
         for (int i = 0; i < colors.Length; i++) if (colors[i] != Transparent && !Pal(TilePalette(a, i / 64)).AsSpan(1).Contains(colors[i])) return true;
         return false;
      }

      /// <summary> Every frame in a row, index 0 transparent: what ImportFrames takes back. </summary>
      public (string name, int w, int h, byte[] rgba)? ExportFrames() {
         var a = Current; if (a == null || a.Locked) return null;
         int fw = a.Width * 8, w = fw * a.Frames.Count, h = a.Height * 8;
         var d = new int[w * h];
         for (int i = 0; i < a.Frames.Count; i++) DrawFrame(d, w, i * fw, 0, a, a.Frames[i]);
         var rgba = new byte[w * h * 4];
         for (int i = 0; i < d.Length; i++) { rgba[i * 4] = (byte)(d[i] >> 16); rgba[i * 4 + 1] = (byte)(d[i] >> 8); rgba[i * 4 + 2] = (byte)d[i]; rgba[i * 4 + 3] = (byte)(d[i] >> 24); }
         return ($"animazione_{bank}.{mapNum}_{a.FirstTile:X3}_{a.Frames.Count}x", w, h, rgba);
      }

      #endregion

      #region Colours the palettes lack

      private static HashSet<int> UsedByFrames(IEnumerable<TileAnim> anims, int slot, Func<TileAnim, int, int> paletteOf) {
         var used = new HashSet<int>();
         foreach (var a in anims.Where(a => !a.Locked)) for (int k = 0; k < a.TileCount; k++) {
            if (paletteOf(a, k) != slot) continue;
            foreach (var f in a.Frames.Distinct()) for (int b = k * 32; b < k * 32 + 32; b++) { used.Add(f.Data[b] & 15); used.Add(f.Data[b] >> 4); }
         }
         used.Remove(0);
         return used;
      }
      private HashSet<int> UsedByFrames(IEnumerable<TileAnim> anims, int slot) => UsedByFrames(anims, slot, TilePalette);

      /// <summary> Places of a palette no block and no animation draws with, in any map that sees it. </summary>
      private List<int> FreeColors(int slot) {
         var first = limits.FirstSlot(group);
         if (slot < first || slot >= first + limits.MaxPals(group) || (group == G.P && !ex.Share.Valid)) return new();   // the other tileset's palette
         var used = UsedByFrames(work.SelectMany(w => w.Anims), slot);
         if (group == G.P) used.UnionWith(ex.PrimaryUsedIdx(slot));
         else foreach (var gi in ex.Groups) if (gi.UsedIdx.TryGetValue(slot, out var u)) used.UnionWith(u);
         return Enumerable.Range(1, 15).Where(i => !used.Contains(i) && !Work.Colors.ContainsKey((slot, i))).ToList();
      }

      // colours of the imported pictures: palette -> colour -> pixels
      private Dictionary<int, Dictionary<int, int>> PictureColors(TileAnim a) {
         var result = new Dictionary<int, Dictionary<int, int>>();
         foreach (var f in a.Frames.Distinct().Where(f => f.Colors != null)) for (int i = 0; i < f.Colors.Length; i++) {
            if (f.Colors[i] == Transparent) continue;
            var slot = TilePalette(a, i / 64);
            if (!result.TryGetValue(slot, out var colors)) result[slot] = colors = new();
            colors[f.Colors[i]] = colors.TryGetValue(f.Colors[i], out var n) ? n + 1 : 1;
         }
         return result;
      }

      private void RenderColorCost(TileAnim a, List<NoteVM> notes) {
         var colors = PictureColors(a);
         int missing = 0, total = 0, room = 0; double worst = 0;
         foreach (var (slot, list) in colors) {
            var lost = list.Keys.Where(c => !Pal(slot).AsSpan(1).Contains(c)).ToList();
            total += list.Count; missing += lost.Count;
            if (lost.Count == 0) continue;
            worst = Math.Max(worst, lost.Max(c => Nearest(Pal(slot), c).cost));
            room += Math.Min(lost.Count, FreeColors(slot).Count);
         }
         if (missing == 0) { if (total > 0) notes.Add(new NoteVM { Text = $"Le immagini importate usano {total} colori, tutti già nelle palette.", Kind = "ok" }); return; }
         var where = colors.Count == 1 ? $"nella palette {colors.Keys.First()}" : "nelle palette di questi blocchi";
         notes.Add(new NoteVM { Kind = CostLevel(worst) >= 2 ? "warn" : "faint", Text = $"{missing} dei {total} colori importati non ci sono {where}: al loro posto ho messo i più simili ({CostLabel(worst)})." +
            (room > 0 ? "" : " Non ci sono posti liberi per aggiungerli. Se serve una palette adatta, importa prima il fotogramma 1 come blocco con Tileset Studio, poi anima quel blocco.") });
         if (room > 0) AddColorsLabel = (room == 1 ? "Aggiungi 1 colore" : $"Aggiungi {room} colori") + $" nei posti liberi {(colors.Count == 1 ? $"della palette {colors.Keys.First()}" : "delle palette")}" + (group == G.P ? $" (primario, {Maps(Users(G.P))})" : "");
      }

      /// <summary> Puts the colours that matter most in the free places of the palettes, then matches the pictures again. </summary>
      private void AddColors() {
         if (!HasFrames) return;
         var a = Current;
         Change(() => {
            foreach (var (slot, list) in PictureColors(a)) {
               foreach (var place in FreeColors(slot)) {
                  var pal = Pal(slot);
                  var next = list.Where(c => !pal.AsSpan(1).Contains(c.Key)).Select(c => (color: c.Key, gain: c.Value * Nearest(pal, c.Key).cost)).OrderByDescending(c => c.gain).FirstOrDefault();
                  if (next.gain <= 0) break;
                  Work.Colors[(slot, place)] = next.color;
                  ReadPalettes();
               }
            }
            var again = a.Frames.Distinct().Where(f => f.Colors != null).ToDictionary(f => f, f => Match(f.Colors, a));
            for (int i = 0; i < a.Frames.Count; i++) if (again.TryGetValue(a.Frames[i], out var m)) a.Frames[i] = m;
            if (again.Count > 0) FirstChanged(a);
         });
      }

      #endregion
   }
}
