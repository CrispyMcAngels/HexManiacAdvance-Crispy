using HavenSoft.HexManiac.Core.Models;
using HavenSoft.HexManiac.Core.Models.Map;
using HavenSoft.HexManiac.Core.Models.TilesetStudio;
using HavenSoft.HexManiac.Core.ViewModels.Map;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy tileset animations: the editor tab, opened from the map editor.
// This file: the tab itself, what is being edited, undo, and saving. The rest is in .Frames.cs (frames) and .View.cs (pictures, new animations).
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public class AnimCardVM : ViewModelCore {
      public TileAnim Anim { get; init; }
      public string Title { get; init; }
      public string Meta { get; init; }
      public string Note { get; init; }
      public bool IsSelected { get; init; }
      public ICommand Select { get; init; }
      public ICommand Remove { get; init; }
      private StudioBitmap thumb;
      public StudioBitmap Thumb { get => thumb; set { thumb = value; NotifyPropertyChanged(); } }
   }

   public class AnimFrameVM {
      public string Label { get; init; }
      public string Tip { get; init; }
      public bool IsSelected { get; init; }
      public StudioBitmap Thumb { get; init; }
      public ICommand Select { get; init; }
   }

   public partial class TilesetAnimViewModel : ViewModelCore, ITabContent {
      private readonly IEditableViewPort viewPort;
      private readonly IFileSystem fs;
      private readonly BlockMapViewModel blockMap;
      private readonly StudioLimits limits;
      private readonly int bank, mapNum;

      private StudioExisting ex;
      private AnimRom rom;
      private readonly TilesetAnims[] before = new TilesetAnims[2], work = new TilesetAnims[2];   // as in the ROM / as edited here
      private ulong fingerprint;
      private int group = G.S, selected = -1, frame;
      private bool creating;
      private bool extendWrap;

      private record Snapshot(TilesetAnims[] Work, int Group, int Selected, int Frame, bool Creating);
      private readonly List<Snapshot> undoStack = new(), redoStack = new();
      private (TilesetAnims[] work, ulong fingerprint, int group, int selected)? lastApplied;   // to get the work back after Ctrl+Z on the ROM

      private TilesetAnims Work => work[group];
      private TileAnim Current => !creating && Work != null && selected >= 0 && selected < Work.Anims.Count ? Work.Anims[selected] : null;
      private bool Dirty(int g) => before[g] != null && !before[g].Same(work[g]);
      private bool AnyDirty => Dirty(G.P) || Dirty(G.S);

      public TilesetAnimViewModel(IEditableViewPort viewPort, IFileSystem fileSystem, BlockMapViewModel map, int block = -1) {
         this.viewPort = viewPort; fs = fileSystem; blockMap = map;
         bank = map.MapID / 1000; mapNum = map.MapID % 1000;
         limits = StudioExisting.LimitsFor(viewPort.Model);
         Save = viewPort.Save; SaveAs = viewPort.SaveAs; ExportBackup = viewPort.ExportBackup;
         // changes made here first, then the ones already written in the ROM
         undo = new StubCommand {
            CanExecute = _ => undoStack.Count > 0 || viewPort.ChangeHistory.Undo.CanExecute(null),
            Execute = _ => { if (undoStack.Count > 0) { Step(undoStack, redoStack); return; } viewPort.ChangeHistory.Undo.Execute(null); AfterHistoryChange(); },
         };
         redo = new StubCommand {
            CanExecute = _ => redoStack.Count > 0 || viewPort.ChangeHistory.Redo.CanExecute(null),
            Execute = _ => { if (redoStack.Count > 0) { Step(redoStack, undoStack); return; } viewPort.ChangeHistory.Redo.Execute(null); AfterHistoryChange(); },
         };
         viewPort.ChangeHistory.Undo.CanExecuteChanged += UndoWatcher;
         viewPort.ChangeHistory.Redo.CanExecuteChanged += RedoWatcher;
         close = new StubCommand {
            CanExecute = _ => true,
            Execute = _ => {
               viewPort.ChangeHistory.Undo.CanExecuteChanged -= UndoWatcher;
               viewPort.ChangeHistory.Redo.CanExecuteChanged -= RedoWatcher;
               Closed?.Invoke(this, EventArgs.Empty);
            },
         };
         ApplyCommand = new StudioCommand(Apply);
         ReloadCommand = new StudioCommand(() => { Load(); RaiseMessage("Animazioni rilette dalla ROM: le modifiche non salvate qui sono state tolte."); });
         RestoreCommand = new StudioCommand(RestoreLast);
         RestartCommand = new StudioCommand(() => Change(() => { work[group] = new TilesetAnims { Group = group, Callback = Work.Callback }; creating = true; selected = -1; }));
         NewCommand = new StudioCommand(() => { creating = true; Rebuild(); });
         InitFrameCommands();
         InitViewCommands();
         Load(block);
      }

      #region ITabContent

      private readonly StubCommand undo, redo, close;
      private void UndoWatcher(object sender, EventArgs e) => undo.RaiseCanExecuteChanged();
      private void RedoWatcher(object sender, EventArgs e) => redo.RaiseCanExecuteChanged();
      public string Name => $"Animazioni {bank}.{mapNum}";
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
      public event EventHandler ClearMessage { add { } remove { } }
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

      /// <summary> Called when the tab is shown again: the ROM may have changed meanwhile. </summary>
      public void Refresh() {
         if (ex == null || ReadFingerprint() == fingerprint) return;
         var lost = AnyDirty;
         Load();
         if (lost) RaiseError("Il tileset nella ROM è cambiato mentre lavoravi altrove: ho riletto le animazioni, e le modifiche non salvate qui sono state tolte.");
      }

      private void RaiseMessage(string text) { StatusText = text; StatusIsError = false; OnMessage?.Invoke(this, text); }
      private void RaiseError(string text) { StatusText = text; StatusIsError = true; OnError?.Invoke(this, text); }

      #endregion

      #region Loading and undo

      private static ulong Mix(StudioExisting e, IEnumerable<TilesetAnims> anims) => anims.Aggregate(e.Fingerprint, (h, a) => (h ^ a.Hash()) * 0x100000001B3);
      private ulong ReadFingerprint() {
         try {
            var layout = blockMap.GetLayout();
            var r = AnimRom.Find(viewPort.Model);
            return Mix(StudioExisting.Read(viewPort.Model, layout, limits), G.Both.Select(g => TilesetAnimReader.Read(viewPort.Model, layout, g, limits, r)));
         } catch { return 0; }
      }

      private void Load(int block = -1) {
         undoStack.Clear(); redoStack.Clear();
         try {
            var layout = blockMap.GetLayout();
            ex = StudioExisting.Read(viewPort.Model, layout, limits);
            rom = AnimRom.Find(viewPort.Model);
            foreach (var g in G.Both) {
               before[g] = TilesetAnimReader.Read(viewPort.Model, layout, g, limits, rom);
               foreach (var a in before[g].Anims) Arrange(a);
               work[g] = before[g].Clone();
            }
            fingerprint = Mix(ex, before);
            ReadMap(layout);
         } catch (Exception e) {
            ex = null;
            RaiseError($"{TilesetAnimWriter.Title}: non riesco a leggere i tileset della mappa ({e.Message}).");
            return;
         }
         if (!ex.HasSecondary) group = G.P;
         if (block >= 0) OpenBlock(block);
         else if (block == -1 && selected < 0 && Work.Anims.Count == 0 && work[1 - group].Anims.Count > 0) group = 1 - group;   // start where there is something to see
         if (selected >= Work.Anims.Count || selected < 0) selected = Work.Anims.Count > 0 && block < 0 ? 0 : -1;
         if (Work.Anims.Count == 0) creating = true;
         extendWrap = false;
         Rebuild();
         CenterPreview();
      }

      private Snapshot Snap() => new(work.Select(w => w.Clone()).ToArray(), group, selected, frame, creating);
      private void Step(List<Snapshot> from, List<Snapshot> to) {
         var s = from[^1]; from.RemoveAt(from.Count - 1);
         to.Add(Snap());
         (work[0], work[1], group, selected, frame, creating) = (s.Work[0], s.Work[1], s.Group, s.Selected, s.Frame, s.Creating);
         Rebuild();
      }
      private void Remember() {
         undoStack.Add(Snap()); redoStack.Clear();
         if (undoStack.Count > 200) undoStack.RemoveAt(0);
      }
      private void Change(Action action) { Remember(); action(); Rebuild(); }

      private void AfterHistoryChange() { blockMap.RefreshAfterTilesetStudio(); Load(); }

      #endregion

      #region Header

      public string Title => $"{TilesetAnimWriter.Title} · Mappa {bank}.{mapNum}";
      public string MapName => blockMap.FullName;
      public bool CanEdit => ex != null && TilesetAnimWriter.CanWrite(rom) && Work.Engine != AnimEngine.Unknown;
      public bool IsUnknown => ex != null && Work.Engine == AnimEngine.Unknown;
      public bool HasSecondary => ex?.HasSecondary == true;
      public bool PrimaryGroup { get => group == G.P; set { if (value) SetGroup(G.P); } }
      public bool SecondaryGroup { get => group == G.S; set { if (value) SetGroup(G.S); } }
      private void SetGroup(int g) {
         if (group == g || ex == null) return;
         group = g; frame = 0; selected = Work.Anims.Count > 0 ? 0 : -1; creating = selected < 0;
         ClearSelection();
         Rebuild();
         CenterPreview();
      }
      private int Users(int g) => g == G.P && ex.Share.Valid ? Math.Max(ex.Raw[g].Users, ex.Share.Layouts) : ex.Raw[g].Users;
      private static string Maps(int n) => n == 1 ? "1 mappa" : n + " mappe";

      public string GroupInfo => ex == null ? "" : $"Tileset {G.Name(group).ToLowerInvariant()} {ex.Raw[group].StructAddress:X6}, usato da {Maps(Users(group))}. " + (!TilesetAnimWriter.CanWrite(rom)
         ? "In questa ROM non trovo le routine delle tile animate: qui puoi solo guardare."
         : Work.Engine switch {
            AnimEngine.None => "Nella ROM non ha animazioni.",
            AnimEngine.Code => "Le animazioni sono scritte come codice del gioco: quando salvi una modifica diventano una tabella, con gli stessi disegni e gli stessi tempi." + (Work.SideEffects ? " Attenzione: " + Work.Problem : ""),
            AnimEngine.Table => "Le animazioni sono in una tabella di Advance Tile Animation Editor: resta in quel formato." + (Work.Problem != null ? " " + Work.Problem : ""),
            AnimEngine.Crispy => "Le animazioni sono in una tabella scritta da questo editor.",
            _ => "Non riesco a leggere le animazioni di questo tileset: " + Work.Problem + ".",
         });

      private string statusText;
      public string StatusText { get => statusText; private set { statusText = value; NotifyPropertyChanged(); } }
      private bool statusIsError;
      public bool StatusIsError { get => statusIsError; private set { statusIsError = value; NotifyPropertyChanged(); } }
      public string ApplyInfo { get; private set; }
      public bool CanApply { get; private set; }
      public bool HasRestore => lastApplied != null && !AnyDirty && lastApplied.Value.fingerprint == fingerprint;
      public ICommand ApplyCommand { get; }
      public ICommand ReloadCommand { get; }
      public ICommand RestoreCommand { get; }
      public ICommand RestartCommand { get; }
      public ICommand NewCommand { get; }

      public List<NoteVM> Notes { get; private set; } = new();
      public bool HasWrapChoice { get; private set; }
      public string WrapText { get; private set; }
      public bool ExtendWrap { get => extendWrap; set { if (extendWrap == value) return; extendWrap = value; RenderHeader(); } }

      private List<string> AllProblems() => G.Both.Where(Dirty).SelectMany(g => TilesetAnimWriter.Problems(rom, limits, before[g], work[g])).Distinct().ToList();

      private void RenderHeader() {
         var problems = AllProblems();
         CanApply = AnyDirty && problems.Count == 0;
         var names = string.Join(" e ", G.Both.Where(Dirty).Select(g => G.Name(g).ToLowerInvariant()));
         ApplyInfo = problems.Count > 0 ? "Prima sistema: " + string.Join(" · ", problems) : AnyDirty ? $"Modifiche da salvare nella ROM: {names}." : "Nessuna modifica da salvare.";

         var notes = new List<NoteVM>();
         var all = G.Both.SelectMany(g => work[g].Anims).ToList();
         var heavy = G.Both.Sum(g => TilesetAnimWriter.HeaviestTick(rom, work[g].Anims));
         if (TilesetAnimWriter.TooHeavy(heavy)) notes.Add(new NoteVM { Kind = "warn", Text = $"Fino a {heavy} tile copiate nello stesso istante: sono tante, in gioco lo schermo potrebbe sfarfallare. Provala, o accorcia le animazioni più grandi." });
         var jumping = TilesetAnimWriter.Jumping(rom, all);
         var better = jumping.Count > 0 ? TilesetAnimWriter.BetterWrap(rom, all) : 0;
         HasWrapChoice = better > 0;
         if (jumping.Count > 0) {
            var list = string.Join(", ", jumping.Select(a => TilesetAnimWriter.Name(a)));
            var why = $"Il contatore del gioco riparte ogni {rom.Wrap} tick ({Seconds(rom.Wrap)}): {list} non {(jumping.Count == 1 ? "finisce" : "finiscono")} il giro in tempo e {(jumping.Count == 1 ? "fa" : "fanno")} un piccolo salto.";
            notes.Add(new NoteVM { Kind = extendWrap && better > 0 ? "faint" : "warn", Text = why + (better > 0 ? "" : " Per evitarlo usa 2, 4, 8 o 16 fotogrammi.") });
            WrapText = $"Fai ripartire il contatore a {better} (vale per tutte le mappe, le altre animazioni non cambiano)";
         } else extendWrap = false;
         Notes = notes;
         NotifyPropertiesChanged(nameof(CanApply), nameof(ApplyInfo), nameof(HasRestore), nameof(GroupInfo), nameof(CanEdit), nameof(IsUnknown), nameof(HasSecondary), nameof(PrimaryGroup), nameof(SecondaryGroup),
            nameof(Notes), nameof(HasWrapChoice), nameof(WrapText), nameof(ExtendWrap));
         undo.RaiseCanExecuteChanged(); redo.RaiseCanExecuteChanged();
      }

      private static string Seconds(double ticks) => $"{ticks / 59.7275:0.0#} s";

      #endregion

      #region Saving

      private void Apply() {
         if (ex == null || !AnyDirty) { RaiseMessage("Non c'è niente da salvare."); return; }
         if (ReadFingerprint() != fingerprint) { Refresh(); return; }
         var problems = AllProblems();
         if (problems.Count > 0) { RaiseError("Prima sistema: " + string.Join(" · ", problems)); return; }
         var changes = G.Both.Where(Dirty).Select(g => (before[g], work[g])).ToList();
         var all = G.Both.SelectMany(g => work[g].Anims).ToList();
         StudioApplyResult r;
         try {
            r = TilesetAnimWriter.Apply(viewPort.Model, viewPort.ChangeHistory, fs, blockMap.GetLayout(), bank, mapNum, limits, ex, rom, changes, extendWrap ? TilesetAnimWriter.BetterWrap(rom, all) : 0);
         } catch (Exception e) {
            // half a change is worse than none
            viewPort.ChangeHistory.ChangeCompleted();
            if (viewPort.ChangeHistory.Undo.CanExecute(null) && ReadFingerprint() != fingerprint) viewPort.ChangeHistory.Undo.Execute(null);
            RaiseError("Errore durante la scrittura, ho rimesso la ROM com'era: " + e.Message);
            return;
         }
         if (!r.Done) { RaiseMessage(r.Message); return; }
         var tile = Current?.FirstTile ?? -1;
         lastApplied = (work.Select(w => w.Clone()).ToArray(), fingerprint, group, selected);
         blockMap.RefreshAfterTilesetStudio();
         Load(-2);
         SelectTile(tile);
         RaiseMessage(r.Message);
      }

      // tables can be written in another order: stay on the animation that was open
      private void SelectTile(int tile) {
         var i = Work.Anims.FindIndex(a => a.FirstTile == tile);
         if (i >= 0 && i != selected) { selected = i; Rebuild(); }
      }

      private void RestoreLast() {
         if (!HasRestore) return;
         var last = lastApplied.Value;
         Change(() => { for (int g = 0; g < 2; g++) work[g] = last.work[g].Clone(); group = last.group; selected = last.selected; creating = selected < 0; frame = 0; });
         RaiseMessage("Modifiche riprese: non sono ancora nella ROM.");
      }

      #endregion

      #region List

      public List<AnimCardVM> Cards { get; private set; } = new();

      private void RenderCards() {
         var list = new List<AnimCardVM>();
         for (int i = 0; i < Work.Anims.Count; i++) {
            var a = Work.Anims[i]; var index = i;
            var blocks = blocksOf.TryGetValue(a, out var b) ? b.Count : 0;
            list.Add(new AnimCardVM {
               Anim = a, IsSelected = a == Current,
               Title = $"Tile 0x{a.FirstTile:X3}–0x{a.FirstTile + a.TileCount - 1:X3}",
               Meta = a.Locked ? $"{a.TileCount} tile, opzioni speciali" : $"{a.Frames.Count} fotogrammi · {Seconds(a.Ticks)} l'uno",
               Note = blocks == 0 ? "nessun blocco di questa mappa la usa" : blocks == 1 ? "1 blocco" : blocks + " blocchi",
               Select = new StudioCommand(() => { creating = false; selected = index; frame = 0; Rebuild(); CenterPreview(); }),
               Remove = new StudioCommand(() => RemoveAnim(a)),
               Thumb = CardThumb(a),
            });
         }
         Cards = list;
         NotifyPropertyChanged(nameof(Cards));
      }

      private void RemoveAnim(TileAnim a) {
         Change(() => {
            var i = Work.Anims.IndexOf(a);
            Work.Anims.Remove(a);
            // colours added for it go too, if no other animation draws with them
            foreach (var key in Work.Colors.Keys.Where(k => !UsedByFrames(Work.Anims, k.slot).Contains(k.index)).ToList()) Work.Colors.Remove(key);
            if (selected >= i) selected = Math.Max(0, selected - 1);
            if (Work.Anims.Count == 0) { selected = -1; creating = true; }
            frame = 0;
         });
      }

      #endregion
   }
}
