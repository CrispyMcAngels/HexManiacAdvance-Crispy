using HavenSoft.HexManiac.Core.Models;
using HavenSoft.HexManiac.Core.Models.Map;
using HavenSoft.HexManiac.Core.Models.TilesetStudio;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy tileset animations, editor tab: what is drawn (blocks and map with the tiles moving) and how a new animation starts.
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public partial class TilesetAnimViewModel {
      private const int BlockColumns = 8, TileColumns = 16, ScreenWidth = 15, ScreenHeight = 10;   // the preview is as big as the screen of the console

      // worked out again after every change
      private readonly Dictionary<(int g, int slot), int[]> edited = new();                  // blocks that change, with their new entries
      private readonly Dictionary<int, (TileAnim anim, int offset)> animAt = new();          // tile number -> animation writing it
      private readonly Dictionary<int, int> tileHome = new();                                // tile number -> palette most blocks draw it with
      private readonly Dictionary<TileAnim, List<(int g, int slot)>> blocksOf = new();       // blocks drawn with the tiles of an animation
      private readonly HashSet<TileAnim> manyPalettes = new();
      private readonly int[][] colors = new int[16][], argb = new int[16][];

      private int mapWidth, mapHeight; private int[] cells = Array.Empty<int>();

      private void InitViewCommands() {
         CreateCommand = new StudioCommand(Create);
         PlayCommand = new StudioCommand(() => Playing = !Playing);
         CenterCommand = new StudioCommand(CenterPreview);
      }

      private void ReadPalettes() {
         for (int s = 0; s < 16; s++) {
            colors[s] = (int[])(ex.Pal(s) ?? new int[16]).Clone();
            foreach (var w in work) foreach (var ((slot, index), c) in w.Colors) if (slot == s) colors[s][index] = c;
            argb[s] = colors[s].Select(c => GbaToArgb(c)).ToArray();
         }
      }
      private int[] Pal(int slot) => colors[slot];

      private IEnumerable<int[]> AllBlocks() => G.Both.SelectMany(g => Enumerable.Range(0, ex.Groups[g].Blocks.Count).Select(s => BlockWords(g, s)));
      private int[] BlockWords(int g, int slot) => edited.TryGetValue((g, slot), out var w) ? w : ex.Groups[g].Blocks[slot].Words;

      private void Rebuild() {
         if (ex == null) return;
         ReadPalettes();
         edited.Clear(); animAt.Clear(); tileHome.Clear(); blocksOf.Clear(); manyPalettes.Clear();
         foreach (var g in G.Both) foreach (var a in work[g].Anims) {
            for (int k = 0; k < a.TileCount; k++) animAt[a.FirstTile + k] = (a, k);
            foreach (var ((slot, word), value) in a.Words) {
               if (!edited.TryGetValue((g, slot), out var w)) edited[(g, slot)] = w = (int[])ex.Groups[g].Blocks[slot].Words.Clone();
               w[word] = value;
            }
         }
         var homes = new Dictionary<int, Dictionary<int, int>>();
         foreach (var g in G.Both) for (int s = 0; s < ex.Groups[g].Blocks.Count; s++) foreach (var w in BlockWords(g, s)) {
            var tile = w & 0x3FF;
            if (!homes.TryGetValue(tile, out var count)) homes[tile] = count = new();
            count[w >> 12] = count.TryGetValue(w >> 12, out var n) ? n + 1 : 1;
            if (!animAt.TryGetValue(tile, out var at)) continue;
            if (!blocksOf.TryGetValue(at.anim, out var list)) blocksOf[at.anim] = list = new();
            if (list.Count == 0 || list[^1] != (g, s)) list.Add((g, s));
            if (count.Count > 1) manyPalettes.Add(at.anim);
         }
         foreach (var (tile, count) in homes) tileHome[tile] = count.OrderByDescending(c => c.Value).First().Key;
         sheetPixels = null; lastState = null;
         RenderHeader(); RenderCards(); RenderFrames(); RenderSheet(); DrawMoving();
      }

      /// <summary> The palette a tile of an animation is shown with: the one its blocks use. </summary>
      private int TilePalette(TileAnim a, int k) {
         if (tileHome.TryGetValue(a.FirstTile + k, out var home)) return home;
         var near = Enumerable.Range(0, a.TileCount).Where(i => tileHome.ContainsKey(a.FirstTile + i)).Select(i => tileHome[a.FirstTile + i]).GroupBy(p => p).OrderByDescending(p => p.Count()).FirstOrDefault();
         return near?.Key ?? (a.Palette >= 0 ? a.Palette : a.FirstTile < limits.PrimaryTiles ? 0 : limits.PrimaryPals);
      }

      // how to show the tiles, from how the blocks put them together: a sheet, or squares of four one after the other
      private void Arrange(TileAnim a) {
         a.Width = GuessWidth(a); a.InBlocks = false;
         if (a.Width != 2 || a.TileCount <= 8) return;
         var squares = (a.TileCount + 3) / 4;
         a.InBlocks = true; a.Width = Math.Min(8, Math.Max(1, (int)Math.Ceiling(Math.Sqrt(squares)))) * 2;
      }
      private int GuessWidth(TileAnim a) {
         var votes = new Dictionary<int, int>();
         foreach (var w in AllBlocks()) for (int layer = 0; layer < 8; layer += 4) for (int side = 0; side < 2; side++) {
            int top = w[layer + side], bottom = w[layer + side + 2], t = (top & 0x3FF) - a.FirstTile, b = (bottom & 0x3FF) - a.FirstTile;
            if (((top | bottom) & 0xC00) != 0 || t < 0 || b < 0 || t >= a.TileCount || b >= a.TileCount || b <= t || b - t > 32) continue;
            votes[b - t] = votes.TryGetValue(b - t, out var n) ? n + 1 : 1;
         }
         if (votes.Count > 0) return votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key).First().Key;
         return a.TileCount <= 8 && a.TileCount % 2 == 0 ? 2 : a.TileCount >= 32 ? 16 : Math.Min(4, Math.Max(1, a.TileCount));
      }

      #region Drawing

      private static int FrameIndex(TileAnim a, int tick) {
         var step = (int)Math.Floor((tick - a.Phase) / (double)a.Ticks) % a.Frames.Count;
         return step < 0 ? step + a.Frames.Count : step;
      }

      private void DrawWord(int[] d, int width, int ox, int oy, int word, int tick) {
         int tile = word & 0x3FF, hf = (word >> 10) & 1, vf = (word >> 11) & 1;
         var pal = argb[word >> 12];
         if (animAt.TryGetValue(tile, out var at) && !at.anim.Locked && at.anim.Frames.Count > 0) {
            var f = at.anim.Frames[FrameIndex(at.anim, tick)];
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) { var p = f.Pixel(at.offset, hf == 1 ? 7 - x : x, vf == 1 ? 7 - y : y); if (p != 0) d[(oy + y) * width + ox + x] = pal[p]; }
            return;
         }
         var t = ex.Tile(tile); if (t == null) return;
         for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) { var p = t[(vf == 1 ? 7 - y : y) * 8 + (hf == 1 ? 7 - x : x)]; if (p != 0) d[(oy + y) * width + ox + x] = pal[p]; }
      }
      private void DrawBlock(int[] d, int width, int ox, int oy, int g, int slot, int tick) {
         if (slot < 0 || slot >= ex.Groups[g].Blocks.Count) return;
         var words = BlockWords(g, slot);
         for (int j = 0; j < 8; j++) DrawWord(d, width, ox + (j & 1) * 8, oy + (j >> 1 & 1) * 8, words[j], tick);
      }
      private void DrawFrame(int[] d, int width, int ox, int oy, TileAnim a, AnimFrame f) {
         for (int k = 0; k < a.TileCount; k++) {
            var pal = argb[TilePalette(a, k)]; var (cx, cy) = a.Place(k); int tx = ox + cx * 8, ty = oy + cy * 8;
            for (int p = 0; p < 64; p++) { var i = f.Pixel(k, p & 7, p >> 3); if (i != 0) d[(ty + (p >> 3)) * width + tx + (p & 7)] = pal[i]; }
         }
      }

      private StudioBitmap CardThumb(TileAnim a) {
         if (a.Locked || a.Frames.Count == 0) return null;
         int w = a.Width * 8, h = a.Height * 8; var d = new int[w * h];
         DrawFrame(d, w, 0, 0, a, a.Frames[FrameIndex(a, (int)clock)]);
         return StudioBitmap.Fit(w, h, d, 64, 48);
      }

      #endregion

      #region Preview

      private double clock; private bool playing = true; private string lastState;
      private int previewX, previewY; private (double x, double y, int px, int py)? dragging;

      public StudioBitmap PreviewBitmap { get; private set; }
      public StudioBitmap BlocksBitmap { get; private set; }
      public string PreviewText { get; private set; }
      public string BlocksText { get; private set; }
      public ICommand PlayCommand { get; private set; }
      public ICommand CenterCommand { get; private set; }
      public string PlayLabel => playing ? "❚❚ Pausa" : "▶ Riproduci";
      public bool Playing {
         get => playing;
         set { if (playing == value) return; playing = value; NotifyPropertiesChanged(nameof(Playing), nameof(PlayLabel)); if (!playing) { if (Current?.Locked == false) { frame = FrameIndex(Current, (int)clock); RenderFrames(); } DrawMoving(); } }
      }

      /// <summary> Called by the view while it is on screen, with the time that went by. </summary>
      public void Advance(double milliseconds) {
         if (!playing || ex == null) return;
         clock += Math.Min(milliseconds, 250) * 59.7275 / 1000;
         if (clock > 1 << 28) clock = 0;
         DrawMoving();
      }

      private void ShowFrameInPreview() { if (Current == null) return; clock = frame * Current.Ticks + Current.Phase; DrawMoving(); }

      private void ReadMap(ModelArrayElement layout) {
         mapWidth = mapHeight = 0; cells = Array.Empty<int>();
         int w = layout.GetValue("width"), h = layout.GetValue("height"), start = layout.GetAddress(Format.BlockMap);
         if (w <= 0 || h <= 0 || w * h > 0x5000 || start < 0 || start + w * h * 2 > viewPort.Model.Count) return;
         (mapWidth, mapHeight) = (w, h);
         cells = Enumerable.Range(0, w * h).Select(i => AnimRom.U16(viewPort.Model, start + i * 2) & 0x3FF).ToArray();
      }
      private (int g, int slot) Split(int block) => block < limits.PrimaryBlocks ? (G.P, block) : (G.S, block - limits.PrimaryBlocks);

      private HashSet<int> MovingBlocks() {
         var list = Current != null ? (blocksOf.TryGetValue(Current, out var own) ? own : new()) : creating && HasSelection && !fromTiles ? SelectedBlocks().Select(s => (g: group, slot: s)).ToList() : blocksOf.Values.SelectMany(b => b).ToList();
         return list.Select(b => limits.BlockBase(b.g) + b.slot).ToHashSet();
      }

      /// <summary> Moves the preview where most of the animated blocks are. </summary>
      private void CenterPreview() {
         if (ex == null || cells.Length == 0) return;
         var moving = MovingBlocks();
         int vw = Math.Min(ScreenWidth, mapWidth), vh = Math.Min(ScreenHeight, mapHeight), best = 0;
         var sum = new int[(mapWidth + 1) * (mapHeight + 1)];
         for (int y = 0; y < mapHeight; y++) for (int x = 0; x < mapWidth; x++)
            sum[(y + 1) * (mapWidth + 1) + x + 1] = sum[y * (mapWidth + 1) + x + 1] + sum[(y + 1) * (mapWidth + 1) + x] - sum[y * (mapWidth + 1) + x] + (moving.Contains(cells[y * mapWidth + x]) ? 1 : 0);
         for (int y = 0; y + vh <= mapHeight; y++) for (int x = 0; x + vw <= mapWidth; x++) {
            var n = sum[(y + vh) * (mapWidth + 1) + x + vw] - sum[y * (mapWidth + 1) + x + vw] - sum[(y + vh) * (mapWidth + 1) + x] + sum[y * (mapWidth + 1) + x];
            if (n > best) (best, previewX, previewY) = (n, x, y);
         }
         previewX = Math.Max(0, Math.Min(previewX, mapWidth - vw)); previewY = Math.Max(0, Math.Min(previewY, mapHeight - vh));
         lastState = null; DrawMoving();
      }

      public void PreviewMouseDown(double x, double y) => dragging = (x, y, previewX, previewY);
      public void PreviewMouseMove(double x, double y) {
         if (dragging is not var (sx, sy, px, py)) return;
         var nx = Math.Max(0, Math.Min(px - (int)Math.Round((x - sx) / 16), mapWidth - Math.Min(ScreenWidth, mapWidth)));
         var ny = Math.Max(0, Math.Min(py - (int)Math.Round((y - sy) / 16), mapHeight - Math.Min(ScreenHeight, mapHeight)));
         if ((nx, ny) == (previewX, previewY)) return;
         (previewX, previewY) = (nx, ny); lastState = null; DrawMoving();
      }
      public void PreviewMouseUp() => dragging = null;

      // draws again only when some animation goes to another frame
      private void DrawMoving() {
         var tick = (int)clock;
         var state = string.Join(",", animAt.Values.Select(a => a.anim).Distinct().Where(a => !a.Locked && a.Frames.Count > 0).Select(a => FrameIndex(a, tick)));
         if (state == lastState) return;
         var first = lastState == null; lastState = state;
         if (!first) foreach (var card in Cards) card.Thumb = CardThumb(card.Anim);

         int vw = Math.Min(ScreenWidth, mapWidth), vh = Math.Min(ScreenHeight, mapHeight);
         if (cells.Length > 0) {
            var d = new int[vw * vh * 256]; Array.Fill(d, argb[0][0]);
            for (int y = 0; y < vh; y++) for (int x = 0; x < vw; x++) { var (g, slot) = Split(cells[(previewY + y) * mapWidth + previewX + x]); DrawBlock(d, vw * 16, x * 16, y * 16, g, slot, tick); }
            PreviewBitmap = new StudioBitmap { Width = vw * 16, Height = vh * 16, Pixels = d, Scale = 2 };
         }
         var blocks = Current != null && blocksOf.TryGetValue(Current, out var own) ? own : new();
         if (blocks.Count == 0) BlocksBitmap = null;
         else {
            var shown = blocks.Take(40).ToList(); int cols = Math.Min(8, shown.Count), rows = (shown.Count + 7) / 8, w = cols * 18;
            var d = new int[w * rows * 18];
            for (int i = 0; i < shown.Count; i++) DrawBlock(d, w, i % 8 * 18 + 1, i / 8 * 18 + 1, shown[i].g, shown[i].slot, tick);
            BlocksBitmap = new StudioBitmap { Width = w, Height = rows * 18, Pixels = d, Scale = 2, Checker = true };
         }
         if (first) {
            var moving = MovingBlocks(); var count = cells.Count(moving.Contains);
            var what = Current != null ? "questa animazione" : creating && HasSelection && !fromTiles ? "i blocchi scelti" : "le animazioni";
            PreviewText = cells.Length == 0 ? "La mappa non si legge." : count == 0 ? $"Nessuna casella della mappa {bank}.{mapNum} usa {what}." : $"{count} {(count == 1 ? "casella" : "caselle")} della mappa {bank}.{mapNum} {(count == 1 ? "usa" : "usano")} {what}. Trascina per spostarti.";
            BlocksText = Current == null ? "" : blocks.Count == 0 ? "Nessun blocco di questa mappa usa queste tile." : $"Blocchi che si muovono: {blocks.Count}" + (blocks.Count > 40 ? " (i primi 40)" : "");
            NotifyPropertiesChanged(nameof(PreviewText), nameof(BlocksText));
         }
         NotifyPropertiesChanged(nameof(PreviewBitmap), nameof(BlocksBitmap));
      }

      #endregion

      #region New animation

      private bool fromTiles, layerTop, selecting; private int selA = -1, selB = -1;   // cells of the sheet: block slots or tiles, from corner to corner
      private int[] sheetPixels; private int sheetWidth, sheetHeight;
      private int createPalette = -1;

      public bool Creating => creating && CanEdit;
      public bool FromBlocks { get => !fromTiles; set { if (value) SetSource(false); } }
      public bool FromTiles { get => fromTiles; set { if (value) SetSource(true); } }
      private void SetSource(bool tiles) { if (fromTiles == tiles) return; fromTiles = tiles; ClearSelection(); sheetPixels = null; RenderSheet(); }
      public bool LayerTop { get => layerTop; set { if (layerTop == value) return; layerTop = value; RenderSheet(); } }
      public bool LayerBottom { get => !layerTop; set => LayerTop = !value; }
      public List<NamedOption> CreatePalettes { get; private set; } = new();
      public NamedOption CreatePalette {
         get => CreatePalettes.Find(o => o.Id == createPalette);
         set { if (value == null || value.Id == createPalette) return; createPalette = value.Id; RenderSheet(); }
      }
      public StudioBitmap SheetBitmap { get; private set; }
      public string CreateInfo { get; private set; }
      public string CreateProblem { get; private set; }
      public bool CanCreate { get; private set; }
      public string SheetTip { get; private set; }
      public ICommand CreateCommand { get; private set; }

      private bool HasSelection => selA >= 0;
      private void ClearSelection() { selA = selB = -1; selecting = false; }
      private int Columns => fromTiles ? TileColumns : BlockColumns;
      private int CellSize => fromTiles ? 8 : 16;
      private int CellCount => fromTiles ? ex.TilesOf(group).Length : ex.Groups[group].Blocks.Count;
      private (int x, int y, int w, int h) SelectionRect() {
         int ax = selA % Columns, ay = selA / Columns, bx = selB % Columns, by = selB / Columns;
         return (Math.Min(ax, bx), Math.Min(ay, by), Math.Abs(ax - bx) + 1, Math.Abs(ay - by) + 1);
      }
      private List<int> SelectedBlocks() {
         var (x, y, w, h) = SelectionRect();
         return Enumerable.Range(0, w * h).Select(i => (y + i / w) * BlockColumns + x + i % w).ToList();
      }

      /// <summary> Opens on the block chosen in the map editor: its animation, or a new one for it. </summary>
      private void OpenBlock(int block) {
         var (g, slot) = Split(block);
         if (slot >= ex.Groups[g].Blocks.Count) return;
         group = g; selected = -1;
         foreach (var w in ex.Groups[g].Blocks[slot].Words) foreach (var ag in new[] { g, 1 - g }) {
            var i = work[ag].Anims.FindIndex(a => (w & 0x3FF) >= a.FirstTile && (w & 0x3FF) < a.FirstTile + a.TileCount);
            if (i >= 0) { (group, selected, creating, frame) = (ag, i, false, 0); return; }
         }
         creating = true; fromTiles = false; selA = selB = slot;
         PickLayer();
      }

      // the layer with something drawn; when both have it, the upper one (the lower is usually just the ground)
      private void PickLayer() {
         if (fromTiles || !HasSelection) return;
         bool Drawn(int layer) => SelectedBlocks().Where(s => s < CellCount).Any(s => Enumerable.Range(layer * 4, 4).Any(j => ex.Tile(BlockWords(group, s)[j] & 0x3FF)?.Any(p => p != 0) == true));
         layerTop = Drawn(1) || !Drawn(0);
      }

      private int CellAt(double x, double y) {
         if (x < 0 || y < 0 || x >= Columns * CellSize) return -1;
         var cell = (int)(y / CellSize) * Columns + (int)(x / CellSize);
         return cell < CellCount ? cell : -1;
      }
      public void SheetMouseDown(double x, double y) {
         var cell = CellAt(x, y); if (cell < 0) return;
         selecting = true; selA = selB = cell; PickLayer(); RenderSheet();
      }
      public void SheetMouseMove(double x, double y) {
         var cell = CellAt(x, y);
         SheetTip = cell < 0 ? null : CellTip(cell);
         if (!selecting || cell < 0 || cell == selB) return;
         selB = cell; PickLayer(); RenderSheet();
      }
      public void SheetMouseUp() { if (!selecting) return; selecting = false; CenterPreview(); }

      private string CellTip(int cell) {
         if (fromTiles) {
            var tile = limits.TileBase(group) + cell;
            return $"Tile 0x{tile:X3}" + (animAt.TryGetValue(tile, out var at) ? $" · già animata ({TilesetAnimWriter.Name(at.anim)})" : ex.Groups.Sum(g => g.TileUse.TryGetValue(tile, out var n) ? n : 0) is var uses && uses == 0 ? " · nessun blocco di questa mappa la usa" : $" · usata {uses} volte nei blocchi");
         }
         var moving = BlockWords(group, cell).Select(w => animAt.TryGetValue(w & 0x3FF, out var at) ? at.anim : null).FirstOrDefault(a => a != null);
         return $"Blocco 0x{limits.BlockBase(group) + cell:X3}" + (moving != null ? $" · già animato ({TilesetAnimWriter.Name(moving)})" : "");
      }

      private void RenderSheet() {
         if (Creating) {
            if (sheetPixels == null) {
               sheetWidth = Columns * CellSize; sheetHeight = Math.Max(1, (CellCount + Columns - 1) / Columns) * CellSize;
               sheetPixels = new int[sheetWidth * sheetHeight];
               for (int i = 0; i < CellCount; i++) {
                  int x = i % Columns * CellSize, y = i / Columns * CellSize, tile = limits.TileBase(group) + i;
                  if (fromTiles) DrawWord(sheetPixels, sheetWidth, x, y, tile | (tileHome.TryGetValue(tile, out var home) ? home : limits.FirstSlot(group)) << 12, 0);
                  else DrawBlock(sheetPixels, sheetWidth, x, y, group, i, 0);
               }
            }
            var bmp = new StudioBitmap { Width = sheetWidth, Height = sheetHeight, Pixels = sheetPixels, Scale = 3, Checker = true };
            StudioOverlay Box(int cell, OverlayKind kind, int color, double thickness = 1) => new() { Kind = kind, X = cell % Columns * CellSize, Y = cell / Columns * CellSize, W = CellSize, H = CellSize, Color = color, Thickness = thickness };
            for (int i = 0; i < CellCount; i++) {
               var moving = fromTiles ? animAt.ContainsKey(limits.TileBase(group) + i) : BlockWords(group, i).Any(w => animAt.ContainsKey(w & 0x3FF));
               if (moving) { bmp.Overlays.Add(Box(i, OverlayKind.Fill, 0x304CC38A)); bmp.Overlays.Add(Box(i, OverlayKind.Stroke, unchecked((int)0xB04CC38A))); }
            }
            if (HasSelection) {
               if (fromTiles) for (int i = Math.Min(selA, selB); i <= Math.Max(selA, selB); i++) bmp.Overlays.Add(Box(i, OverlayKind.Fill, 0x70FFB020));
               else { var (x, y, w, h) = SelectionRect(); bmp.Overlays.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = x * 16, Y = y * 16, W = w * 16, H = h * 16, Color = unchecked((int)0xFFFFB020), Thickness = 3 }); }
            }
            SheetBitmap = bmp;
            var (anim, info, problem) = Plan();
            CanCreate = anim != null; CreateInfo = info; CreateProblem = problem;
            if (CreatePalettes.Count == 0) CreatePalettes = new[] { new NamedOption { Id = -1, Name = "quella del blocco" } }.Concat(Enumerable.Range(0, limits.TotalPals).Select(s => new NamedOption { Id = s, Name = $"palette {s}" })).ToList();
         }
         NotifyPropertiesChanged(nameof(Creating), nameof(FromBlocks), nameof(FromTiles), nameof(LayerTop), nameof(LayerBottom), nameof(CreatePalettes), nameof(CreatePalette), nameof(SheetBitmap), nameof(CreateInfo), nameof(CreateProblem), nameof(CanCreate));
      }

      private void Create() {
         if (!Creating) return;
         var (anim, _, problem) = Plan();
         if (anim == null) { RaiseError(problem ?? "Scegli prima i blocchi da animare."); return; }
         Change(() => { Work.Anims.Add(anim); selected = Work.Anims.Count - 1; creating = false; frame = 0; ClearSelection(); });
         CenterPreview();
         RaiseMessage("Animazione creata col suo primo fotogramma. Ora importa i PNG degli altri, oppure duplica e disegna.");
      }

      /// <summary> The animation the selection would make, or why it can't. </summary>
      private (TileAnim anim, string info, string problem) Plan() {
         if (!HasSelection) return (null, fromTiles ? "Trascina sulle tile da animare: si muoveranno in tutti i blocchi che le usano." : "Clicca il blocco da animare, o trascina per prenderne più di uno. Quelli verdi si muovono già.", null);
         return fromTiles ? PlanTiles() : PlanBlocks();
      }

      private (TileAnim, string, string) PlanTiles() {
         int first = limits.TileBase(group) + Math.Min(selA, selB), count = Math.Abs(selA - selB) + 1;
         if (first == 0) return (null, null, "La tile 0 è quella vuota, usata ovunque: non si può animare.");
         if (Enumerable.Range(first, count).FirstOrDefault(animAt.ContainsKey, -1) is var busy && busy >= 0) return (null, null, $"La tile 0x{busy:X3} fa già parte di {TilesetAnimWriter.Name(animAt[busy].anim)}: apri quella dall'elenco.");
         var data = new byte[count * 32];
         for (int k = 0; k < count; k++) if (ex.Tile(first + k) is byte[] t) Array.Copy(StudioExisting.Pack(t), 0, data, k * 32, 32);
         var a = new TileAnim { FirstTile = first, TileCount = count, Frames = { new AnimFrame { Data = data } } };
         Arrange(a);
         var blocks = G.Both.Sum(g => Enumerable.Range(0, ex.Groups[g].Blocks.Count).Count(s => BlockWords(g, s).Any(w => (w & 0x3FF) >= first && (w & 0x3FF) < first + count)));
         return (a, $"{count} tile al loro posto (0x{first:X3}–0x{first + count - 1:X3}): si muoveranno tutti i {blocks} blocchi che le usano" + (group == G.P && ex.Share.Valid && ex.Share.Layouts > 1 ? ", in ogni mappa con questo primario." : "."), null);
      }

      private (TileAnim, string, string) PlanBlocks() {
         var (_, _, w, h) = SelectionRect();
         var blocks = SelectedBlocks();
         if (blocks.Any(s => s >= CellCount)) return (null, null, "La selezione esce dai blocchi del tileset.");
         int columns = w * 2, need = w * h * 4, layer = layerTop ? 4 : 0;
         // entry of a block -> place in the picture
         var entries = new List<(int slot, int word, int at)>();
         for (int i = 0; i < blocks.Count; i++) for (int q = 0; q < 4; q++) entries.Add((blocks[i], layer + q, (i / w * 2 + q / 2) * columns + i % w * 2 + q % 2));
         var busy = entries.Select(e => BlockWords(group, e.slot)[e.word] & 0x3FF).FirstOrDefault(animAt.ContainsKey, -1);
         if (busy >= 0) return (null, null, $"Su questo layer c'è già {TilesetAnimWriter.Name(animAt[busy].anim)}: apri quella dall'elenco, oppure scegli l'altro layer.");

         bool Drawn(int word) => ex.Tile(word & 0x3FF)?.Any(p => p != 0) == true;
         int? Common(IEnumerable<int> words) => words.Where(Drawn).GroupBy(x => x >> 12).OrderByDescending(x => x.Count()).FirstOrDefault()?.Key;
         var usual = Common(entries.Select(e => BlockWords(group, e.slot)[e.word])) ?? Common(blocks.SelectMany(s => BlockWords(group, s))) ?? limits.FirstSlot(group);
         var pals = new int[need]; var picture = new int[need * 64]; var data = new byte[need * 32]; var empty = true;
         foreach (var (slot, word, at) in entries) {
            var value = BlockWords(group, slot)[word]; var own = Drawn(value) ? value >> 12 : usual;
            pals[at] = createPalette >= 0 ? createPalette : own;
            var t = ex.Tile(value & 0x3FF); if (t == null) continue;
            if ((value & 0xC00) != 0) t = Flip(t, (value >> 10) & 3);
            for (int p = 0; p < 64; p++) {
               if (t[p] == 0) continue;
               empty = false;
               var index = pals[at] == own ? t[p] : Nearest(Pal(pals[at]), Pal(own)[t[p]]).index;
               data[at * 32 + (p >> 1)] |= (byte)(index << ((p & 1) * 4));
            }
         }

         // tiles nobody else draws with
         var moving = entries.Select(e => (e.slot, e.word)).ToHashSet();
         if (group == G.P && !ex.Share.Valid) return (null, null, "Non riesco a capire quali mappe usano questo primario: non so quali tile sono libere.");
         var used = new HashSet<int>(ex.AnimatedTiles);
         foreach (var t in animAt.Keys) used.Add(t);
         foreach (var g in G.Both) for (int s = 0; s < ex.Groups[g].Blocks.Count; s++) { var words = BlockWords(g, s); for (int j = 0; j < 8; j++) if (g != group || !moving.Contains((s, j))) used.Add(words[j] & 0x3FF); }
         if (group == G.P) { used.Add(0); used.UnionWith(ex.Share.Tiles); }
         int from = limits.TileBase(group), to = from + limits.UsableTiles(group);
         int start = -1, room = 0, longest = 0;
         for (int t = from; t < to;) {
            if (used.Contains(t)) { t++; continue; }
            var end = t; while (end < to && !used.Contains(end)) end++;
            longest = Math.Max(longest, end - t);
            if (end - t >= need && (start < 0 || end - t < room)) (start, room) = (t, end - t);
            t = end;
         }
         var a = new TileAnim { TileCount = need, Width = columns, Palette = pals[0], SetStill = true, Frames = { new AnimFrame { Data = data } } };
         var name = blocks.Count == 1 ? "Questo blocco" : $"Questi {blocks.Count} blocchi";
         var layerName = layerTop ? "superiore" : "inferiore";
         var note = empty ? $" Sul layer {layerName} non c'è ancora niente: il primo fotogramma parte trasparente." : "";
         // already in a row and only theirs: nothing to move
         var here = BlockWords(group, entries[0].slot)[entries[0].word] & 0x3FF;
         if (createPalette < 0 && !empty && here >= from && here + need <= to && entries.All(e => BlockWords(group, e.slot)[e.word] is var v && (v & 0xFFF) == here + e.at && !used.Contains(v & 0x3FF))) {
            a.FirstTile = here; a.SetStill = false;
            return (a, $"{name}, layer {layerName}: {need} tile, già in fila e usate solo qui. Non ne servono altre.", null);
         }
         if (start < 0) return (null, null, $"Servono {need} tile libere in fila, la fila più lunga ne ha {longest}. Anima meno blocchi, oppure usa «Dalle tile» per animare quelle che ci sono già.");
         a.FirstTile = start;
         foreach (var (slot, word, at) in entries) a.Words[(slot, word)] = start + at | pals[at] << 12;
         return (a, $"{name}, layer {layerName}: {need} tile nuove tutte per {(blocks.Count == 1 ? "lui" : "loro")} (0x{start:X3}–0x{start + need - 1:X3}), gli altri blocchi restano fermi. Un fotogramma è {columns * 8}×{h * 16} px.{note}", null);
      }

      #endregion
   }
}
