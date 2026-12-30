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
      private bool addMode, shapeLayout, perTile;
      private bool keepBehavior = true;
      private PlaceMode placeMode;
      private static bool autoReduce = true;   // the same for every tab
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
         // while the pixel editor is open, Ctrl+Z / Ctrl+Y undo the brush strokes; otherwise the changes to the ROM
         undo = new StubCommand {
            CanExecute = _ => EditUndoAvailable || PlaceUndoAvailable || viewPort.ChangeHistory.Undo.CanExecute(null),
            Execute = _ => { if (EditUndoAvailable) { EditUndo(); return; } if (PlaceUndoAvailable) { UndoPlace(); return; } viewPort.ChangeHistory.Undo.Execute(null); AfterHistoryChange(); },
         };
         redo = new StubCommand {
            CanExecute = _ => EditRedoAvailable || viewPort.ChangeHistory.Redo.CanExecute(null),
            Execute = _ => { if (EditRedoAvailable) { EditRedo(); return; } viewPort.ChangeHistory.Redo.Execute(null); AfterHistoryChange(); },
         };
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
         InitEditorCommands();
         InitBackgroundCommands();
         InitPlaceCommands();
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
               parts.Add($"{G.Name(g)} {raw.StructAddress:X6}: {existing.TilesOf(g).Length} tile, {raw.BlockCount} blocchi, usato da {Users(g)} layout");
            }
            return string.Join("   ·   ", parts);
         }
      }

      /// <summary> Layouts using a tileset of this map (for the primary, every layout pointing to it). </summary>
      private int Users(int g) {
         var raw = existing?.Raw[g];
         if (raw == null) return 1;
         return g == G.P && addMode && images.Any(i => i.Target == G.P) && existing.Share.Valid ? Math.Max(raw.Users, existing.Share.Layouts) : raw.Users;
      }

      /// <summary> Where the graphics go: which tileset each image changes, and how many maps see it. </summary>
      public string TargetSummary {
         get {
            if (existing == null) return "";
            if (images.Count == 0) return addMode
               ? $"Su ogni immagine scegli dove va: Secondario (cambia le {existing.Raw[G.S].Users} mappe che usano questo secondario) o Primario (condiviso da quasi tutte le mappe: va solo nei suoi posti liberi)."
               : "Su ogni immagine scegli se fa parte del nuovo tileset primario o secondario.";
            var parts = new List<string>();
            foreach (var g in G.Both) {
               var names = images.Where(i => i.Target == g).Select(i => i.Name).ToList();
               if (names.Count == 0) continue;
               var where = !addMode ? $"nuovo {G.Name(g).ToLowerInvariant()}"
                  : g == G.P ? $"PRIMARIO, posti liberi (lo vedono tutte le {Users(G.P)} mappe che lo usano)"
                  : $"secondario ({Users(G.S)} {(Users(G.S) == 1 ? "mappa" : "mappe")})";
               parts.Add($"{string.Join(", ", names.Take(4))}{(names.Count > 4 ? $" +{names.Count - 4}" : "")} → {where}");
            }
            return "Dove va la grafica: " + string.Join("   ·   ", parts);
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
         var into = images.Any(i => i.Target == G.P) ? (images.Any(i => i.Target == G.S) ? "nel primario e nel secondario esistenti" : "nei posti liberi del primario") : "nel secondario esistente";
         ApplyProblems = probs.Count == 0 ? (addMode ? $"Pronto: la nuova grafica entra {into}." : "Pronto: entra tutto nei limiti.") : "Prima sistema: " + string.Join(" · ", probs);
         NotifyPropertiesChanged(nameof(CanApply), nameof(ApplyProblems), nameof(ExistingInfo), nameof(TargetSummary), nameof(CanAddMode), nameof(HasRestore), nameof(ApplyLabel), nameof(AddMode), nameof(NewMode));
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
         ForgetEdits(img.Id);
         ownBg.Remove(img.Id);
         bgCands.RemoveAll(c => c.imageId == img.Id);
         foreach (var o in images) if (o.Bg != null && !o.Bg.Existing && o.Bg.ImageId == img.Id) o.Bg = null;
         for (int i = decisions.Count - 1; i >= 0; i--) {
            var d = decisions[i];
            if (d.Kind == DecisionKind.Sub) {
               var subs = d.Subs.Where(s => s.ImageId != img.Id).ToList();
               if (subs.Count == 0) decisions.RemoveAt(i);
               else if (subs.Count != d.Subs.Count) decisions[i] = new Decision { Id = d.Id, Kind = d.Kind, Subs = subs, Label = d.Label };
            } else if ((d.Kind == DecisionKind.Overflow || d.Kind == DecisionKind.PalSplit) && d.ImageId == img.Id) decisions.RemoveAt(i);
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
            var parts = G.Both.Where(g => images.Any(i => i.Target == g)).Select(g => $"{G.Name(g)}: {StudioEngine.Stats(input, result, g).Blocks} blocchi");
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
            var plan = im != null && !result.PerTile && result.Plans.TryGetValue(img.Id, out var pp) ? pp : null;
            if (im != null) {
               if (plan == null) {
                  chips.Add(new ChipVM { Text = im.Ncol + " colori" });
                  foreach (var b in im.PalsUsed.Take(6)) chips.Add(new ChipVM { Text = "pal " + StudioEngine.SlotLabel(input, b.G, b.B), Dot = SlotColor(input, b.G, b.B), Tip = "Palette usata" });
                  if (im.PalsUsed.Count > 6) chips.Add(new ChipVM { Text = $"+{im.PalsUsed.Count - 6} palette" });
               }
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
               ShowTarget = true, IsPrimary = img.Target == G.P,
               ColorOptions = im == null || plan == null ? new() : ColorOptionsFor(im, plan), ColorChanged = id => SetColors(captured, id),
               TargetNote = !addMode ? null : img.Target == G.P ? $"nei posti liberi del primario: lo vedono tutte le {Users(G.P)} mappe che lo usano" : $"nel secondario esistente ({Users(G.S)} {(Users(G.S) == 1 ? "mappa" : "mappe")})",
               TransColor = img.Trans == TransMode.Color ? $"#{img.TransR:X2}{img.TransG:X2}{img.TransB:X2}" : null,
               Chips = chips,
               PalNote = plan == null ? null : PlanNote(plan), PalNoteKind = plan != null && (plan.Natural > 1 && !plan.Decided || plan.Auto && CostLevel(plan.MaxD) >= 2) ? "warn" : "faint",
               Parts = plan == null ? new List<PartVM>() : plan.Parts.Select(p => PartCard(input, img, plan, p)).ToList(),
               Select = new StudioCommand(() => { selected = captured.Id; RenderAll(); }),
               SetPrimary = new StudioCommand(() => SetTarget(captured, G.P)),
               SetSecondary = new StudioCommand(() => SetTarget(captured, G.S)),
               Remove = new StudioCommand(() => RemoveImage(captured)),
               TransChanged = i => SetTrans(captured, i),
            };
            card.InitColor(ColorChoice(img, plan));
            card.InitTransIndex(img.Trans == TransMode.Alpha ? 0 : img.Trans == TransMode.Color ? 1 : 2);
            cards.Add(card);
         }
         ImageCards = cards;
         NotifyPropertiesChanged(nameof(ImageCards), nameof(HasImages), nameof(ImageCount));
      }

      // the palette slots, block positions and existing background of the other tileset no longer apply
      private void SetTarget(StudioImage img, int g) {
         if (img.Target == g) return;
         img.Target = g;
         img.PartSlot.Clear();
         img.Place = null; img.Manual.Clear(); held = null;
         if (img.Bg != null && img.Bg.Existing && img.Bg.Group == G.S && g == G.P) { img.Bg = null; ownBg.Remove(img.Id); }
         if (g == G.P && addMode && !existing.Share.Valid) RaiseError("Non riesco a capire quali mappe usano il primario: " + existing.Share.Error);
         Recompute();
      }

      // "colours" menu of a picture: 0 = automatic, n < 1000 = n palettes, 1000 + n = n colours in one palette
      private List<NamedOption> ColorOptionsFor(ImgResult im, ImgPalPlan plan) {
         var list = new List<NamedOption>();
         var over = plan.Colors > Cap;
         list.Add(new NamedOption { Id = 0, Name = !over ? $"tutti i {plan.Colors} colori" : autoReduce ? $"auto: {Cap} colori, 1 palette" : "auto: decidi nei Consigli" });
         if (over) {
            var n = Math.Max(2, plan.Natural);
            list.Add(new NamedOption { Id = n, Name = $"tutti i {plan.Colors} colori · {n} palette" });
            for (int k = n - 1; k >= 2; k--) list.Add(new NamedOption { Id = k, Name = $"{k} palette (unisce i più simili)" });
         }
         foreach (var m in new[] { Cap, 12, 10, 8, 6, 4 }) if (m < plan.Colors) list.Add(new NamedOption { Id = 1000 + m, Name = $"{m} colori · 1 palette" });
         if (!list.Any(o => o.Id == ColorChoice(im.Img, plan))) list.Add(new NamedOption { Id = ColorChoice(im.Img, plan), Name = $"{plan.Wanted} palette" });
         return list;
      }
      private int ColorChoice(StudioImage img, ImgPalPlan plan) {
         var d = decisions.LastOrDefault(x => x.Kind == DecisionKind.PalSplit && x.ImageId == img.Id);
         return d == null || plan == null ? 0 : d.N == 1 ? 1000 + d.Max : d.N;
      }
      private void SetColors(StudioImage img, int id) {
         Post(() => {
            if (id == 0) {
               decisions.RemoveAll(d => d.Kind == DecisionKind.PalSplit && d.ImageId == img.Id);
               img.PartSlot.Clear();
               Recompute();
               return;
            }
            var one = id >= 1000;
            ApplyDecision(new Decision { Kind = DecisionKind.PalSplit, ImageId = img.Id, N = one ? 1 : id, Max = one ? id - 1000 : Cap, Label = one ? $"{img.Name}: ridotta a {id - 1000} colori (1 palette)" : $"{img.Name}: divisa in {id} palette" });
         });
      }

      /// <summary> Pictures with more than 15 colours are reduced to one palette by themselves. </summary>
      public bool AutoReduce { get => autoReduce; set { if (autoReduce == value) return; autoReduce = value; NotifyPropertyChanged(); ignored.RemoveWhere(s => s.StartsWith("autoReduced") || s.StartsWith("imgSplit")); Recompute(); } }

      private static string PlanNote(ImgPalPlan plan) {
         if (plan.Parts.Count == 0) return "vuota (tutta trasparente)";
         if (plan.Decided && plan.Wanted == 1 && plan.Merges.Count > 0) return $"{plan.Colors} colori → {plan.Colors - plan.Merges.Count}{(plan.Auto ? ", ridotti da soli" : "")} · 1 palette · {CostLabel(plan.MaxD)}";
         if (plan.Natural <= 1) return $"{plan.Colors} colori · 1 palette";
         if (!plan.Decided) return $"{plan.Colors} colori · divisa in {plan.Parts.Count} palette per ora (decidi nei Consigli)";
         var merged = plan.Merges.Count > 0 ? $" ({plan.Merges.Count} colori uniti)" : "";
         return plan.Parts.Count == 1 ? $"{plan.Colors} colori ridotti a una palette{merged}" : $"{plan.Colors} colori · divisa in {plan.Parts.Count} palette{merged}";
      }

      // slots a part can go to, with how much room each one has
      private PartVM PartCard(StudioInput input, StudioImage img, ImgPalPlan plan, ImgPart p) {
         var bin = p.Bin;
         var outside = bin != null && result.Add && bin.Value.B >= limits.TotalPals;
         var now = bin == null ? "?" : outside ? "fuori" : StudioEngine.SlotLabel(input, bin.Value.G, bin.Value.B);
         var opts = new List<NamedOption> { new() { Id = -1, Name = outside ? "auto → non entra" : $"auto → pal {now}" } };
         int g = img.Target;
         int a = limits.FirstSlot(g), b = limits.FirstSlot(g) + limits.MaxPals(g);
         var fixedBins = addMode && result.Add ? result.Groups[G.S].Fixed : null;
         for (int s = a; s < b; s++) {
            var hint = "";
            if (fixedBins != null && s < fixedBins.Count && fixedBins[s].Usable && !fixedBins[s].ReadOnly) {
               var f = fixedBins[s];
               hint = f.Overwritten ? " · sovrascrivibile" : f.UsedIdx.Count >= 15 ? " · piena" : $" · {15 - f.UsedIdx.Count} posti liberi";
            }
            opts.Add(new NamedOption { Id = s, Name = $"pal {s}{hint}" });
         }
         string note = null, kind = "";
         if (p.PinFailed) { note = $"Non entra nella palette {p.Pin}: vedi Consigli."; kind = "bad"; }
         else if (outside) { note = "Non entra nelle palette esistenti: vedi Consigli."; kind = "bad"; }
         var vm = new PartVM {
            Label = (plan.Parts.Count > 1 ? p.Letter + " · " : "") + $"{p.Colors.Length} colori",
            Dot = bin == null || outside ? ExtraColor : SlotColor(input, bin.Value.G, bin.Value.B), Kind = kind, Note = note, Options = opts,
            Changed = id => SetPartPin(img, p.Index, id),
         };
         vm.InitSelected(opts.FirstOrDefault(o => o.Id == p.Pin) ?? opts[0]);
         return vm;
      }

      private void SetPartPin(StudioImage img, int part, int slot) {
         if (slot < 0) { if (!img.PartSlot.Remove(part)) return; }
         else { if (img.PartSlot.TryGetValue(part, out var old) && old == slot) return; img.PartSlot[part] = slot; }
         Post(Recompute);
      }

      #endregion

      #region Decisions

      public List<DecisionVM> DecisionItems { get; private set; } = new();
      public bool HasDecisions => DecisionItems.Count > 0;

      private void ApplyDecision(Decision d, bool recompute = true) {
         if (d.Kind == DecisionKind.PalSplit) {
            decisions.RemoveAll(x => x.Kind == DecisionKind.PalSplit && x.ImageId == d.ImageId);
            images.FirstOrDefault(i => i.Id == d.ImageId)?.PartSlot.Clear();   // the parts change: the old choices no longer apply
         }
         if (d.Kind == DecisionKind.Overwrite && decisions.Any(x => x.Kind == DecisionKind.Overwrite && x.Slot == d.Slot)) { if (recompute) Recompute(); return; }
         d.Id = nextDecisionId++; decisions.Add(d);
         if (recompute) Recompute();
      }

      private void RevokeDecision(int id) {
         var d = decisions.FirstOrDefault(x => x.Id == id);
         if (d == null) return;
         decisions.Remove(d);
         if (d.Kind == DecisionKind.PalSplit) images.FirstOrDefault(i => i.Id == d.ImageId)?.PartSlot.Clear();
         Recompute();
      }

      private string DecisionLabel(Decision d) {
         if (d.Kind != DecisionKind.Overwrite) return d.Label ?? d.Kind.ToString();
         var sc = result != null && result.SlotChanges.TryGetValue(d.Slot, out var c) ? c : null;
         if (sc == null) return $"Palette {d.Slot} sovrascrivibile (per ora nessun colore sostituito)";
         return $"Palette {d.Slot}{(d.Slot < limits.PrimaryPals ? " del primario" : "")} sovrascritta: {sc.ChangedIdx.Count} colori sostituiti, {ChangedText(sc)}";
      }

      private static string ChangedText(SlotChange sc) =>
         $"{sc.Blocks.Count} blocchi esistenti cambiano colore" + (sc.OtherBlocks > 0 ? $" (+{sc.OtherBlocks} in altri {sc.OtherTilesets} tileset secondari che usano il primario)" : "");

      private void RenderDecisions() {
         DecisionItems = decisions.Select(d => {
            var id = d.Id;
            return new DecisionVM { Label = DecisionLabel(d), Revoke = new StudioCommand(() => RevokeDecision(id)) };
         }).ToList();
         NotifyPropertiesChanged(nameof(DecisionItems), nameof(HasDecisions));
      }

      #endregion

      #region Pipeline

      private StudioInput Input() => new() {
         Images = images, Decisions = decisions, AddMode = addMode, ShapeLayout = shapeLayout, PlaceMode = placeMode, KeepBehavior = keepBehavior, AutoReduce = autoReduce,
         PerTile = perTile, Existing = existing, Limits = limits,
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
            ApplyCommonBg();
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
         RenderBackground();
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
            var fixedBins = result?.Groups[G.S].Fixed ?? StudioEngine.ExistingBins(input);
            var ex = result?.Free ?? existing;   // without the blocks being replaced
            foreach (var g in new[] { G.S, G.P }) {
               if (g == G.P && !images.Any(i => i.Target == G.P)) continue;
               var gi = existing.Groups[g];
               int exT = existing.TilesOf(g).Length;
               int maxT = Math.Max(limits.UsableTiles(g), exT), maxB = limits.MaxBlocks(g);
               var share = g == G.P ? existing.Share : null;
               var unusedT = g == G.P ? ex.UnusedPrimaryTiles().Count : ex.Groups[g].UnusedTiles.Count;
               int exB = g == G.P ? Enumerable.Range(0, maxB).Count(b => !existing.BlockFree(g, b)) : Enumerable.Range(0, gi.Blocks.Count).Count(b => !existing.BlockFree(g, b));
               var st = result != null ? StudioEngine.Stats(input, result, g) : new GroupStats();
               int a = limits.FirstSlot(g), z = a + limits.MaxPals(g);
               var freeCols = fixedBins.Where(f => f.Usable && !f.ReadOnly && f.Slot >= a && f.Slot < z).Sum(f => f.Overwritten ? 15 : 15 - f.UsedIdx.Count);
               var keepUnused = g == G.S && decisions.Any(d => d.Kind == DecisionKind.KeepUnused);
               var exUsed = keepUnused ? exT : Math.Max(0, exT - unusedT);
               var tUsed = exUsed + st.Tiles;
               int bTot = exB + st.Blocks;
               bool overT = (g == G.P ? st.Tiles > unusedT + Math.Max(0, maxT - exT) : exT + st.Tiles - st.Recycled > maxT), overB = bTot > maxB || st.UnplacedBlocks > 0, overP = st.Pals > 0, pend = st.Conflicts > 0;
               string status, kind;
               if (result == null) (status, kind) = ("solo esistente", "");
               else if (g == G.P && share?.Valid != true) (status, kind) = ("non leggibile", "bad");
               else if (overT || overB || overP) (status, kind) = ("non ci sta", "bad");
               else if (pend) (status, kind) = ("da confermare", "warn");
               else (status, kind) = ("ci sta", "ok");
               var grp = new BudgetGroupVM { Title = g == G.P ? "Primario esistente (condiviso)" : "Secondario esistente", Status = status, StatusKind = kind };
               if (g == G.P) {
                  if (share?.Valid == true) grp.Notes.Add(new NoteVM { Text = $"Usato da {share.Layouts} layout con {share.Secondaries + 1} secondari diversi: un tile, un colore o un blocco del primario è libero solo se nessuna di queste mappe lo usa.", Kind = "warn" });
                  else grp.Notes.Add(new NoteVM { Text = "Non riesco a leggere quali mappe usano il primario: " + share?.Error, Kind = "bad" });
               }
               grp.Rows.Add(Bar("Tile", exUsed, st.Tiles, maxT, $"{exUsed}+{st.Tiles} / {maxT}", overT ? "bad" : tUsed > maxT * .9 ? "warn" : ""));
               if (!keepUnused && unusedT > 0) grp.Notes.Add(new NoteVM { Text = g == G.P ? $"{unusedT} tile del primario non li usa nessun blocco di nessuna mappa: sono i posti liberi." : $"{exUsed} tile usati dai blocchi esistenti; gli altri {exT - exUsed} non li usa nessun blocco e contano come liberi.", Kind = "faint" });
               if (st.Recycled > 0 && g == G.S) grp.Notes.Add(new NoteVM { Text = $"{st.Recycled} tile nuovi messi nei posti liberi del tileset (tile che nessun blocco usa).", Kind = "faint" });
               grp.Rows.Add(Bar("Blocchi", exB, st.Blocks, maxB, $"{exB}+{st.Blocks} / {maxB}", overB ? "bad" : bTot > maxB * .9 ? "warn" : ""));
               if (g == G.P) grp.Notes.Add(new NoteVM { Text = $"{maxB - exB} blocchi del primario liberi (vuoti e non messi in nessuna mappa).", Kind = "faint" });
               if (st.Overwrite > 0) {
                  var freed = unusedT - (g == G.P ? existing.UnusedPrimaryTiles().Count : gi.UnusedTiles.Count);
                  grp.Notes.Add(new NoteVM { Text = $"{st.Overwrite} blocchi nuovi finiscono al posto di blocchi esistenti" + (g == G.P ? $": cambiano in tutte le {Users(G.P)} mappe." : ".") + (freed > 0 ? $" Si liberano {freed} tile che usavano solo loro." : ""), Kind = "warn" });
               }
               if (st.UnplacedBlocks > 0) grp.Notes.Add(new NoteVM { Text = placeMode == PlaceMode.Manual ? $"{st.UnplacedBlocks} blocchi nuovi ancora da piazzare (scheda Generato)." : $"{st.UnplacedBlocks} blocchi nuovi non trovano posto.", Kind = "bad" });
               grp.Rows.Add(Bar("Colori", 0, st.Colors, Math.Max(1, freeCols), $"{st.Colors} / {freeCols} liberi", st.Colors > freeCols ? "bad" : ""));
               grp.Notes.Add(new NoteVM { Text = g == G.P
                  ? $"Colori nuovi nei posti liberi delle palette 0–{limits.PrimaryPals - 1} (liberi in tutte le mappe), o in quelle che scegli di sovrascrivere."
                  : $"Colori nuovi scritti nei posti liberi delle palette {limits.PrimaryPals}–{limits.TotalPals - 1} (e in quelle che scegli di sovrascrivere). Le palette 0–{limits.PrimaryPals - 1} del primario le usa solo coi colori che hanno già.", Kind = "faint" });
               if (result != null) foreach (var sc in result.SlotChanges.Values.Where(c => c.Slot >= a && c.Slot < z).OrderBy(c => c.Slot))
                  grp.Notes.Add(new NoteVM { Text = $"Palette {sc.Slot} sovrascritta: {sc.ChangedIdx.Count} colori sostituiti, {ChangedText(sc)} (in Generato hanno il bordo arancione).", Kind = sc.AllBlocks > 0 ? "warn" : "faint" });
               if (overP) grp.Notes.Add(new NoteVM { Text = perTile ? $"Servirebbero {st.Pals} palette in più: una parte della grafica non entra nelle palette esistenti (vedi Consigli)." : "Una parte della grafica non entra nelle palette esistenti: nei Consigli puoi sovrascriverne una.", Kind = "bad" });
               list.Add(grp);
            }
         } else {
            foreach (var g in G.Both) {
               var has = result != null && images.Any(i => i.Target == g);
               var st = has ? StudioEngine.Stats(input, result, g) : new GroupStats();
               int maxT = limits.UsableTiles(g), maxB = limits.MaxBlocks(g), maxP = limits.MaxPals(g);
               bool overT = st.Tiles > maxT, overP = st.Pals > maxP, overB = st.Blocks > maxB;
               var grp = new BudgetGroupVM {
                  Title = G.Name(g),
                  Status = !has ? "vuoto" : (overT || overP || overB) ? "fuori budget" : "ci sta",
                  StatusKind = !has ? "" : (overT || overP || overB) ? "bad" : "ok",
               };
               grp.Rows.Add(Bar("Tile", 0, st.Tiles, maxT, $"{st.Tiles} / {maxT}", overT ? "bad" : st.Tiles > maxT * .85 ? "warn" : ""));
               grp.Rows.Add(Bar("Blocchi", 0, st.Blocks, maxB, $"{st.Blocks} / {maxB}", overB ? "bad" : st.Blocks > maxB * .85 ? "warn" : ""));
               var cells = new List<string>();
               var bins = has ? result.Groups[g].Bins : new List<int[]>();
               for (int i = 0; i < Math.Max(maxP, bins.Count); i++) cells.Add(i < bins.Count && bins[i].Length > 0 ? (i < maxP ? SlotColors[(limits.FirstSlot(g) + i) % SlotColors.Length] : ExtraColor) : null);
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
            var ex = res?.Free ?? existing;   // without the blocks being replaced
            var addP = input.AddPrimary && existing.Share.Valid;
            foreach (var g in G.Both) {
               var section = new PaletteSectionVM { Title = g == G.P
                  ? (addP ? $"Primario · condiviso da {Users(G.P)} mappe: colori nuovi solo nei posti liberi in tutte, oppure sovrascrivi" : "Primario · condivise con tutte le mappe (sola lettura: metti un'immagine nel Primario per aggiungere colori)")
                  : "Secondario · colori nuovi nei posti liberi, oppure sovrascrivi una palette" };
               int a = limits.FirstSlot(g), b = a + limits.MaxPals(g);
               var over = input.OverwrittenSlots;
               for (int s = a; s < b; s++) {
                  var old = existing.Pal(s);
                  var pal = res != null ? res.Groups[G.S].Pals[s] : old;
                  if (pal == null) continue;
                  HashSet<int> used = g == G.S ? (ex.Groups[G.S].UsedIdx.TryGetValue(s, out var u) ? u : new HashSet<int>()) : addP ? ex.PrimaryUsedIdx(s) : null;
                  var nw = res != null ? res.Groups[G.S].Added[s].ToDictionary(x => x.idx, x => x.color) : new Dictionary<int, int>();
                  var sc = res != null && res.SlotChanges.TryGetValue(s, out var scv) ? scv : null;
                  var users = res == null ? new List<string>() : perTile ? res.Imgs.Where(im => im.PalsUsed.Any(p => p.B == s)).Select(im => im.Img.Name).ToList()
                     : res.Parts.Where(p => p.Bin != null && p.Bin.Value.G == G.S && p.Bin.Value.B == s).Select(p => StudioEngine.PartName(res, p)).ToList();
                  var sw = new List<SwatchVM>();
                  for (int i = 0; i < 16; i++) {
                     if (i == 0) { sw.Add(new SwatchVM { Kind = "tr", Tip = "0: trasparenza" }); continue; }
                     var isNew = nw.ContainsKey(i); var un = !isNew && used != null && !used.Contains(i);
                     var replaced = isNew && used != null && used.Contains(i) && old[i] != pal[i];
                     var tip = $"{i}: {GbaHex(pal[i])}" + (replaced ? $" · SOSTITUISCE {GbaHex(old[i])}: i blocchi che lo usavano cambiano colore" : isNew ? " · NUOVO colore" : un ? " · nessun blocco lo usa: posto libero" : "");
                     sw.Add(new SwatchVM { Hex = GbaHex(pal[i]), Kind = replaced ? "replaced" : isNew ? "new" : un ? "unused" : "", Tip = tip });
                  }
                  var nBlocks = g == G.S ? ex.SlotBlocks(s) : addP ? ex.PrimarySlotBlocks(s) : 0;
                  string info = used == null ? "usabile così com'è (colori in comune)" : used.Count > 0 ? $"{used.Count}/15 colori usati da {nBlocks} blocchi{(g == G.P ? " (di tutte le mappe)" : "")} · {15 - used.Count} liberi" : "nessun blocco la usa: palette libera";
                  var infoKind = "";
                  if (sc != null && sc.Overwritten) { info = $"SOVRASCRITTA · {sc.ChangedIdx.Count} colori sostituiti · {ChangedText(sc)}"; infoKind = sc.AllBlocks > 0 ? "warn" : ""; }
                  else if (over.Contains(s)) { info = "sovrascrivibile · per ora nessun colore sostituito · " + info; }
                  else if (nw.Count > 0) info = $"{nw.Count} colori nuovi · " + info;
                  if (users.Count > 0) info += " · qui: " + string.Join(", ", users);
                  var slot = s;
                  var canOver = res != null && used != null && (used.Count > 0 || over.Contains(s));   // a free palette has nothing to overwrite
                  section.Rows.Add(new PaletteRowVM {
                     Label = s.ToString(), Dot = SlotColors[s % SlotColors.Length], Swatches = sw, Info = info, InfoKind = infoKind, InUse = users.Count > 0, HighlightKey = "S" + s,
                     Overwritten = over.Contains(s),
                     ActionLabel = !canOver ? null : over.Contains(s) ? "Ripristina" : "Sovrascrivi",
                     ActionTip = over.Contains(s) ? "Torna a usare solo i posti liberi: i colori che usano i blocchi esistenti restano com'erano."
                        : $"Permetti alla nuova grafica di sostituire i colori di questa palette. I colori uguali restano al loro posto; gli altri prendono prima il posto dei colori usati da meno blocchi. I blocchi esistenti che usano i colori sostituiti cambiano colore ({nBlocks} blocchi usano questa palette)." +
                          (g == G.P ? $" ATTENZIONE: è una palette del primario, cambia in tutte le {Users(G.P)} mappe che lo usano." : ""),
                     Action = !canOver ? null : new StudioCommand(() => ToggleOverwrite(slot)),
                  });
               }
               sections.Add(section);
            }
            if (res != null && res.Groups[G.S].Extra > 0) {
               var gr = res.Groups[G.S];
               var section = new PaletteSectionVM { Title = "Non entra nelle palette esistenti (vedi Consigli):", Kind = "bad" };
               for (int b = limits.TotalPals; b < gr.Bins.Count; b++) {
                  var eg = StudioEngine.ExtraGroupOf(input, res, b);
                  var sw = new List<SwatchVM>();
                  for (int i = 0; i < 16; i++) sw.Add(i == 0 ? new SwatchVM { Kind = "tr" } : i <= gr.Bins[b].Length ? new SwatchVM { Hex = GbaHex(gr.Pals[b][i]) } : new SwatchVM { Kind = "free" });
                  var users = res.Imgs.Where(im => im.PalsUsed.Any(p => p.B == b)).Select(im => im.Img.Name);
                  section.Rows.Add(new PaletteRowVM { Label = "fuori", Dot = ExtraColor, Over = true, Swatches = sw, Info = $"{(input.AddPrimary ? (eg == G.P ? "primario · " : "secondario · ") : "")}{gr.Bins[b].Length} colori · {string.Join(", ", users)}", HighlightKey = "S" + b });
               }
               sections.Add(section);
            }
         } else if (result != null) {
            foreach (var g in G.Both) {
               var gr = result.Groups[g];
               if (gr.Bins.All(x => x.Length == 0)) continue;
               var section = new PaletteSectionVM { Title = G.Name(g) };
               for (int b = 0; b < gr.Pals.Count; b++) {
                  if (gr.Bins[b].Length == 0) continue;
                  var sw = new List<SwatchVM>();
                  for (int i = 0; i < 16; i++) {
                     if (i == 0) sw.Add(new SwatchVM { Kind = "tr", Tip = "0: trasparenza" });
                     else if (i <= gr.Bins[b].Length) sw.Add(new SwatchVM { Hex = GbaHex(gr.Pals[b][i]), Tip = $"{i}: {GbaHex(gr.Pals[b][i])} (GBA {gr.Pals[b][i]:X4})" });
                     else sw.Add(new SwatchVM { Kind = "free", Tip = i + ": libero" });
                  }
                  var bb = b;
                  var users = perTile ? result.Imgs.Where(im => im.PalsUsed.Any(p => p.G == g && p.B == bb)).Select(im => im.Img.Name).ToList()
                     : result.Parts.Where(p => p.Bin != null && p.Bin.Value.G == g && p.Bin.Value.B == bb).Select(p => StudioEngine.PartName(result, p)).ToList();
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
         NotifyPropertiesChanged(nameof(PaletteSections), nameof(PalPerImage), nameof(PalPerTile), nameof(PaletteHint));
      }

      private void ToggleOverwrite(int slot) {
         var d = decisions.FirstOrDefault(x => x.Kind == DecisionKind.Overwrite && x.Slot == slot);
         if (d != null) { RevokeDecision(d.Id); return; }
         ApplyDecision(new Decision { Kind = DecisionKind.Overwrite, Slot = slot });
      }

      /// <summary> Palettes per image (each image keeps its own palettes, split in parts when it has more than 15 colours) or tile by tile (old method). </summary>
      public bool PalPerImage { get => !perTile; set { if (value == !perTile) return; perTile = !value; NotifyPropertiesChanged(nameof(PalPerImage), nameof(PalPerTile)); Recompute(); } }
      public bool PalPerTile { get => perTile; set => PalPerImage = !value; }
      public string PaletteHint => perTile
         ? "Tile per tile: ogni tile 8×8 va nella palette dove costa meno, anche mescolando immagini diverse. Risparmia più palette, ma un'immagine può finire sparsa in tante palette."
         : "Per immagine: ogni immagine ha la sua palette (più immagini possono condividerla se ci stanno). Con più di 15 colori ti chiedo se dividerla in 2 o ridurre i colori. Scegli la palette di ogni parte dalla scheda dell'immagine.";

      #endregion
   }
}
