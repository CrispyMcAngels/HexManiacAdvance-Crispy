using HavenSoft.HexManiac.Core.Models.TilesetStudio;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

// Crispy Tileset Studio: one background for every imported block (a block of the blockset, or of a picture), under or over the drawing.
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public partial class TilesetStudioViewModel {
      private const int CommonBgId = -2;
      private BgRef commonBg;                          // Top: which layer
      private bool commonBgTop;
      private readonly HashSet<int> ownBg = new();     // pictures with a background of their own (even "none")

      private void InitBackgroundCommands() {
         CommonBgPickCommand = new StudioCommand(() => StartBgPick(CommonBgId));
         CommonBgFromMapCommand = new StudioCommand(CommonBgFromMap);
         CommonBgClearCommand = new StudioCommand(() => SetCommonBg(null));
         CancelPickCommand = new StudioCommand(() => { pickExBg = false; pickBgFor = -1; RenderSheet(); });
      }

      public ICommand CommonBgPickCommand { get; private set; }
      public ICommand CommonBgFromMapCommand { get; private set; }
      public ICommand CommonBgClearCommand { get; private set; }
      public ICommand CancelPickCommand { get; private set; }

      public bool HasCommonBg => commonBg != null;
      public StudioBitmap CommonBgPreview { get; private set; }
      public string CommonBgLabel { get; private set; }
      public string CommonBgNote { get; private set; }
      public bool CommonBgBottom { get => !commonBgTop; set { if (value) SetCommonBgLayer(false); } }
      public bool CommonBgTop { get => commonBgTop; set { if (value) SetCommonBgLayer(true); } }
      private void SetCommonBgLayer(bool top) {
         if (commonBgTop == top) return;
         commonBgTop = top;
         if (commonBg != null) commonBg = commonBg with { Top = top };
         Recompute();
      }

      private void SetCommonBg(BgRef bg) {
         commonBg = bg == null ? null : bg with { Top = commonBgTop };
         Recompute();
      }

      private void StartBgPick(int who) {
         pickExBg = true; pickBgFor = who;
         sheetKind = "blocks"; RightTab = 2;
         if (who == CommonBgId || images.FirstOrDefault(i => i.Id == who)?.Target == G.P || !addMode) sheetGroup = G.P;   // the grass is usually there
         RenderSheet();
      }

      // the block selected in the map editor's block list
      private void CommonBgFromMap() {
         var n = viewPort.MapEditor?.DrawBlockIndex ?? -1;
         if (n < 0) { RaiseError("Nella mappa non c'è nessun blocco selezionato: scegline uno nella tavolozza dei blocchi, poi torna qui."); return; }
         int g = n < limits.PrimaryBlocks ? G.P : G.S;
         TakeBackground(CommonBgId, g, n - limits.BlockBase(g));
      }

      /// <summary> An existing block becomes the background of a picture (or of all of them). </summary>
      private bool TakeBackground(int who, int g, int slot) {
         var blocks = existing?.Groups[g].Blocks;
         if (blocks == null || slot < 0 || slot >= blocks.Count || blocks[slot].Empty) { RaiseError("Scegli un blocco che disegna qualcosa (es. l'erba)."); return false; }
         var num = Hex3(limits.BlockBase(g) + slot);
         if (who == CommonBgId) {
            var bg = new BgRef(true, slot, 0, 0, 0, g, commonBgTop);
            if (images.Count > 0 && !images.Any(i => StudioEngine.CanUseExisting(Input(), bg, i.Target))) { RaiseError(WhyNotBg(bg, null)); return false; }
            if (!addMode && g == G.S) { RaiseError(WhyNotBg(bg, null)); return false; }
            commonBg = bg;
            RaiseMessage($"Sfondo comune = blocco {num}, sul layer {(commonBgTop ? "superiore" : "inferiore")}.");
         } else {
            var img = images.FirstOrDefault(i => i.Id == who);
            if (img == null) return false;
            var bg = new BgRef(true, slot, 0, 0, 0, g, img.Bg?.Top ?? commonBgTop);
            if (!StudioEngine.CanUseExisting(Input(), bg, img.Target)) { RaiseError(WhyNotBg(bg, img)); return false; }
            img.Bg = bg; ownBg.Add(img.Id);
            RaiseMessage($"{img.Name}: sfondo = blocco {num}.");
         }
         return true;
      }

      private string WhyNotBg(BgRef bg, StudioImage img) {
         if (!addMode) return bg.Group == G.S ? "Stai facendo un secondario nuovo: i blocchi di quello di adesso spariscono. Scegli un blocco del primario." : "Come sfondo puoi usare un blocco del primario solo se il primario resta com'è e il blocco usa solo la sua grafica.";
         return $"{(img == null ? "La grafica" : img.Name)} va nel primario: come sfondo può usare solo un blocco del primario (le altre mappe non hanno questo secondario).";
      }

      // the common background, for a picture that can use it
      private BgRef CommonFor(StudioImage img) {
         if (commonBg == null) return null;
         if (commonBg.Existing) return StudioEngine.CanUseExisting(Input(), commonBg, img.Target) ? commonBg : null;
         var o = images.FirstOrDefault(i => i.Id == commonBg.ImageId);
         return o != null && (o.Target == G.P || o.Target == img.Target) ? commonBg : null;
      }

      private void ApplyCommonBg() {
         if (commonBg != null && !commonBg.Existing && !images.Any(i => i.Id == commonBg.ImageId)) commonBg = null;
         foreach (var img in images) if (!ownBg.Contains(img.Id)) img.Bg = CommonFor(img);
      }

      private string BgName(BgRef r) => r == null ? "nessuno" : r.Existing ? $"blocco {Hex3(limits.BlockBase(r.Group) + r.Slot)} del {G.Name(r.Group).ToLowerInvariant()}" : $"{ImgName(r.ImageId)} ({r.Bx},{r.By})";

      private void RenderBackground() {
         CommonBgPreview = null;
         CommonBgLabel = "nessuno";
         CommonBgNote = "Scegli un blocco, per esempio l'erba: riempie da solo le parti trasparenti di tutti i blocchi che importi.";
         if (commonBg != null) {
            CommonBgLabel = BgName(commonBg);
            var px = new int[256];
            if (commonBg.Existing && existing != null && commonBg.Slot < existing.Groups[commonBg.Group].Blocks.Count) {
               var words = StudioEngine.ExBgWords(existing, commonBg);
               for (int i = 0; i < 4; i++) StudioEngine.DrawExWord(existing, px, 16, (i & 1) * 8, (i >> 1) * 8, words[i]);
            } else if (!commonBg.Existing && images.FirstOrDefault(i => i.Id == commonBg.ImageId) is StudioImage o) {
               var q = o.GetQuant();
               for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) {
                  int sx = commonBg.Bx * 16 + x, sy = commonBg.By * 16 + y;
                  if (sx < q.W && sy < q.H && q.Px[sy * q.W + sx] != StudioColor.Transparent) px[y * 16 + x] = StudioColor.GbaToArgb(q.Px[sy * q.W + sx]);
               }
            }
            CommonBgPreview = new StudioBitmap { Width = 16, Height = 16, Pixels = px, Scale = 3, Checker = true };
            var own = images.Where(i => ownBg.Contains(i.Id)).Select(i => i.Name).ToList();
            var cannot = images.Where(i => !ownBg.Contains(i.Id) && i.Bg == null).Select(i => i.Name).ToList();
            CommonBgNote = (commonBgTop ? "Sta sul layer superiore, sopra il disegno di ogni blocco importato (neve, ombre, erba alta)." : "Sta sul layer inferiore, sotto il disegno: si vede dove i blocchi importati sono trasparenti.") +
               (images.Count == 0 ? " Vale per tutte le immagini che aggiungi." : "") +
               (own.Count > 0 ? $" Sfondo proprio: {string.Join(", ", own)}." : "") +
               (cannot.Count > 0 ? $" Non vale per {string.Join(", ", cannot)}: " + (addMode ? "va nel primario, che può usare solo blocchi del primario." : "quel blocco non resta nel nuovo tileset.") : "");
         }
         NotifyPropertiesChanged(nameof(HasCommonBg), nameof(CommonBgPreview), nameof(CommonBgLabel), nameof(CommonBgNote), nameof(CommonBgBottom), nameof(CommonBgTop));
      }

      // layer of the background of the picture on screen
      public bool ShowBgLayer { get; private set; }
      public bool ImgBgBottom { get => images.FirstOrDefault(i => i.Id == selected)?.Bg?.Top != true; set { if (value) SetImgBgLayer(false); } }
      public bool ImgBgTop { get => !ImgBgBottom; set { if (value) SetImgBgLayer(true); } }
      private void SetImgBgLayer(bool top) {
         var img = images.FirstOrDefault(i => i.Id == selected);
         if (img?.Bg == null || img.Bg.Top == top) return;
         img.Bg = img.Bg with { Top = top };
         ownBg.Add(img.Id);
         Recompute();
      }
   }
}
