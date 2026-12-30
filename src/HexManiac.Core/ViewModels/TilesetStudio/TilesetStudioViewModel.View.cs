using HavenSoft.HexManiac.Core.Models.TilesetStudio;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy Tileset Studio: the preview (result / original / palette map / differences / blocks) and the "Generato" sheet.
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public partial class TilesetStudioViewModel {
      private const int White = unchecked((int)0xFFFFFFFF), Black = unchecked((int)0xFF000000);
      private static int A(int argb, double alpha) => ((int)Math.Round(alpha * 255) << 24) | (argb & 0xFFFFFF);
      private static int C(string hex, double alpha = 1) => A(Argb(hex), alpha);
      private static string FlipText(int f) => f == 0 ? "" : f == 1 ? " · flip H" : f == 2 ? " · flip V" : " · flip H+V";
      private int Tgt(StudioImage img) => img.Target;

      private void InitViewCommands() {
         ZoomInCommand = new StudioCommand(() => { zoom = Math.Min(12, (zoom == 0 ? viewZoom : zoom) + 1); RenderViewer(); });
         ZoomOutCommand = new StudioCommand(() => { zoom = Math.Max(1, (zoom == 0 ? viewZoom : zoom) - 1); RenderViewer(); });
         ZoomAutoCommand = new StudioCommand(() => { zoom = 0; RenderViewer(); });
         PlaceAutoCommand = new StudioCommand(() => { var im = PlaceTargetObj(); if (im == null) return; im.Img.Place = null; Recompute(); });
      }

      #region Viewer state

      public StudioBitmap ViewerBitmap { get; private set; }
      public string ViewerTitle { get; private set; } = "Anteprima";
      public List<LegendVM> ViewerLegend { get; private set; } = new();
      public bool HasView => ViewerBitmap != null;
      public bool ShowEmptyHint => ViewerBitmap == null;
      public string EmptyHint => images.Count == 0 ? "Trascina qui dei PNG (o usa \"Aggiungi immagini…\"): ogni immagine diventa tile, palette e blocchi." : "Scegli un'immagine a sinistra.";
      public string ZoomLabel { get; private set; } = "";
      public ICommand ZoomInCommand { get; private set; }
      public ICommand ZoomOutCommand { get; private set; }
      public ICommand ZoomAutoCommand { get; private set; }
      public bool IsPicking => picking >= 0;
      public bool IsPainting => view == "blocks" || view == "edit";

      private string viewerTip;
      public string ViewerTip { get => viewerTip; private set { if (viewerTip == value) return; viewerTip = value; NotifyPropertyChanged(); } }

      public bool ViewResult { get => view == "result"; set { if (value) SetView("result"); } }
      public bool ViewOrig { get => view == "orig"; set { if (value) SetView("orig"); } }
      public bool ViewMap { get => view == "map"; set { if (value) SetView("map"); } }
      public bool ViewDiff { get => view == "diff"; set { if (value) SetView("diff"); } }
      public bool ViewBlocks { get => view == "blocks"; set { if (value) SetView("blocks"); } }
      public bool ViewCompare { get => view == "compare"; set { if (value) SetView("compare"); } }
      private void SetView(string v) {
         if (view == v) return;
         view = v;
         if (v != "orig") picking = -1;
         stroking = false;
         RenderViewer();
         undo.RaiseCanExecuteChanged(); redo.RaiseCanExecuteChanged();
      }

      public bool Grid { get => grid; set { if (grid == value) return; grid = value; NotifyPropertyChanged(); RenderViewer(); } }

      private double viewerWidth = 640, viewerHeight = 560;
      /// <summary> The view tells the available room, for the automatic zoom. </summary>
      public void SetViewerSize(double width, double height) {
         if (Math.Abs(width - viewerWidth) < 12 && Math.Abs(height - viewerHeight) < 12) return;
         (viewerWidth, viewerHeight) = (width, height);
         if (zoom == 0) RenderViewer();
      }

      private record LayItem(ImgResult Im, int X, int Y, bool Before = false);
      private List<LayItem> layItems = new();
      private int viewZoom = 1;

      // block tools
      public bool ShowBlockTools { get; private set; }
      public bool BrushBottom { get => brush == "bottom"; set { if (value) SetBrush("bottom"); } }
      public bool BrushTop { get => brush == "top"; set { if (value) SetBrush("top"); } }
      public bool BrushStar { get => brush == "star"; set { if (value) SetBrush("star"); } }
      public bool BrushSkip { get => brush == "skip"; set { if (value) SetBrush("skip"); } }
      private bool skipPaint;   // the first block of a stroke decides: leave out or take back
      private void SetBrush(string b) { brush = b; NotifyPropertiesChanged(nameof(BrushSkip), nameof(BrushBottom), nameof(BrushTop), nameof(BrushStar)); }
      public bool ShowShapeLayout => !addMode;
      public bool ShapeLayout { get => shapeLayout; set { if (shapeLayout == value) return; shapeLayout = value; NotifyPropertyChanged(); Recompute(); } }
      public List<NamedOption> BgOptions { get; private set; } = new();
      private List<(BgRef bg, bool own)> bgRefs = new();
      private int selectedBgIndex;
      public NamedOption SelectedBgOption {
         get => selectedBgIndex >= 0 && selectedBgIndex < BgOptions.Count ? BgOptions[selectedBgIndex] : null;
         set { if (value != null) SelectedBgIndex = BgOptions.IndexOf(value); }
      }
      public int SelectedBgIndex {
         get => selectedBgIndex;
         set {
            if (selectedBgIndex == value || value < 0) return;
            selectedBgIndex = value;
            var img = images.FirstOrDefault(i => i.Id == selected);
            if (img == null) return;
            var pick = value < bgRefs.Count ? bgRefs[value] : (null, false);
            if (pick.own) { ownBg.Add(img.Id); img.Bg = pick.bg; } else ownBg.Remove(img.Id);
            Post(Recompute);
         }
      }
      public bool ShowBgSelect { get; private set; }
      public string BgHint { get; private set; }

      #endregion

      #region Viewer rendering

      private ImgResult CurrentImage() {
         if (result == null || selected == AllId) return null;
         return result.ById.TryGetValue(selected, out var im) ? im : null;
      }

      private int[] ViewData(ImgResult im, ref int changed, bool before = false) {
         if (view == "orig" || view == "edit" || before) return StudioEngine.OrigToArgb(im.Img, im.W, im.H);
         if (view == "blocks") return BlocksWithSkipped(im);
         var r = StudioEngine.RenderResult(result, im);
         if (view != "diff") return r;
         var d = new int[r.Length];
         for (int i = 0; i < r.Length && i < im.Base.Length; i++) {
            var c = im.Base[i];
            var rt = r[i] == 0 ? Transparent : RgbToGba((r[i] >> 16) & 255, (r[i] >> 8) & 255, r[i] & 255);
            if (c == Transparent && rt == Transparent) continue;
            if (c != rt) { d[i] = unchecked((int)0xFFFF28C8); changed++; continue; }
            var (R, Gr, B) = GbaToRgb(c);
            var y = (int)((R * .3 + Gr * .59 + B * .11) * .45 + 30);
            d[i] = Black | (y << 16) | (y << 8) | y;
         }
         return d;
      }

      private void RenderViewer() {
         var all = selected == AllId && result != null && result.Imgs.Count > 0;
         var im = all ? null : CurrentImage();
         var has = all || im != null;
         var legend = new List<LegendVM>();
         ShowBlockTools = has && view == "blocks";
         if (!has) {
            ViewerBitmap = null; ViewerTitle = "Anteprima"; layItems = new(); ZoomLabel = "";
            RenderBlockTools(null);
            RenderEditTools();
            ViewerLegend = legend;
            NotifyViewer();
            return;
         }
         ViewerTitle = all ? "Tutte le immagini" : im.Img.Name;
         RenderBlockTools(all ? null : im);
         var maxW = Math.Max(64, viewerWidth - 24);
         int z, W, H, lab = 0;
         var items = new List<LayItem>();
         var heads = new List<(int y, int g)>();
         if (all) {
            var widest = result.Imgs.Max(i => i.W);
            z = zoom > 0 ? zoom : Math.Max(1, Math.Min(3, (int)(maxW / widest)));
            lab = (int)Math.Ceiling(18.0 / z);
            const int GAP = 16;
            var sumW = result.Imgs.Sum(i => i.W + GAP) - GAP;
            W = Math.Max(widest, Math.Min(sumW, (int)(maxW / z)));
            int y = 0;
            foreach (var g in G.Both) {
               var list = result.Imgs.Where(i => i.Img.Target == g).ToList();
               if (list.Count == 0) continue;
               heads.Add((y, g)); y += lab;
               int x = 0, rowH = 0;
               foreach (var it in list) {
                  if (x > 0 && x + it.W > W) { x = 0; y += rowH + GAP; rowH = 0; }
                  items.Add(new LayItem(it, x, y + lab)); x += it.W + GAP; rowH = Math.Max(rowH, it.H + lab);
               }
               y += rowH + GAP;
            }
            H = Math.Max(1, y - GAP);
         } else if (view == "compare") {   // before and after: side by side or one over the other, whichever shows them bigger
            var availH = Math.Max(160, viewerHeight - 60);
            double side = Math.Min(maxW / (im.W * 2 + 8), availH / im.H), over = Math.Min(maxW / im.W, availH / (im.H * 2 + 8));
            z = zoom > 0 ? zoom : Math.Max(1, Math.Min(8, (int)Math.Max(side, over)));
            items.Add(new LayItem(im, 0, 0, true));
            items.Add(side >= over ? new LayItem(im, im.W + 8, 0) : new LayItem(im, 0, im.H + 8));
            W = side >= over ? im.W * 2 + 8 : im.W; H = side >= over ? im.H : im.H * 2 + 8;
         } else {
            z = zoom > 0 ? zoom : Math.Max(1, Math.Min(8, Math.Min((int)(maxW / im.W), (int)(Math.Max(160, viewerHeight - 60) / im.H))));
            items.Add(new LayItem(im, 0, 0));
            W = im.W; H = im.H;
         }
         viewZoom = z;
         ZoomLabel = (zoom > 0 ? "" : "auto ") + z + "×";
         var px = new int[W * H];
         if (all) Array.Fill(px, unchecked((int)0xFF14111E));
         var ov = new List<StudioOverlay>();
         int changed = 0, conflicts = 0; bool overflow = false;
         var pals = new List<BinRef>();
         var input = Input();
         foreach (var it in items) {
            var data = ViewData(it.Im, ref changed, it.Before);
            conflicts += it.Im.Conflicts; overflow |= it.Im.Overflow.Count > 0;
            foreach (var b in it.Im.PalsUsed) if (!pals.Contains(b)) pals.Add(b);
            for (int y = 0; y < it.Im.H; y++) Array.Copy(data, y * it.Im.W, px, (it.Y + y) * W + it.X, it.Im.W);
            if (view == "map") MapOverlay(ov, input, it.Im, z, it.X, it.Y);
            if (view == "blocks") BlockOverlay(ov, input, it.Im, z, it.X, it.Y);
            if (view == "compare" && it == items[0]) {
               var plan = result.Plans.TryGetValue(it.Im.Id, out var cp) ? cp : null;
               legend.Add(new LegendVM { Text = $"prima ({it.Im.Img.Name} com'è nel file) · dopo ({(plan == null ? it.Im.Ncol : Math.Max(0, plan.Colors - plan.Merges.Count))} colori, {it.Im.PalsUsed.Count} palette)" });
               if (plan != null && plan.Merges.Count > 0) legend.Add(new LegendVM { Text = $"{plan.Merges.Count} colori uniti ad altri molto simili: {plan.MergedPx} pixel cambiati, {CostLabel(plan.MaxD)}", Kind = CostLevel(plan.MaxD) >= 2 ? "warn" : "" });
            }
            if (grid && z >= 2) GridOverlay(ov, it.Im, z, it.X, it.Y);
            if (all) {
               ov.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = it.X, Y = it.Y, W = it.Im.W, H = it.Im.H, Color = A(White, .28), Thickness = 1 });
               var nb = it.Im.Blocks.Count(b => b != null);
               ov.Add(new StudioOverlay { Kind = OverlayKind.Text, X = it.X, Y = it.Y - lab, W = Math.Max(it.Im.W, 200.0 / z), H = lab, Text = $"{it.Im.Img.Name} · {nb} blocchi", FontSize = 12, Bold = true, Center = false, Color = C("#E6E0F5") });
            }
         }
         foreach (var (y, g) in heads) {
            var st = StudioEngine.Stats(input, result, g);
            var tail = result.Add ? $"{st.Colors} colori nuovi" + (st.Pals > 0 ? $" · {st.Pals} palette in più" : "") : $"{st.Pals} palette";
            ov.Add(new StudioOverlay { Kind = OverlayKind.Text, X = 0, Y = y, W = W, H = lab, Text = $"{G.Name(g).ToUpperInvariant()} · {st.Blocks} blocchi {(result.Add ? "nuovi" : "unici")} · {st.Tiles} tile · {tail}", FontSize = 11, Bold = true, Center = false, Color = C("#FFC49A") });
         }
         if (view == "diff") legend.Add(new LegendVM { Dot = "#FF28C8", Text = $"{changed} pixel cambiati rispetto all'immagine convertita in colori GBA" });
         if (view == "map") {
            foreach (var b in pals) {
               var who = result.PerTile ? "" : string.Join(", ", result.Parts.Where(p => p.Bin == b && items.Any(it => it.Im.Id == p.ImageId)).Select(p => StudioEngine.PartName(result, p)));
               legend.Add(new LegendVM { Dot = SlotColor(input, b.G, b.B), Text = "pal " + StudioEngine.SlotLabel(input, b.G, b.B) + (who.Length > 0 ? $" ({who})" : "") });
            }
            if (overflow) legend.Add(new LegendVM { Text = "bordo rosso: tile >15 colori da decidere · giallo: decisione presa · tile diviso in diagonale: 2 layer" });
            legend.Add(new LegendVM { Text = "Passa il mouse su una palette (scheda Palette) per evidenziarla.", Kind = "faint" });
         }
         if (view == "blocks") {
            legend.Add(new LegendVM { Text = "▼ sotto il giocatore · ▲ (blu) sopra il giocatore · numero = blocco in HMA · ★ blocco usabile come sfondo · scuro = vuoto, non esportato · ✕ = non importato" });
            if (all) legend.Add(new LegendVM { Text = "Blocchi con lo stesso numero sono uguali: nel blockset ce n'è uno solo.", Kind = "faint" });
            if (conflicts > 0) legend.Add(new LegendVM { Text = $"rosso: {conflicts} blocchi servirebbero 3 layer (vedi Consigli)", Kind = "bad" });
         }
         if (view == "edit") {
            if (all) legend.Add(new LegendVM { Text = "Per modificare i pixel scegli una singola immagine a sinistra.", Kind = "warn" });
            else legend.Add(new LegendVM { Text = "Clic: disegna · clic destro: prendi il colore · Ctrl+Z / Ctrl+Y: annulla / ripeti i tratti · le modifiche restano qui: \"Salva PNG…\" per tenerle in un file" });
         }
         if (picking >= 0) legend.Insert(0, new LegendVM { Text = "Clicca sul colore da rendere trasparente.", Kind = "warn" });
         layItems = items;
         ViewerBitmap = new StudioBitmap { Width = W, Height = H, Pixels = px, Scale = z, Checker = true, Overlays = ov };
         ViewerLegend = legend;
         RenderEditTools();
         NotifyViewer();
      }

      private void NotifyViewer() => NotifyPropertiesChanged(nameof(ViewerBitmap), nameof(ViewerTitle), nameof(ViewerLegend), nameof(HasView), nameof(ShowEmptyHint), nameof(EmptyHint),
         nameof(ZoomLabel), nameof(IsPicking), nameof(IsPainting), nameof(ShowBlockTools), nameof(ShowShapeLayout), nameof(ShapeLayout),
         nameof(ViewResult), nameof(ViewOrig), nameof(ViewMap), nameof(ViewDiff), nameof(ViewBlocks), nameof(ViewCompare), nameof(ViewEdit), nameof(BrushSkip), nameof(ShowBgLayer), nameof(ImgBgBottom), nameof(ImgBgTop), nameof(BgOptions), nameof(SelectedBgIndex), nameof(SelectedBgOption), nameof(ShowBgSelect), nameof(BgHint));

      private void GridOverlay(List<StudioOverlay> ov, ImgResult im, int z, int ox, int oy) {
         double px = 1.0 / z;
         for (int x = 0; x <= im.Tw; x++) ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = ox + x * 8 - (x == im.Tw ? px : 0), Y = oy, W = px, H = im.H, Color = A(White, x % 2 != 0 ? .13 : .32) });
         for (int y = 0; y <= im.Th; y++) ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = ox, Y = oy + y * 8 - (y == im.Th ? px : 0), W = im.W, H = px, Color = A(White, y % 2 != 0 ? .13 : .32) });
      }

      private void MapOverlay(List<StudioOverlay> ov, StudioInput input, ImgResult im, int z, int ox, int oy) {
         var T = 8 * z;
         var font = Math.Max(9, Math.Min(14, T * 0.42));
         foreach (var cell in im.Seq) {
            if (cell.Empty) continue;
            int x = ox + cell.Tx * 8, y = oy + cell.Ty * 8;
            var bins = cell.Parts.Select(p => p.Bin).ToList();
            if (bins.Count == 0) continue;
            var dim = hlSlot != null && !bins.Any(b => G.Letter(b.G) + b.B == hlSlot);
            var alpha = dim ? .1 : .3;
            if (bins.Count == 1) ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = x, Y = y, W = 8, H = 8, Color = C(SlotColor(input, bins[0].G, bins[0].B), alpha) });
            else {
               ov.Add(new StudioOverlay { Kind = OverlayKind.TriangleTopLeft, X = x, Y = y, W = 8, H = 8, Color = C(SlotColor(input, bins[0].G, bins[0].B), alpha) });
               ov.Add(new StudioOverlay { Kind = OverlayKind.TriangleBottomRight, X = x, Y = y, W = 8, H = 8, Color = C(SlotColor(input, bins[1].G, bins[1].B), alpha) });
            }
            if (dim) ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = x, Y = y, W = 8, H = 8, Color = A(Black, .6) });
            if (T >= 16 && !dim) ov.Add(new StudioOverlay { Kind = OverlayKind.Text, X = x, Y = y, W = 8, H = 8, Text = string.Join("/", bins.Select(b => StudioEngine.SlotLabel(input, b.G, b.B))), FontSize = font, Bold = true, Color = White });
            if (cell.Ov != OverflowMode.None) ov.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = x, Y = y, W = 8, H = 8, Thickness = 2, Color = C(cell.Ov == OverflowMode.Auto ? "#FF3B3B" : "#FFD400") });
         }
      }

      private void BlockOverlay(List<StudioOverlay> ov, StudioInput input, ImgResult im, int z, int ox, int oy) {
         var B = 16 * z;
         var modes = im.Img.BlockModes;
         for (int by = 0; by < im.Bh; by++) for (int bx = 0; bx < im.Bw; bx++) {
            var b = im.Blocks[by * im.Bw + bx];
            int x = ox + bx * 16, y = oy + by * 16;
            if (im.Img.Skip.Contains((bx, by))) { SkipOverlay(ov, x, y, z); continue; }
            var mode = modes.TryGetValue((bx, by), out var m) ? m : BlockMode.Bottom;
            if (b == null) { ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = x, Y = y, W = 16, H = 16, Color = A(Black, .35) }); continue; }
            if (mode == BlockMode.Top) ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = x, Y = y, W = 16, H = 16, Color = C("#5096FF", .18) });
            if (b.Conflict != null || b.Ref == null) ov.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = x, Y = y, W = 16, H = 16, Thickness = 2, Color = C("#FF3B3B") });
            if (B >= 32) {
               var label = b.Ref != null ? StudioEngine.BlockNum(input, b.Ref.Value).ToString("X3") : " — ";
               double m2 = 2.0 / z;
               ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = x + m2, Y = y + m2, W = 16 * .62, H = 16 * .3, Color = A(Black, .65) });
               ov.Add(new StudioOverlay { Kind = OverlayKind.Text, X = x + m2, Y = y + m2, W = 16 * .62, H = 16 * .3, Text = (mode == BlockMode.Top ? "▲" : "▼") + label, FontSize = Math.Max(9, Math.Min(13, B * .22)), Bold = true, Shadow = false, Color = White });
            }
         }
         foreach (var c in bgCands) if (c.imageId == im.Id)
            ov.Add(new StudioOverlay { Kind = OverlayKind.Text, X = ox + c.bx * 16 + 9.6, Y = oy + c.by * 16 + 9.6, W = 6.4, H = 6.4, Text = "★", FontSize = Math.Max(10, B * .3), Bold = true, Color = C("#FFD400") });
      }

      private List<(BgRef r, string label, int target)> BgOptionsFor(StudioImage img) {
         var opts = new List<(BgRef r, string label, int target)>();
         foreach (var c in bgCands) {
            var o = images.FirstOrDefault(i => i.Id == c.imageId);
            if (o != null) opts.Add((new BgRef(false, 0, c.imageId, c.bx, c.by, Top: img?.Bg?.Top ?? commonBgTop), $"★ {o.Name} ({c.bx},{c.by})", Tgt(o)));
         }
         foreach (var o in images) if (o.W <= 16 && o.H <= 16 && !opts.Any(p => !p.r.Existing && p.r.ImageId == o.Id && p.r.Bx == 0 && p.r.By == 0)) opts.Add((new BgRef(false, 0, o.Id, 0, 0, Top: img?.Bg?.Top ?? commonBgTop), o.Name, Tgt(o)));
         if (img.Bg != null && img.Bg.Existing && ownBg.Contains(img.Id)) opts.Insert(0, (img.Bg, "blocco esistente " + Hex3(limits.BlockBase(img.Bg.Group) + img.Bg.Slot), img.Bg.Group));
         return opts.Where(o => o.target == G.P || o.target == Tgt(img)).ToList();
      }

      private void RenderBlockTools(ImgResult im) {
         var options = new List<NamedOption>();
         bgRefs = new();
         var sel = 0;
         void Option(string label, BgRef bg, bool own) { options.Add(new NamedOption { Id = options.Count, Name = label }); bgRefs.Add((bg, own)); }
         if (im != null) {
            var img = im.Img;
            var own = ownBg.Contains(img.Id);
            if (commonBg != null) Option($"sfondo comune ({BgName(commonBg)})", commonBg, false);
            Option("nessuno", null, commonBg != null);
            if (own && img.Bg == null) sel = options.Count - 1;
            var opts = BgOptionsFor(img);
            foreach (var o in opts) {
               Option(o.label, o.r, true);
               if (own && img.Bg != null && (o.r.Existing ? img.Bg.Existing && img.Bg.Slot == o.r.Slot && img.Bg.Group == o.r.Group : !img.Bg.Existing && img.Bg.ImageId == o.r.ImageId && img.Bg.Bx == o.r.Bx && img.Bg.By == o.r.By)) sel = options.Count - 1;
            }
            BgHint = opts.Count > 0 || commonBg != null ? null : "Per uno sfondo: \"Sfondo comune\" a sinistra, oppure segna un blocco con ★.";
         } else { Option("nessuno", null, false); BgHint = "Scegli una singola immagine per impostarne lo sfondo."; }
         ShowBgSelect = im != null;
         ShowBgLayer = im?.Img.Bg != null;
         // keep the same list when nothing changed: a new ItemsSource makes the ComboBox drop its selection
         if (!BgOptions.Select(o => o.Name).SequenceEqual(options.Select(o => o.Name))) { selectedBgIndex = -1; BgOptions = options; NotifyPropertyChanged(nameof(BgOptions)); }
         selectedBgIndex = sel;
      }

      #endregion

      #region Viewer mouse

      private (ImgResult im, int px, int py)? Hit(double x, double y) {
         int sx = (int)Math.Floor(x), sy = (int)Math.Floor(y);
         foreach (var it in layItems) {
            int px = sx - it.X, py = sy - it.Y;
            if (px >= 0 && py >= 0 && px < it.Im.W && py < it.Im.H) return (it.Im, px, py);
         }
         return null;
      }

      /// <summary> Coordinates in pixels of the GBA picture (the view divides by the zoom). </summary>
      public void ViewerMouseMove(double x, double y) {
         if (picking >= 0) { ViewerTip = "Clicca sul colore da rendere trasparente"; return; }
         if (view == "edit") { EditMouseMove(x, y); return; }
         var h = Hit(x, y);
         if (h == null || result == null) { ViewerTip = null; return; }
         var (im, px, py) = h.Value;
         var input = Input();
         var who = selected == AllId ? im.Img.Name + "\n" : "";
         if (view == "blocks") {
            int bx = px >> 4, by = py >> 4;
            if (bx >= im.Bw || by >= im.Bh) { ViewerTip = null; return; }
            if (painting && brush != "star") PaintBlock(im, bx, by);
            var b = im.Blocks[by * im.Bw + bx];
            var mode = im.Img.BlockModes.TryGetValue((bx, by), out var m) ? m : BlockMode.Bottom;
            var txt = $"{who}Blocco ({bx},{by})";
            if (im.Img.Skip.Contains((bx, by))) txt += "\nnon importato (col pennello ✕ lo rimetti)";
            else if (b == null) txt += "\nvuoto: non viene esportato";
            else {
               txt += (b.Ref != null ? " → " + Hex3(StudioEngine.BlockNum(input, b.Ref.Value)) : " → non ancora piazzato nel blockset") +
                  $"\n{(mode == BlockMode.Top ? "▲ sopra il giocatore" : "▼ sotto il giocatore")} · tipo {(b.Attr == limits.CoveredAttr ? "coperto" : "normale")}";
               if (b.UsesBg) txt += im.Img.Bg?.Top == true ? "\nlayer superiore: sfondo" : "\nlayer inferiore: sfondo";
               var f = b.Content?.From;
               if (b.Ref != null && f != null && (f.Value.imageId != im.Id || f.Value.bx != bx || f.Value.by != by))
                  txt += $"\nuguale a un blocco già esistente ({ImgName(f.Value.imageId)} {f.Value.bx},{f.Value.by}): riusato";
               var pl = result.Blocks.Places[b.Ref?.G ?? G.S];
               if (pl != null && b.Ref != null) {
                  var c = pl.Conflicts.FirstOrDefault(c => c.Im.Id == im.Id && c.Slot == b.Ref.Value.N);
                  if (c != null) txt += "\n⚠ " + (c.Kind == "esistente" ? "sopra un blocco esistente: va confermato" : c.Kind == "altro" ? "sopra un altro oggetto" : "fuori dal blockset");
               }
               if (b.Conflict == "top") txt += "\n⚠ ha tile divisi in 2 layer: non può stare sopra il giocatore";
               if (b.Conflict == "bg") txt += "\n⚠ ha tile divisi in 2 layer: lo sfondo non ci sta";
            }
            ViewerTip = txt;
            return;
         }
         int tx = px >> 3, ty = py >> 3;
         var ci = ty * im.Tw + tx;
         if (ci < 0 || ci >= im.Cells.Length || im.Cells[ci] == null) { ViewerTip = null; return; }
         var cell = im.Cells[ci];
         var t = $"{who}Tile 8×8 ({tx},{ty}) · blocco 16×16 ({tx >> 1},{ty >> 1})";
         if (cell.Empty) t += "\nvuoto (trasparente)";
         else {
            t += $"\n{cell.Ncol} colori";
            for (int i = 0; i < cell.Parts.Count; i++) {
               var p = cell.Parts[i];
               t += $"\n{(cell.Parts.Count > 1 ? (i > 0 ? "sopra: " : "sotto: ") : "")}tile {Hex3(StudioEngine.TileNum(input, p.Tile))} · pal {StudioEngine.SlotLabel(input, p.Bin.G, p.Bin.B)}{FlipText(p.Flip)}";
            }
            if (result.Plans.TryGetValue(im.Id, out var plan) && plan.Parts.Count > 1 && cell.Parts.Count > 0) {
               var u = cell.Parts[0].U;
               var part = plan.Parts.FirstOrDefault(p => p.Us.Any(x => x.Id == u));
               if (part != null) t += $"\nparte {part.Letter} dell'immagine ({part.Colors.Length} colori)";
            }
            if (cell.Ov == OverflowMode.Auto) t += "\n⚠ più di 15 colori: decidi nei Consigli";
            else if (cell.Ov != OverflowMode.None) t += "\n" + (cell.Ov == OverflowMode.Split ? "diviso in 2 layer" : "colori ridotti");
         }
         ViewerTip = t;
      }

      public void ViewerMouseDown(double x, double y) {
         if (view == "edit" && picking < 0) { EditMouseDown(x, y, false); return; }
         var h = Hit(x, y);
         if (picking >= 0) {
            var img = images.FirstOrDefault(i => i.Id == picking);
            picking = -1; ViewerTip = null;
            if (img != null && h != null && h.Value.im.Id == img.Id && h.Value.px < img.W && h.Value.py < img.H) {
               var i = (h.Value.py * img.W + h.Value.px) * 4;
               img.Trans = TransMode.Color;
               (img.TransR, img.TransG, img.TransB) = (img.Rgba[i], img.Rgba[i + 1], img.Rgba[i + 2]);
               transColorChosen.Add(img.Id);
            }
            view = "result";
            Recompute();
            return;
         }
         if (view != "blocks" || h == null) return;
         var (im, px, py) = h.Value;
         int bx = px >> 4, by = py >> 4;
         if (bx >= im.Bw || by >= im.Bh) return;
         if (brush == "star") {
            var idx = bgCands.FindIndex(c => c.imageId == im.Id && c.bx == bx && c.by == by);
            if (idx >= 0) bgCands.RemoveAt(idx); else bgCands.Add((im.Id, bx, by));
            RenderViewer();
            return;
         }
         painting = true; paintedSomething = false;
         skipPaint = !im.Img.Skip.Contains((bx, by));
         if (brush == "skip") PushPlace();
         PaintBlock(im, bx, by);
      }

      public void ViewerMouseUp() {
         if (stroking) { EditMouseUp(); return; }
         if (!painting) return;
         painting = false;
         if (paintedSomething) Recompute();
      }

      public void ViewerMouseLeave() => ViewerTip = null;

      private void PaintBlock(ImgResult im, int bx, int by) {
         if (brush == "skip") {
            if (skipPaint ? im.Blocks[by * im.Bw + bx] == null || !im.Img.Skip.Add((bx, by)) : !im.Img.Skip.Remove((bx, by))) return;
            if (skipPaint) im.Img.Manual.Remove((bx, by));
            paintedSomething = true;
            RenderViewer();
            return;
         }
         var modes = im.Img.BlockModes;
         var cur = modes.TryGetValue((bx, by), out var m) ? m : BlockMode.Bottom;
         var want = brush == "top" ? BlockMode.Top : BlockMode.Bottom;
         if (cur == want) return;
         if (want == BlockMode.Bottom) modes.Remove((bx, by)); else modes[(bx, by)] = want;
         paintedSomething = true;
         RenderViewer();
      }

      private string ImgName(int id) => images.FirstOrDefault(i => i.Id == id)?.Name ?? "?";

      #endregion

      #region Generato sheet

      public int RightTab { get => rightTab; set { if (rightTab == value) return; rightTab = value; NotifyPropertyChanged(); } }
      private int rightTab;

      public bool SheetPrimary { get => sheetGroup == G.P; set { if (value && sheetGroup != G.P) { sheetGroup = G.P; RenderSheet(); } } }
      public bool SheetSecondary { get => sheetGroup == G.S; set { if (value && sheetGroup != G.S) { sheetGroup = G.S; RenderSheet(); } } }
      public bool SheetBlocks { get => sheetKind == "blocks"; set { if (value && sheetKind != "blocks") { sheetKind = "blocks"; RenderSheet(); } } }
      public bool SheetTiles { get => sheetKind == "tiles"; set { if (value && sheetKind != "tiles") { sheetKind = "tiles"; RenderSheet(); } } }
      public StudioBitmap SheetBitmap { get; private set; }
      public string SheetInfo { get; private set; }
      public string SheetNote { get; private set; }
      private string sheetTip;
      public string SheetTip { get => sheetTip; private set { if (sheetTip == value) return; sheetTip = value; NotifyPropertyChanged(); } }

      public bool ShowPlaceBar { get; private set; }
      public List<NamedOption> PlaceObjects { get; private set; } = new();
      private NamedOption selectedPlaceObject;
      public NamedOption SelectedPlaceObject {
         get => selectedPlaceObject;
         set {
            if (value == null || value == selectedPlaceObject) return;
            selectedPlaceObject = value;
            if (placeObj != value.Id) { placeObj = value.Id; Post(RenderSheet); }
         }
      }
      public bool PlaceRect { get => placeMode == PlaceMode.Rect; set { if (value) SetPlaceMode(PlaceMode.Rect); } }
      public bool PlaceFill { get => placeMode == PlaceMode.Fill; set { if (value) SetPlaceMode(PlaceMode.Fill); } }
      public bool PickExBg {
         get => pickExBg;
         set {
            if (pickExBg == value) return;
            // the background is for the image selected on the left (else the object chosen for placement)
            if (value) { StartBgPick(images.Any(i => i.Id == selected) ? selected : PlaceTargetObj()?.Id ?? CommonBgId); return; }
            pickExBg = false; pickBgFor = -1;
            RenderSheet();
         }
      }
      public string PickBanner => !pickExBg ? null : pickBgFor == CommonBgId ? "Clicca il blocco da usare come sfondo di tutti i blocchi importati. Cambia tra Primario e Secondario qui sopra." : $"Clicca il blocco da usare come sfondo di {ImgName(pickBgFor)}. L'erba di solito è nel Primario.";
      private int pickBgFor = -1;
      public string PlaceHint { get; private set; }
      public bool CanAutoPlace => placeMode == PlaceMode.Rect;
      public ICommand PlaceAutoCommand { get; private set; }

      private StudioBitmap sheetBase;
      private const int SheetZoom = 3;

      private List<ImgResult> PlaceableObjects() => result == null ? new() : result.Imgs.Where(im => im.Blocks.Any(b => b != null) && (!result.Add || im.Img.Target == sheetGroup)).ToList();
      private ImgResult PlaceTargetObj() {
         var list = PlaceableObjects();
         var im = list.FirstOrDefault(x => x.Id == placeObj) ?? list.FirstOrDefault();
         placeObj = im?.Id ?? -1;
         return im;
      }
      private string ObjColor(int id) { var i = images.FindIndex(x => x.Id == id); return ObjColors[(i < 0 ? 0 : i) % ObjColors.Length]; }

      private void RenderSheet() {
         sheetBase = null; lastGhost = -2;
         ShowPlaceBar = false;
         var ok = ShowsExisting && RenderExistingSheet();
         RenderTray();
         if (!ok) RenderNewSheet();
         SheetBitmap = sheetBase;
         NotifyPropertiesChanged(nameof(SheetPrimary), nameof(SheetSecondary), nameof(SheetBlocks), nameof(SheetTiles), nameof(SheetBitmap), nameof(SheetInfo), nameof(SheetNote),
            nameof(ShowPlaceBar), nameof(PlaceObjects), nameof(SelectedPlaceObject), nameof(PlaceRect), nameof(PlaceFill), nameof(PlaceManual), nameof(PickExBg), nameof(PickBanner), nameof(PlaceHint), nameof(CanAutoPlace));
      }

      // the sheet shows the blocks of the ROM: always in add mode, else only the primary while choosing a background
      private bool ShowsExisting => existing != null && (addMode || pickExBg && sheetGroup == G.P);

      private static void SheetGrid(List<StudioOverlay> ov, int cols, int rows, int cell, int width, int height, double alpha) {
         double px = 1.0 / SheetZoom;
         for (int x = 1; x < cols; x++) ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = x * cell, Y = 0, W = px, H = height, Color = A(White, alpha) });
         for (int y = 1; y < rows; y++) ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = 0, Y = y * cell, W = width, H = px, Color = A(White, alpha) });
      }

      private void RenderNewSheet() {
         var g = sheetGroup;
         var input = Input();
         if (sheetKind == "blocks") {
            SheetNote = "Blocchi come li vedrai in HMA: 8 per riga, sotto + sopra. Passa il mouse per numero e tipo di layer.";
            var bl = result?.Blocks.Out[g] ?? new List<BlockContent>();
            if (bl.Count == 0) { SheetInfo = "nessun blocco"; return; }
            int rows = (bl.Count + 7) / 8;
            var d = new int[128 * rows * 16];
            for (int i = 0; i < bl.Count; i++) StudioEngine.DrawBlock(input, result, d, 128, i % 8 * 16, i / 8 * 16, bl[i]);
            var ov = new List<StudioOverlay>();
            SheetGrid(ov, 8, rows, 16, 128, rows * 16, .12);
            sheetBase = new StudioBitmap { Width = 128, Height = rows * 16, Pixels = d, Scale = SheetZoom, Checker = true, Overlays = ov };
            SheetInfo = $"{bl.Count} blocchi · {bl.Count * 100 / limits.MaxBlocks(g)}% dello spazio";
            return;
         }
         SheetNote = "Ogni tile è mostrato con la prima palette che lo usa. Tile identici o specchiati vengono salvati una volta sola.";
         var finals = result?.Groups[g].Finals ?? new List<FinalTile>();
         if (finals.Count == 0) { SheetInfo = "nessun tile"; return; }
         int n = finals.Count, trows = (n + 15) / 16;
         var td = new int[128 * trows * 8];
         for (int i = 0; i < n; i++) {
            var ft = finals[i];
            if (ft?.Bin == null) continue;
            StudioEngine.DrawTile(td, 128, i % 16 * 8, i / 16 * 8, ft.Data, 0, result.Groups[ft.Bin.Value.G].Pals[ft.Bin.Value.B]);
         }
         var tov = new List<StudioOverlay>();
         SheetGrid(tov, 16, trows, 8, 128, trows * 8, .07);
         sheetBase = new StudioBitmap { Width = 128, Height = trows * 8, Pixels = td, Scale = SheetZoom, Checker = true, Overlays = tov };
         SheetInfo = $"{n} tile · {n * 100 / limits.UsableTiles(g)}% dello spazio";
      }

      private bool RenderExistingSheet() {
         var g = sheetGroup;
         var gi = existing.Groups[g];
         var input = Input();
         var add = result != null && result.Add && (g == G.S || images.Any(i => i.Target == G.P));
         var addP = add && g == G.P;
         var pl = add ? result.Blocks.Places[g] : null;
         bool Free(int i, ExBlock b) => addP || g == G.S ? existing.BlockFree(g, i) : b == null || b.Empty;
         Func<int, int[]> palOf = result != null && result.Add ? s => StudioEngine.PalAfter(input, result, s) : null;
         var changed = result != null && result.Add ? new HashSet<int>(result.SlotChanges.Values.SelectMany(c => c.Blocks).Where(x => x.g == g).Select(x => x.b)) : new HashSet<int>();
         if (sheetKind == "blocks") {
            if (gi.Blocks.Count == 0) return false;
            ShowPlaceBar = result != null && result.Add;
            if (ShowPlaceBar) RenderPlaceBar();
            int n = Math.Max(gi.Blocks.Count, limits.MaxBlocks(g)), rows = (n + 7) / 8;
            var d = new int[128 * rows * 16];
            for (int i = 0; i < gi.Blocks.Count; i++) if (!(pl != null && pl.Taken.ContainsKey(i))) StudioEngine.DrawExBlock(existing, d, 128, i % 8 * 16, i / 8 * 16, gi.Blocks[i].Words, palOf);
            if (pl != null) foreach (var (s, t) in pl.Taken) StudioEngine.DrawBlock(input, result, d, 128, s % 8 * 16, s / 8 * 16, t.im.Blocks[t.i].Content);
            var ov = new List<StudioOverlay>();
            for (int i = 0; i < n; i++) {
               var b = i < gi.Blocks.Count ? gi.Blocks[i] : null;
               if (Free(i, b) && !(pl != null && pl.Taken.ContainsKey(i))) {
                  ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = i % 8 * 16, Y = i / 8 * 16, W = 16, H = 16, Color = C("#4CC38A", b != null ? .22 : .10) });
                  ov.Add(new StudioOverlay { Kind = OverlayKind.Dash, X = i % 8 * 16, Y = i / 8 * 16, W = 16, H = 16, Color = C("#4CC38A", .7), Thickness = 1 });
               }
            }
            SheetGrid(ov, 8, rows, 16, 128, rows * 16, .12);
            foreach (var i in changed) if (!(pl != null && pl.Taken.ContainsKey(i)))
               ov.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = i % 8 * 16, Y = i / 8 * 16, W = 16, H = 16, Color = C("#FF9A3C"), Thickness = 2 });
            if (pl != null) {
               var sel = PlaceTargetObj();
               foreach (var (s, t) in pl.Taken) {
                  var over = !Free(s, s < gi.Blocks.Count ? gi.Blocks[s] : null);
                  if (over && placeMode != PlaceMode.Manual && !(t.im.Img.Place != null && t.im.Img.Place.Overwrite)) ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = s % 8 * 16, Y = s / 8 * 16, W = 16, H = 16, Color = C("#F2555A", .35) });
                  ov.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = s % 8 * 16, Y = s / 8 * 16, W = 16, H = 16, Color = C(ObjColor(t.im.Id)), Thickness = sel != null && sel.Id == t.im.Id ? 3 : 2 });
               }
            }
            sheetBase = new StudioBitmap { Width = 128, Height = rows * 16, Pixels = d, Scale = SheetZoom, Checker = true, Overlays = ov };
            int nEmpty = gi.Blocks.Count(b => b.Empty), beyond = Math.Max(0, limits.MaxBlocks(g) - gi.Blocks.Count);
            var nFree = addP ? Enumerable.Range(0, n).Count(i => existing.BlockFree(g, i)) : g == G.S ? Enumerable.Range(0, gi.Blocks.Count).Count(i => existing.BlockFree(g, i)) : 0;
            SheetInfo = $"{gi.Blocks.Count} blocchi esistenti · " + (addP || g == G.S ? $"{nFree} liberi" : $"{nEmpty} vuoti") + (beyond > 0 ? $" · {beyond} da allocare" : "") + (pl != null ? $" · {pl.Taken.Count} nuovi piazzati" : "");
            SheetNote = (addP ? $"Blockset del PRIMARIO (condiviso da {Users(G.P)} mappe), 8 per riga come in HMA. Verde = libero: vuoto e non messo in nessuna mappa (un blocco vuoto usato in qualche mappa non è libero). Bordo colorato = blocchi nuovi; rosso = finirebbero sopra blocchi esistenti."
               : add ? "Blockset del secondario, 8 per riga come in HMA. Verde = libero; bordo colorato = blocchi nuovi (un colore per oggetto); rosso = finirebbero sopra blocchi esistenti (da confermare nei Consigli)."
               : "Blockset esistente, 8 per riga come in HMA. In verde i posti liberi: blocchi vuoti (nessun pixel) o non ancora allocati.") +
               (changed.Count > 0 ? $" Bordo arancione: {changed.Count} blocchi esistenti che cambiano colore per una palette sovrascritta (già disegnati coi colori nuovi)." : "");
            return true;
         }
         var tiles = existing.TilesOf(g);
         if (tiles.Length == 0) return false;
         var finals = add ? result.Groups[g].Finals : null;
         int count = finals != null ? finals.Count : tiles.Length, trows = (count + 15) / 16;
         int tbase = limits.TileBase(g);
         var home = existing.Groups[G.S].TileHome; var homeP = existing.Groups[G.P].TileHome;
         var td = new int[128 * trows * 8];
         for (int k = 0; k < count; k++) {
            var f = finals != null && k < finals.Count ? finals[k] : null;
            var isNew = f != null && !f.Existing && f.Bin != null;
            var t = isNew ? f.Data : k < tiles.Length ? tiles[k] : null;
            if (t == null) continue;
            int[] pal = null;
            if (isNew) pal = result.Groups[f.Bin.Value.G].Pals[f.Bin.Value.B];
            else if (home.TryGetValue(tbase + k, out var hs) || homeP.TryGetValue(tbase + k, out hs)) pal = palOf != null ? palOf(hs) : existing.Pal(hs);
            int ox = k % 16 * 8, oy = k / 16 * 8;
            for (int p = 0; p < 64; p++) {
               var v = t[p]; if (v == 0) continue;
               int o = (oy + (p >> 3)) * 128 + ox + (p & 7);
               if (pal != null) td[o] = GbaToArgb(pal[v]);
               else { var y = 40 + v * 13; td[o] = Black | (y << 16) | (y << 8) | y; }
            }
         }
         var tov = new List<StudioOverlay>();
         var ex = add ? result.Free ?? existing : existing;   // the tiles of the blocks being replaced are free too
         foreach (var k in g == G.S ? ex.Groups[G.S].UnusedTiles : addP ? ex.UnusedPrimaryTiles() : new List<int>()) {
            if (finals != null && k < finals.Count && finals[k] != null && finals[k].Recycled) continue;
            tov.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = k % 16 * 8, Y = k / 16 * 8, W = 8, H = 8, Color = C("#F0B429", .85), Thickness = 1 });
         }
         if (finals != null) for (int k = 0; k < finals.Count; k++) if (finals[k] != null && !finals[k].Existing)
            tov.Add(new StudioOverlay { Kind = OverlayKind.Stroke, X = k % 16 * 8, Y = k / 16 * 8, W = 8, H = 8, Color = C("#6EA8FE"), Thickness = 1 });
         SheetGrid(tov, 16, trows, 8, 128, trows * 8, .07);
         sheetBase = new StudioBitmap { Width = 128, Height = trows * 8, Pixels = td, Scale = SheetZoom, Checker = true, Overlays = tov };
         int nNew = finals?.Count(f => f != null && !f.Existing) ?? 0, nRec = finals?.Count(f => f != null && f.Recycled) ?? 0;
         SheetInfo = $"{tiles.Length} tile esistenti" + (finals != null ? $" + {nNew} nuovi" + (nRec > 0 ? $" ({nRec} nei posti liberi)" : "") : "") + $" · {limits.MaxTiles(g) - count} posti liberi";
         SheetNote = "Tile colorati con la palette del primo blocco che li usa (grigi se nessun blocco li usa)." + (g == G.S ? " Giallo: tile che nessun blocco usa." : addP ? " Giallo: tile che nessun blocco di nessuna mappa usa (i posti liberi del primario)." : "") + (finals != null ? " Blu: tile nuovi." : "");
         return true;
      }

      private void RenderPlaceBar() {
         var list = PlaceableObjects();
         var cur = PlaceTargetObj();
         var objects = list.Select(im => new NamedOption { Id = im.Id, Name = $"{im.Img.Name} ({im.Blocks.Count(b => b != null)} blocchi)" }).ToList();
         // a new list with the selection already set leaves the ComboBox blank: first the list with nothing selected, then the selection
         if (!PlaceObjects.Select(o => (o.Id, o.Name)).SequenceEqual(objects.Select(o => (o.Id, o.Name)))) { selectedPlaceObject = null; PlaceObjects = objects; NotifyPropertyChanged(nameof(PlaceObjects)); }
         selectedPlaceObject = PlaceObjects.FirstOrDefault(o => cur != null && o.Id == cur.Id);
         PlaceHint = pickExBg ? null
            : list.Count == 0 ? (sheetGroup == G.P ? "Nessuna immagine va nel primario: qui puoi solo scegliere uno sfondo." : "Nessuna immagine va nel secondario: qui puoi solo scegliere uno sfondo.")
            : placeMode == PlaceMode.Manual ? "Prendi un blocco dal riquadro (trascina per prenderne più di uno), poi clicca la casella dove metterlo, anche sopra un blocco esistente. Un blocco già messo si sposta trascinandolo; clic destro lo toglie."
            : placeMode == PlaceMode.Rect ? "Clicca una casella: l'oggetto selezionato parte da lì (angolo in alto a sinistra)."
            : "I blocchi vanno da soli nei primi posti liberi, senza doppioni.";
      }

      private int SlotAt(double x, double y) {
         int c = (int)Math.Floor(x / 16), r = (int)Math.Floor(y / 16);
         return c < 0 || c > 7 || r < 0 ? -1 : r * 8 + c;
      }

      public void SheetMouseMove(double x, double y) {
         if (sheetBase == null) { SheetTip = null; return; }
         var g = sheetGroup;
         if (ShowsExisting && ExistingSheetTip(x, y)) return;
         if (result == null) { SheetTip = null; return; }
         var input = Input();
         if (sheetKind == "blocks") {
            var i = SlotAt(x, y);
            var bl = result.Blocks.Out[g];
            if (i < 0 || i >= bl.Count) { SheetTip = null; return; }
            var b = bl[i];
            var src = b.From != null ? $"\nda {ImgName(b.From.Value.imageId)} ({b.From.Value.bx},{b.From.Value.by})" : "\n(vuoto: serve solo a mantenere la forma)";
            SheetTip = $"blocco {Hex3(limits.BlockBase(g) + i)} · " + (b.Attr == limits.CoveredAttr ? "coperto (tutto sotto il giocatore)" : "normale (layer sopra copre il giocatore)") + src;
            return;
         }
         int k = (int)Math.Floor(y / 8) * 16 + (int)Math.Floor(x / 8);
         var finals = result.Groups[g].Finals;
         if (k < 0 || k >= finals.Count || finals[k]?.Bin == null) { SheetTip = null; return; }
         var bin = finals[k].Bin.Value;
         SheetTip = $"tile {Hex3(limits.TileBase(g) + k)} · mostrato con pal {StudioEngine.SlotLabel(input, bin.G, bin.B)}" + (k == 0 && g == G.P ? "\n(tile 0 riservato vuoto)" : "");
      }

      private bool ExistingSheetTip(double x, double y) {
         var g = sheetGroup;
         var gi = existing.Groups[g];
         if (sheetKind == "blocks") {
            if (gi.Blocks.Count == 0) return false;
            var i = SlotAt(x, y);
            if (i < 0 || i >= Math.Max(gi.Blocks.Count, limits.MaxBlocks(g))) { SheetTip = null; return true; }
            var b = i < gi.Blocks.Count ? gi.Blocks[i] : null;
            var num = Hex3(limits.BlockBase(g) + i);
            var addP = g == G.P && result != null && result.Add && images.Any(i => i.Target == G.P);
            var pl = result != null && result.Add && (g == G.S || addP) ? result.Blocks.Places[g] : null;
            (ImgResult im, int i) t = default;
            var hasT = pl != null && pl.Taken.TryGetValue(i, out t);
            var third = existing.IsThirdLayer(g, i);
            var txt = b == null ? $"blocco {num} · non ancora allocato: " + (third ? "occupato" : "libero")
               : $"blocco {num} · " + (b.Empty && !StudioEngine.IsOccupied(existing, g, i) ? "vuoto (nessun pixel): libero" : b.Empty ? (third ? "vuoto: occupato" : addP || g == G.S ? "vuoto, ma usato in qualche mappa (o riservato): occupato" : "vuoto (nessun pixel): libero") : "esistente · " + existing.LayerName(b.Attr)) + (b.Unknown ? "\nusa tile mancanti" : "");
            if (third) txt += $"\nè il terzo layer del blocco {Hex3(limits.BlockBase(g) + i - 1)} (triplo): se lo sostituisci cambia anche quello";
            if (b != null && (!b.Empty || third)) txt += "\n" + UsageText(g, i);
            if (b != null && !hasT && result != null && result.Add) {
               var sc = result.SlotChanges.Values.FirstOrDefault(c => c.Blocks.Contains((g, i)));
               if (sc != null) txt += $"\n⚠ cambia colore: usa colori della palette {sc.Slot}, sovrascritta";
            }
            if (hasT) {
               int bx = t.i % t.im.Bw, by = t.i / t.im.Bw;
               txt = $"blocco {num} · NUOVO: {t.im.Img.Name} ({bx},{by})";
               if (b != null && !b.Empty) txt += $"\n{(placeMode == PlaceMode.Manual || t.im.Img.Place != null && t.im.Img.Place.Overwrite ? "sostituisce" : "⚠ finirebbe sopra")} un blocco esistente ({existing.LayerName(b.Attr)}): {UsageText(g, i)}";
            }
            var selObj = pl != null ? PlaceTargetObj() : null;
            if (pl != null && !pickExBg && placeMode == PlaceMode.Manual) txt += hasT ? "\ntrascina: spostalo · clic destro: toglilo" : held is BlockRect hr ? $"\nclic: metti qui {(hr.W * hr.H == 1 ? "il blocco" : $"i {hr.W}×{hr.H} blocchi")} in giallo" : "";
            else if (pl != null && !pickExBg) txt += (hasT && (selObj == null || t.im.Id != selObj.Id)) ? "\nclic: seleziona questo oggetto" : placeMode == PlaceMode.Rect ? "\nclic: sposta qui l'oggetto selezionato (angolo in alto a sinistra)" : "";
            if (pickExBg && b != null && !b.Empty) txt += "\nclic: usa come sfondo";
            if (g == G.P && result != null && result.Add && !addP && sheetKind == "blocks") txt += "\n(per aggiungere blocchi qui, metti un'immagine nel Primario)";
            SheetTip = txt;
            if (ManualActive && !pickExBg) DrawManualGhost(i); else DrawPlaceGhost(i);
            return true;
         }
         var tiles = existing.TilesOf(g);
         if (tiles.Length == 0) return false;
         int k = (int)Math.Floor(y / 8) * 16 + (int)Math.Floor(x / 8);
         if (k < 0 || k >= tiles.Length) { SheetTip = null; return true; }
         var n = limits.TileBase(g) + k;
         var uses = (existing.Groups[G.S].TileUse.TryGetValue(n, out var u1) ? u1 : 0) + (existing.Groups[G.P].TileUse.TryGetValue(n, out var u2) ? u2 : 0);
         var others = g == G.P && images.Any(i => i.Target == G.P) && existing.Share.Tiles.Contains(n);
         SheetTip = $"tile {Hex3(n)} · " + (uses > 0 ? $"usato in {uses} voci di blocco" : others ? "usato dai blocchi di altri tileset secondari" : "nessun blocco lo usa");
         return true;
      }

      // where the selected object would go
      private void DrawPlaceGhost(int a) {
         var g = sheetGroup;
         if (sheetBase == null || result == null || !result.Add || sheetKind != "blocks" || result.Blocks.Places[g] == null || placeMode != PlaceMode.Rect || pickExBg) return;
         var im = PlaceTargetObj();
         if (im == null || a < 0) { SheetBitmap = sheetBase; NotifyPropertyChanged(nameof(SheetBitmap)); return; }
         var gi = existing.Groups[g];
         var pl = result.Blocks.Places[g];
         var ov = new List<StudioOverlay>(sheetBase.Overlays);
         for (int i = 0; i < im.Blocks.Length; i++) {
            if (im.Blocks[i] == null) continue;
            int col = a % 8 + i % im.Bw, s = a + i / im.Bw * 8 + i % im.Bw;
            if (col > 7 || s >= limits.MaxBlocks(g)) continue;
            var hasT = pl.Taken.TryGetValue(s, out var t);
            var over = StudioEngine.IsOccupied(existing, g, s);
            var mine = hasT && t.im.Id == im.Id;
            var color = hasT && !mine ? C("#FFAA00", .45) : over ? C("#F2555A", .45) : C("#4CC38A", .45);
            ov.Add(new StudioOverlay { Kind = OverlayKind.Fill, X = s % 8 * 16, Y = s / 8 * 16, W = 16, H = 16, Color = color });
         }
         SheetBitmap = new StudioBitmap { Width = sheetBase.Width, Height = sheetBase.Height, Pixels = sheetBase.Pixels, Scale = sheetBase.Scale, Checker = sheetBase.Checker, Overlays = ov };
         NotifyPropertyChanged(nameof(SheetBitmap));
      }

      public void SheetMouseLeave() {
         SheetTip = null; lastGhost = -2;
         if (SheetBitmap != sheetBase) { SheetBitmap = sheetBase; NotifyPropertyChanged(nameof(SheetBitmap)); }
      }

      public void SheetMouseDown(double x, double y) {
         var g = sheetGroup;
         if (sheetKind != "blocks" || existing == null) return;
         var s = SlotAt(x, y);
         if (s < 0 || s >= limits.MaxBlocks(g)) return;
         if (pickExBg) {
            if (!ShowsExisting || !TakeBackground(pickBgFor, g, s)) return;
            pickExBg = false; pickBgFor = -1;
            Recompute();
            return;
         }
         if (result == null || !result.Add) return;
         var pl = result.Blocks.Places[g];
         if (pl == null) return;
         if (placeMode == PlaceMode.Manual) { ManualMouseDown(s); return; }
         var hasT = pl.Taken.TryGetValue(s, out var t);
         var im = PlaceTargetObj();
         if (hasT && (im == null || t.im.Id != im.Id)) { placeObj = t.im.Id; RenderSheet(); return; }
         if (placeMode != PlaceMode.Rect || im == null) return;
         if (s % 8 + im.Bw > 8) { RaiseError($"{im.Img.Name} è largo {im.Bw} blocchi: da questa colonna uscirebbe dalla riga (8 blocchi)."); return; }
         im.Img.Place = new PlaceRef { Slot = s, Overwrite = false };
         Recompute();
      }

      #endregion
   }
}
