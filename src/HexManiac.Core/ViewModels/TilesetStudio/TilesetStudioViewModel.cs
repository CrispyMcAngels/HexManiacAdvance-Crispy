using HavenSoft.HexManiac.Core.Models;
using HavenSoft.HexManiac.Core.Models.TilesetStudio;
using HavenSoft.HexManiac.Core.ViewModels.Map;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy Tileset Studio inside HexManiacAdvance: a tab opened from the map editor.
// PNG images -> tiles, palettes and blocks for the map's tilesets, with every trade-off shown as a choice.
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public partial class TilesetStudioViewModel : ViewModelCore, ITabContent {
      private static readonly string[] SlotColors = { "#E6194B", "#3CB44B", "#FFE119", "#4363D8", "#F58231", "#A24BD6", "#42D4F4", "#F032E6", "#BFEF45", "#FABED4", "#469990", "#DCBEFF", "#C08A3E" };
      private const string ExtraColor = "#FF3030";
      private static readonly string[] ObjColors = { "#FFB020", "#6EA8FE", "#F06292", "#4CC38A", "#B388FF", "#4DD0E1", "#FF8A65", "#DCE775" };
      private const int AllId = 0;

      private readonly IEditableViewPort viewPort;
      private readonly IFileSystem fs;
      private readonly BlockMapViewModel blockMap;
      private readonly int bank, mapNum;
      private readonly SynchronizationContext ui;
      private readonly StudioLimits limits;

      private readonly List<StudioImage> images = new();
      private readonly List<Decision> decisions = new();
      private readonly HashSet<string> ignored = new();
      private readonly List<(int imageId, int bx, int by)> bgCands = new();
      private readonly HashSet<int> transColorChosen = new();
      private int nextId = 1, nextDecisionId = 1;

      private StudioExisting existing;
      private StudioResult result;
      private List<Suggestion> suggestions = new();
      private bool suggBusy;
      private CancellationTokenSource suggCancel;

      private int selected = -1;
      private string view = "result";
      private int zoom;
      private bool grid = true;
      private string brush = "bottom";
      private bool addMode, shapeLayout, fillPlacement;
      private int sheetGroup = G.S;
      private string sheetKind = "blocks";
      private int placeObj = -1;
      private bool pickExBg;
      private int picking = -1;
      private string hlSlot;
      private bool painting, paintedSomething;

      // last import, to get the images back after Ctrl+Z
      private (List<StudioImage> images, List<Decision> decisions, List<(int, int, int)> bg, HashSet<int> trans)? lastApplied;

      public TilesetStudioViewModel(IEditableViewPort viewPort, IFileSystem fileSystem, BlockMapViewModel map) {
         this.viewPort = viewPort;
         fs = fileSystem;
         blockMap = map;
         bank = map.MapID / 1000; mapNum = map.MapID % 1000;
         ui = SynchronizationContext.Current;
         limits = StudioExisting.LimitsFor(viewPort.Model);
         Save = viewPort.Save; SaveAs = viewPort.SaveAs; ExportBackup = viewPort.ExportBackup;
         undo = new StubCommand { CanExecute = _ => viewPort.ChangeHistory.Undo.CanExecute(null), Execute = _ => { viewPort.ChangeHistory.Undo.Execute(null); AfterHistoryChange(); } };
         redo = new StubCommand { CanExecute = _ => viewPort.ChangeHistory.Redo.CanExecute(null), Execute = _ => { viewPort.ChangeHistory.Redo.Execute(null); AfterHistoryChange(); } };
         viewPort.ChangeHistory.Undo.CanExecuteChanged += UndoWatcher;
         viewPort.ChangeHistory.Redo.CanExecuteChanged += RedoWatcher;
         close = new StubCommand {
            CanExecute = _ => true,
            Execute = _ => {
               suggCancel?.Cancel();
               viewPort.ChangeHistory.Undo.CanExecuteChanged -= UndoWatcher;
               viewPort.ChangeHistory.Redo.CanExecuteChanged -= RedoWatcher;
               Closed?.Invoke(this, EventArgs.Empty);
            },
         };
         ApplyCommand = new StudioCommand(Apply);
         ReloadCommand = new StudioCommand(() => { LoadExisting(); Recompute(); RaiseMessage("Tileset riletto dalla ROM."); });
         RestoreCommand = new StudioCommand(RestoreLastImages);
         InitViewCommands();
         LoadExisting();
         addMode = existing?.HasSecondary == true;
         Recompute();
      }

      #region ITabContent

      private readonly StubCommand undo, redo, close;
      private void UndoWatcher(object sender, EventArgs e) => undo.RaiseCanExecuteChanged();
      private void RedoWatcher(object sender, EventArgs e) => redo.RaiseCanExecuteChanged();
      public string Name => $"Tileset Studio {bank}.{mapNum}";
      public bool IsMetadataOnlyChange => false;
      public ICommand Save { get; }
      public ICommand SaveAs { get; }
      public ICommand ExportBackup { get; }
      public ICommand Undo => undo;
      public ICommand Redo => redo;
      public ICommand Copy { get; } = new StubCommand();
      public ICommand DeepCopy { get; } = new StubCommand();
      public ICommand Clear { get; } = new StubCommand();
      public ICommand SelectAll { get; } = new StubCommand();
      public ICommand Goto { get; } = new StubCommand();
      public ICommand ResetAlignment { get; } = new StubCommand();
      public ICommand Back { get; } = new StubCommand();
      public ICommand Forward { get; } = new StubCommand();
      public ICommand Close => close;
      public ICommand Diff => null;
      public ICommand DiffLeft => null;
      public ICommand DiffRight => null;
      public bool SpartanMode { get; set; }
      public bool CanIpsPatchRight => false;
      public bool CanUpsPatchRight => false;
      public void IpsPatchRight() { }
      public void UpsPatchRight() { }
      public bool CanDuplicate => false;
      public void Duplicate() { }
      public event EventHandler<string> OnError;
      public event EventHandler<string> OnMessage;
      public event EventHandler ClearMessage;
      public event EventHandler Closed;
      event EventHandler<TabChangeRequestedEventArgs> ITabContent.RequestTabChange { add { } remove { } }
      event EventHandler<Action> ITabContent.RequestDelayedWork { add { } remove { } }
      event EventHandler ITabContent.RequestMenuClose { add { } remove { } }
      event EventHandler<Direction> ITabContent.RequestDiff { add { } remove { } }
      event EventHandler<CanDiffEventArgs> ITabContent.RequestCanDiff { add { } remove { } }
      event EventHandler<CanPatchEventArgs> ITabContent.RequestCanCreatePatch { add { } remove { } }
      event EventHandler<CanPatchEventArgs> ITabContent.RequestCreatePatch { add { } remove { } }
      event EventHandler ITabContent.RequestRefreshGotoShortcuts { add { } remove { } }

      public bool TryImport(LoadedFile file, IFileSystem fileSystem) => false;

      /// <summary> Called when the tab is shown again: the ROM may have changed meanwhile (Ctrl+Z, edits in the map editor). </summary>
      public void Refresh() {
         var old = existing?.Fingerprint ?? 0;
         LoadExisting();
         if (existing?.Fingerprint == old) return;
         Recompute();
      }

      private void RaiseMessage(string text) { StatusText = text; StatusIsError = false; OnMessage?.Invoke(this, text); }
      private void RaiseError(string text) { StatusText = text; StatusIsError = true; OnError?.Invoke(this, text); }

      #endregion

      #region Header

      public string Title => $"Crispy Tileset Studio · Mappa {bank}.{mapNum}";
      public string MapName => blockMap.FullName;
      public string ExistingInfo {
         get {
            if (existing == null) return "";
            var parts = new List<string>();
            foreach (var g in G.Both) {
               var raw = existing.Raw[g];
               if (!raw.Valid) { parts.Add($"{G.Name(g)}: non leggibile"); continue; }
               parts.Add($"{G.Name(g)} {raw.StructAddress:X6}: {existing.TilesOf(g).Length} tile, {raw.BlockCount} blocchi, usato da {raw.Users} layout");
            }
            return string.Join("   ·   ", parts);
         }
      }

      public bool CanAddMode => existing?.HasSecondary == true;
      public bool AddMode {
         get => addMode;
         set {
            if (addMode == value) return;
            if (value && !CanAddMode) return;
            addMode = value;
            NotifyPropertiesChanged(nameof(AddMode), nameof(NewMode));
            Recompute();
         }
      }
      public bool NewMode { get => !addMode; set => AddMode = !value; }

      private string statusText;
      public string StatusText { get => statusText; private set { statusText = value; NotifyPropertyChanged(); } }
      private bool statusIsError;
      public bool StatusIsError { get => statusIsError; private set { statusIsError = value; NotifyPropertyChanged(); } }

      public string ApplyProblems { get; private set; }
      public bool CanApply { get; private set; }
      public bool HasRestore => lastApplied != null && images.Count == 0;
      public ICommand ApplyCommand { get; }
      public ICommand ReloadCommand { get; }
      public ICommand RestoreCommand { get; }
      public string ApplyLabel => addMode ? "Aggiungi alla ROM" : "Scrivi il nuovo tileset";

      private void RenderHeader() {
         var probs = StudioWriter.Problems(Input(), result);
         CanApply = probs.Count == 0;
         ApplyProblems = probs.Count == 0 ? (addMode ? "Pronto: la nuova grafica entra nel secondario esistente." : "Pronto: entra tutto nei limiti.") : "Prima sistema: " + string.Join(" · ", probs);
         NotifyPropertiesChanged(nameof(CanApply), nameof(ApplyProblems), nameof(ExistingInfo), nameof(CanAddMode), nameof(HasRestore), nameof(ApplyLabel), nameof(AddMode), nameof(NewMode));
      }

      #endregion

      #region Images

      public List<ImageCardVM> ImageCards { get; private set; } = new();
      public bool HasImages => images.Count > 0;
      public string ImageCount => images.Count > 0 ? images.Count.ToString() : "";

      /// <summary> Original picture for thumbnails, with the transparent colour key hidden. </summary>
      private static int[] ThumbPixels(StudioImage img, int W, int H) {
         var px = StudioEngine.OrigToArgb(img, W, H);
         if (img.Trans != TransMode.Color) return px;
         var key = RgbToGba(img.TransR, img.TransG, img.TransB);
         for (int i = 0; i < px.Length; i++) if (px[i] != 0 && RgbToGba((px[i] >> 16) & 255, (px[i] >> 8) & 255, px[i] & 255) == key) px[i] = 0;
         return px;
      }

      private static string SlotColor(StudioInput input, int g, int b) { var s = StudioEngine.SlotOf(input, g, b); return s < 0 ? ExtraColor : SlotColors[s % SlotColors.Length]; }
      private static int Argb(string hex, int alpha = 255) => (alpha << 24) | Convert.ToInt32(hex.Substring(1), 16);
      private static string Hex3(int n) => "0x" + n.ToString("X3");

      /// <summary> Called by the view after decoding a picture file. </summary>
      public void AddImage(string name, int width, int height, byte[] rgba) {
         var (tm, r, g, b) = StudioImage.AutoTrans(rgba);
         var img = new StudioImage { Id = nextId++, Name = name, W = width, H = height, Rgba = rgba, Target = G.S, Trans = tm, TransR = r, TransG = g, TransB = b };
         if (tm == TransMode.Color) transColorChosen.Add(img.Id);
         images.Add(img);
         selected = img.Id;
      }
      public void ImagesAdded() { lastApplied = null; Recompute(); }

      private void RemoveImage(StudioImage img) {
         images.Remove(img);
         bgCands.RemoveAll(c => c.imageId == img.Id);
         foreach (var o in images) if (o.Bg != null && !o.Bg.Existing && o.Bg.ImageId == img.Id) o.Bg = null;
         for (int i = decisions.Count - 1; i >= 0; i--) {
            var d = decisions[i];
            if (d.Kind == DecisionKind.Sub) {
               var subs = d.Subs.Where(s => s.ImageId != img.Id).ToList();
               if (subs.Count == 0) decisions.RemoveAt(i);
               else if (subs.Count != d.Subs.Count) decisions[i] = new Decision { Id = d.Id, Kind = d.Kind, Subs = subs, Label = d.Label };
            } else if (d.Kind == DecisionKind.Overflow && d.ImageId == img.Id) decisions.RemoveAt(i);
         }
         if (selected == img.Id) selected = images.FirstOrDefault()?.Id ?? -1;
         Recompute();
      }

      private void SetTrans(StudioImage img, int index) {
         if (index == 3) { picking = img.Id; selected = img.Id; view = "orig"; RenderAll(); return; }
         img.Trans = index == 0 ? TransMode.Alpha : index == 1 ? TransMode.Color : TransMode.None;
         if (img.Trans == TransMode.Color && !transColorChosen.Contains(img.Id) && img.Rgba.Length >= 4) {
            (img.TransR, img.TransG, img.TransB) = (img.Rgba[0], img.Rgba[1], img.Rgba[2]);
            transColorChosen.Add(img.Id);
         }
         Post(Recompute);
      }

      private void Post(Action action) {
         if (ui == null) action();
         else ui.Post(_ => action(), null);
      }

      private void RenderImageList() {
         var input = Input();
         var cards = new List<ImageCardVM>();
         if (images.Count >= 2 && result != null) {
            var parts = G.Both.Where(g => addMode ? g == G.S : images.Any(i => i.Target == g)).Select(g => $"{G.Name(g)}: {StudioEngine.Stats(input, result, g).Blocks} blocchi");
            var first = images[0];
            int fw = (first.W + 15) / 16 * 16, fh = (first.H + 15) / 16 * 16;
            cards.Add(new ImageCardVM {
               Id = AllId, IsAll = true, Name = "Tutte le immagini", Meta = $"Anteprima d'insieme di {images.Count} immagini", Meta2 = string.Join(" · ", parts),
               Thumb = StudioBitmap.Fit(fw, fh, ThumbPixels(first, fw, fh), 64, 64), IsSelected = selected == AllId,
               Select = new StudioCommand(() => { selected = AllId; RenderAll(); }),
            });
         }
         foreach (var img in images) {
            var im = result != null && result.ById.TryGetValue(img.Id, out var x) ? x : null;
            int W = (img.W + 15) / 16 * 16, H = (img.H + 15) / 16 * 16;
            var chips = new List<ChipVM>();
            if (im != null) {
               chips.Add(new ChipVM { Text = im.Ncol + " colori" });
               foreach (var b in im.PalsUsed.Take(6)) chips.Add(new ChipVM { Text = "pal " + StudioEngine.SlotLabel(input, b.G, b.B), Dot = SlotColor(input, b.G, b.B), Tip = "Palette usata" });
               if (im.PalsUsed.Count > 6) chips.Add(new ChipVM { Text = $"+{im.PalsUsed.Count - 6} palette" });
               if (im.Overflow.Count > 0) {
                  var m = im.Overflow[0].Ov;
                  chips.Add(new ChipVM { Text = $"{im.Overflow.Count} tile >15 col. " + (m == OverflowMode.Auto ? "(da decidere)" : m == OverflowMode.Split ? "(2 layer)" : "(ridotti)"), Kind = m == OverflowMode.Auto ? "warn" : "ok" });
               }
            }
            string pad = null;
            if (img.W % 16 != 0 || img.H % 16 != 0) pad = (img.W % 8 != 0 || img.H % 8 != 0) ? "Lati non multipli di 8: completata con trasparenza" : "Completata a multipli di 16 (blocchi)";
            var captured = img;
            var card = new ImageCardVM {
               Id = img.Id, Name = img.Name, Meta = $"{img.W}×{img.H} px · {W / 16 * (H / 16)} blocchi", PadNote = pad,
               Thumb = StudioBitmap.Fit(W, H, ThumbPixels(img, W, H), 64, 64), IsSelected = selected == img.Id,
               ShowTarget = !addMode, IsPrimary = img.Target == G.P, TargetNote = addMode ? "→ nel secondario esistente" : null,
               TransColor = img.Trans == TransMode.Color ? $"#{img.TransR:X2}{img.TransG:X2}{img.TransB:X2}" : null,
               Chips = chips,
               Select = new StudioCommand(() => { selected = captured.Id; RenderAll(); }),
               SetPrimary = new StudioCommand(() => { if (captured.Target != G.P) { captured.Target = G.P; Recompute(); } }),
               SetSecondary = new StudioCommand(() => { if (captured.Target != G.S) { captured.Target = G.S; Recompute(); } }),
               Remove = new StudioCommand(() => RemoveImage(captured)),
               TransChanged = i => SetTrans(captured, i),
            };
            card.InitTransIndex(img.Trans == TransMode.Alpha ? 0 : img.Trans == TransMode.Color ? 1 : 2);
            cards.Add(card);
         }
         ImageCards = cards;
         NotifyPropertiesChanged(nameof(ImageCards), nameof(HasImages), nameof(ImageCount));
      }

      #endregion

      #region Decisions

      public List<DecisionVM> DecisionItems { get; private set; } = new();
      public bool HasDecisions => DecisionItems.Count > 0;

      private void ApplyDecision(Decision d) { d.Id = nextDecisionId++; decisions.Add(d); Recompute(); }

      private void RenderDecisions() {
         DecisionItems = decisions.Select(d => {
            var id = d.Id;
            return new DecisionVM { Label = d.Label ?? d.Kind.ToString(), Revoke = new StudioCommand(() => { decisions.RemoveAll(x => x.Id == id); Recompute(); }) };
         }).ToList();
         NotifyPropertiesChanged(nameof(DecisionItems), nameof(HasDecisions));
      }

      #endregion

      #region Pipeline

      private StudioInput Input() => new() {
         Images = images, Decisions = decisions, AddMode = addMode, ShapeLayout = shapeLayout, FillPlacement = fillPlacement,
         Existing = existing, Limits = limits,
      };

      private void LoadExisting() {
         try {
            var layout = blockMap.GetLayout();
            existing = layout == null ? null : StudioExisting.Read(viewPort.Model, layout, limits);
         } catch (Exception e) {
            existing = null;
            RaiseError("Crispy Tileset Studio: non riesco a leggere il tileset della mappa (" + e.Message + ").");
         }
         if (existing?.HasSecondary != true && addMode) { addMode = false; NotifyPropertiesChanged(nameof(AddMode), nameof(NewMode)); }
      }

      private void Recompute() {
         try {
            result = images.Count > 0 ? StudioEngine.Run(Input()) : null;
         } catch (Exception e) {
            result = null;
            RaiseError("Crispy Tileset Studio: errore nel calcolo (" + e.Message + ").");
         }
         if (selected != AllId && !images.Any(i => i.Id == selected)) selected = images.FirstOrDefault()?.Id ?? -1;
         if (selected == AllId && images.Count < 2) selected = images.FirstOrDefault()?.Id ?? -1;
         RenderAll();
         StartSuggestions();
      }

      private void RenderAll() {
         RenderHeader();
         RenderImageList();
         RenderDecisions();
         RenderBudget();
         RenderPalettes();
         RenderViewer();
         RenderSheet();
      }

      private void StartSuggestions() {
         suggCancel?.Cancel();
         suggestions = new();
         if (result == null) { suggBusy = false; RenderSuggestions(); return; }
         suggBusy = true;
         RenderSuggestions();
         var cts = new CancellationTokenSource();
         suggCancel = cts;
         var input = Input().Snapshot();
         var res = result;
         void Done(List<Suggestion> list) {
            if (cts != suggCancel) return;
            suggestions = list; suggBusy = false; RenderSuggestions();
         }
         if (ui == null) {
            Done(StudioSuggestions.Compute(input, res, cts.Token));
            return;
         }
         Task.Run(() => {
            try {
               var list = StudioSuggestions.Compute(input, res, cts.Token);
               ui.Post(_ => Done(list), null);
            } catch (OperationCanceledException) {
            } catch (Exception e) {
               ui.Post(_ => { if (cts == suggCancel) { suggBusy = false; RenderSuggestions(); RaiseError("Crispy Tileset Studio: errore nei consigli (" + e.Message + ")."); } }, null);
            }
         });
      }

      #endregion

      #region Budget

      public List<BudgetGroupVM> Budget { get; private set; } = new();
      private const double BarWidth = 150;

      private static BudgetRowVM Bar(string label, double ex, double nw, double max, string text, string kind) {
         var exW = Math.Min(BarWidth, ex / Math.Max(1, max) * BarWidth);
         return new BudgetRowVM { Label = label, ExWidth = exW, NewWidth = Math.Max(0, Math.Min(BarWidth - exW, nw / Math.Max(1, max) * BarWidth)), Text = text, Kind = kind };
      }

      private void RenderBudget() {
         var list = new List<BudgetGroupVM>();
         var input = Input();
         if (addMode && existing?.HasSecondary == true) {
            var gi = existing.Groups[G.S];
            int maxT = limits.SecondaryTiles, maxB = limits.SecondaryBlocks;
            int exT = existing.TilesS.Length, exB = gi.Blocks.Count(b => !b.Empty);
            var st = result != null ? StudioEngine.Stats(input, result, G.S) : new GroupStats();
            int newT = st.Tiles - st.Recycled, tTot = exT + newT, bTot = exB + st.Blocks;
            bool overT = tTot > maxT, overB = bTot > maxB || st.UnplacedBlocks > 0, overP = st.Pals > 0, pend = st.Conflicts > 0;
            var fixedBins = result?.Groups[G.S].Fixed ?? StudioEngine.ExistingBins(input);
            var freeCols = fixedBins.Where(f => f.Usable && !f.ReadOnly).Sum(f => 15 - f.UsedIdx.Count);
            string status, kind;
            if (result == null) (status, kind) = ("solo esistente", "");
            else if (overT || overB || overP) (status, kind) = ("non ci sta", "bad");
            else if (pend) (status, kind) = ("da confermare", "warn");
            else (status, kind) = ("ci sta", "ok");
            var grp = new BudgetGroupVM { Title = "Secondario esistente", Status = status, StatusKind = kind };
            // tiles no block uses count as free, unless the user chose to keep them (new tiles at the end)
            var keepUnused = decisions.Any(d => d.Kind == DecisionKind.KeepUnused);
            var exUsed = keepUnused ? exT : Math.Max(0, exT - gi.UnusedTiles.Count);
            var tUsed = exUsed + st.Tiles;
            grp.Rows.Add(Bar("Tile", exUsed, st.Tiles, maxT, $"{exUsed}+{st.Tiles} / {maxT}", overT ? "bad" : tUsed > maxT * .9 ? "warn" : ""));
            if (!keepUnused && gi.UnusedTiles.Count > 0) grp.Notes.Add(new NoteVM { Text = $"{exUsed} tile usati dai blocchi esistenti; gli altri {exT - exUsed} non li usa nessun blocco e contano come liberi.", Kind = "faint" });
            if (st.Recycled > 0) grp.Notes.Add(new NoteVM { Text = $"{st.Recycled} tile nuovi messi nei posti liberi del tileset (tile che nessun blocco usa).", Kind = "faint" });
            grp.Rows.Add(Bar("Blocchi", exB, st.Blocks, maxB, $"{exB}+{st.Blocks} / {maxB}", overB ? "bad" : bTot > maxB * .9 ? "warn" : ""));
            if (st.Overwrite > 0) grp.Notes.Add(new NoteVM { Text = $"{st.Overwrite} blocchi nuovi finiscono al posto di blocchi esistenti.", Kind = "warn" });
            if (st.UnplacedBlocks > 0) grp.Notes.Add(new NoteVM { Text = $"{st.UnplacedBlocks} blocchi nuovi non trovano posto.", Kind = "bad" });
            grp.Rows.Add(Bar("Colori", 0, st.Colors, Math.Max(1, freeCols), $"{st.Colors} / {freeCols} liberi", st.Colors > freeCols ? "bad" : ""));
            grp.Notes.Add(new NoteVM { Text = $"Colori nuovi scritti nei posti liberi delle palette {limits.PrimaryPals}–{limits.TotalPals - 1}. Le palette 0–{limits.PrimaryPals - 1} del primario si usano solo così come sono.", Kind = "faint" });
            if (overP) grp.Notes.Add(new NoteVM { Text = $"Servirebbero {st.Pals} palette in più: una parte della grafica non entra nelle palette esistenti (vedi Consigli).", Kind = "bad" });
            list.Add(grp);
         } else {
            foreach (var g in G.Both) {
               var has = result != null && images.Any(i => i.Target == g);
               var st = has ? StudioEngine.Stats(input, result, g) : new GroupStats();
               int maxT = limits.MaxTiles(g), maxB = limits.MaxBlocks(g), maxP = limits.MaxPals(g);
               bool overT = st.Tiles > maxT, overP = st.Pals > maxP, overB = st.Blocks > maxB;
               var grp = new BudgetGroupVM {
                  Title = G.Name(g),
                  Status = !has ? "vuoto" : (overT || overP || overB) ? "fuori budget" : "ci sta",
                  StatusKind = !has ? "" : (overT || overP || overB) ? "bad" : "ok",
               };
               grp.Rows.Add(Bar("Tile", 0, st.Tiles, maxT, $"{st.Tiles} / {maxT}", overT ? "bad" : st.Tiles > maxT * .85 ? "warn" : ""));
               grp.Rows.Add(Bar("Blocchi", 0, st.Blocks, maxB, $"{st.Blocks} / {maxB}", overB ? "bad" : st.Blocks > maxB * .85 ? "warn" : ""));
               var cells = new List<string>();
               for (int i = 0; i < Math.Max(maxP, st.Pals); i++) cells.Add(i < st.Pals ? (i < maxP ? SlotColors[(limits.FirstSlot(g) + i) % SlotColors.Length] : ExtraColor) : null);
               grp.Rows.Add(new BudgetRowVM { Label = "Palette", PalCells = cells, Text = $"{st.Pals} / {maxP}", Kind = overP ? "bad" : "" });
               grp.Rows.Add(Bar("Colori", 0, st.Colors, maxP * Cap, $"{st.Colors} / {maxP * Cap}", ""));
               if (g == G.S && result != null) {
                  var reuse = result.UTiles.Count(u => u.Group == G.S && u.Bin.G == G.P);
                  if (reuse > 0) grp.Notes.Add(new NoteVM { Text = $"{reuse} tile del secondario riusano palette del primario", Kind = "faint" });
               }
               if (g == G.P && has) grp.Notes.Add(new NoteVM { Text = "Il primario è condiviso da molte mappe: sostituirlo cambia tutte quelle che lo usano (Applica chiede cosa fare).", Kind = "warn" });
               list.Add(grp);
            }
         }
         Budget = list;
         NotifyPropertyChanged(nameof(Budget));
      }

      #endregion

      #region Palettes

      public List<PaletteSectionVM> PaletteSections { get; private set; } = new();

      public void SetHighlight(string key) {
         if (hlSlot == key) return;
         hlSlot = key;
         if (view == "map") RenderViewer();
      }

      private void RenderPalettes() {
         var input = Input();
         var sections = new List<PaletteSectionVM>();
         if (addMode && existing?.HasSecondary == true) {
            var res = result != null && result.Add ? result : null;
            foreach (var g in G.Both) {
               var section = new PaletteSectionVM { Title = g == G.P ? "Primario · condivise con tutte le mappe (sola lettura)" : "Secondario · colori nuovi nei posti liberi" };
               int a = limits.FirstSlot(g), b = a + limits.MaxPals(g);
               for (int s = a; s < b; s++) {
                  var pal = res != null ? res.Groups[G.S].Pals[s] : existing.Pal(s);
                  if (pal == null) continue;
                  HashSet<int> used = g == G.S ? (existing.Groups[G.S].UsedIdx.TryGetValue(s, out var u) ? u : new HashSet<int>()) : null;
                  var nw = res != null ? res.Groups[G.S].Added[s].ToDictionary(x => x.idx, x => x.color) : new Dictionary<int, int>();
                  var users = res != null ? res.Imgs.Where(im => im.PalsUsed.Any(p => p.B == s)).Select(im => im.Img.Name).ToList() : new List<string>();
                  var sw = new List<SwatchVM>();
                  for (int i = 0; i < 16; i++) {
                     if (i == 0) { sw.Add(new SwatchVM { Kind = "tr", Tip = "0: trasparenza" }); continue; }
                     var isNew = nw.ContainsKey(i); var un = !isNew && used != null && !used.Contains(i);
                     sw.Add(new SwatchVM { Hex = GbaHex(pal[i]), Kind = isNew ? "new" : un ? "unused" : "", Tip = $"{i}: {GbaHex(pal[i])}" + (isNew ? " · NUOVO colore" : un ? " · nessun blocco lo usa: posto libero" : "") });
                  }
                  string info = g == G.P ? "usabile così com'è (colori in comune)" : used.Count > 0 ? $"{used.Count}/15 colori usati dai blocchi · {15 - used.Count} liberi" : "nessun blocco la usa: palette libera";
                  if (nw.Count > 0) info = $"{nw.Count} colori nuovi · " + info;
                  if (users.Count > 0) info += " · usata da " + string.Join(", ", users);
                  section.Rows.Add(new PaletteRowVM { Label = s.ToString(), Dot = SlotColors[s % SlotColors.Length], Swatches = sw, Info = info, InUse = users.Count > 0, HighlightKey = "S" + s });
               }
               sections.Add(section);
            }
            if (res != null && res.Groups[G.S].Extra > 0) {
               var gr = res.Groups[G.S];
               var section = new PaletteSectionVM { Title = "Non entra nelle palette esistenti (vedi Consigli):", Kind = "bad" };
               for (int b = limits.TotalPals; b < gr.Bins.Count; b++) {
                  var sw = new List<SwatchVM>();
                  for (int i = 0; i < 16; i++) sw.Add(i == 0 ? new SwatchVM { Kind = "tr" } : i <= gr.Bins[b].Length ? new SwatchVM { Hex = GbaHex(gr.Pals[b][i]) } : new SwatchVM { Kind = "free" });
                  var users = res.Imgs.Where(im => im.PalsUsed.Any(p => p.B == b)).Select(im => im.Img.Name);
                  section.Rows.Add(new PaletteRowVM { Label = "fuori", Dot = ExtraColor, Over = true, Swatches = sw, Info = $"{gr.Bins[b].Length} colori · {string.Join(", ", users)}", HighlightKey = "S" + b });
               }
               sections.Add(section);
            }
         } else if (result != null) {
            foreach (var g in G.Both) {
               var gr = result.Groups[g];
               if (gr.Bins.Count == 0) continue;
               var section = new PaletteSectionVM { Title = G.Name(g) };
               for (int b = 0; b < gr.Pals.Count; b++) {
                  var sw = new List<SwatchVM>();
                  for (int i = 0; i < 16; i++) {
                     if (i == 0) sw.Add(new SwatchVM { Kind = "tr", Tip = "0: trasparenza" });
                     else if (i <= gr.Bins[b].Length) sw.Add(new SwatchVM { Hex = GbaHex(gr.Pals[b][i]), Tip = $"{i}: {GbaHex(gr.Pals[b][i])} (GBA {gr.Pals[b][i]:X4})" });
                     else sw.Add(new SwatchVM { Kind = "free", Tip = i + ": libero" });
                  }
                  var bb = b;
                  var users = result.Imgs.Where(im => im.PalsUsed.Any(p => p.G == g && p.B == bb)).Select(im => im.Img.Name).ToList();
                  var over = StudioEngine.SlotOf(input, g, b) < 0;
                  section.Rows.Add(new PaletteRowVM {
                     Label = StudioEngine.SlotLabel(input, g, b), Dot = SlotColor(input, g, b), Over = over, Swatches = sw,
                     Info = $"{gr.Bins[b].Length}/15 colori · {string.Join(", ", users)}" + (over ? " · fuori budget!" : ""), HighlightKey = G.Letter(g) + b,
                  });
               }
               sections.Add(section);
            }
         }
         PaletteSections = sections;
         NotifyPropertyChanged(nameof(PaletteSections));
      }

      #endregion
   }
}
