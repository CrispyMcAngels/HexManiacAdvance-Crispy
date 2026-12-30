using HavenSoft.HexManiac.Core.Models.Map;
using HavenSoft.HexManiac.Core.Models.Runs.Sprites;
using HexManiac.Core.Models.Runs.Sprites;
using HavenSoft.HexManiac.Core.ViewModels;
using HavenSoft.HexManiac.Core.ViewModels.Map;
using System;
using System.Collections.Generic;
using System.Linq;

// Crispy Tileset Studio: writes the result into the ROM (port of the Python block of the .hma scripts).
// Everything goes into free space in one region, the blockset struct is repointed, the old data is left
// untouched, and the whole import is a single change (one Ctrl+Z).
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public class StudioApplyResult {
      public bool Done;
      public string Message;
      public int Start, Total;
   }

   public static class StudioWriter {
      public const string Title = "Crispy Tileset Studio";

      public static List<string> Problems(StudioInput input, StudioResult res) {
         var output = new List<string>();
         var lim = input.Limits;
         if (res == null || res.Imgs.Count == 0) { output.Add("carica qualche immagine"); return output; }
         if (input.AddMode) {
            if (!input.AddActive) { output.Add("il tileset secondario di questa mappa non si legge"); return output; }
            foreach (var g in G.Both) {
               if (!res.Imgs.Any(i => i.Img.Target == g)) continue;
               var name = g == G.P ? "Primario: " : input.AddPrimary ? "Secondario: " : "";
               if (g == G.P && !input.Existing.Share.Valid) { output.Add($"Primario: non riesco a capire quali mappe lo usano ({input.Existing.Share.Error})"); continue; }
               var st = StudioEngine.Stats(input, res, g);
               var tot = res.Groups[g].Finals.Count;
               if (st.Over > 0) {
                  var outs = res.Parts.Where(p => p.Bin != null && p.Bin.Value.B >= lim.TotalPals && StudioEngine.ExtraGroupOf(input, res, p.Bin.Value.B) == g).Select(p => StudioEngine.PartName(res, p)).ToList();
                  if (res.PerTile || outs.Count == 0) output.Add($"{name}{st.Pals} palette \"fuori\": una parte della grafica non entra nelle palette esistenti");
                  else output.Add($"{name}{string.Join(", ", outs)}: non {(outs.Count == 1 ? "entra" : "entrano")} nelle palette {(g == G.P ? "del primario" : "esistenti")} (nei Consigli puoi sovrascriverne una)");
               }
               var room = Math.Max(lim.UsableTiles(g), input.Existing.TilesOf(g).Length);   // a full tileset can still reuse its own free tiles
               if (tot > room) output.Add(g == G.P ? $"Primario: mancano {tot - room} tile liberi (nessun tile del primario è libero in tutte le mappe che lo usano)" : $"{name}{tot} tile su {room} ({DoorNote(lim)})");
               if (st.UnplacedBlocks > 0) output.Add($"{name}{st.UnplacedBlocks} blocchi senza posto");
               if (st.Conflicts > 0) output.Add($"{name}{st.Conflicts} blocchi in conflitto (sovrascrittura da confermare o posizione da cambiare)");
            }
            return output;
         }
         foreach (var g in G.Both) {
            if (!res.Imgs.Any(i => i.Img.Target == g)) continue;
            var st = StudioEngine.Stats(input, res, g);
            if (st.Pals > lim.MaxPals(g)) output.Add($"{G.Name(g)}: {st.Pals} palette su {lim.MaxPals(g)}");
            foreach (var p in res.Parts.Where(p => p.PinFailed && res.ById.TryGetValue(p.ImageId, out var pi) && pi.Img.Target == g))
               output.Add($"{StudioEngine.PartName(res, p)} non entra nella palette {p.Pin} che hai scelto (troppi colori insieme)");
            if (st.Tiles > lim.UsableTiles(g)) output.Add($"{G.Name(g)}: {st.Tiles} tile su {lim.UsableTiles(g)}" + (g == G.S ? $" ({DoorNote(lim)})" : ""));
            if (st.Blocks > lim.MaxBlocks(g)) output.Add($"{G.Name(g)}: {st.Blocks} blocchi su {lim.MaxBlocks(g)}");
         }
         return output;
      }

      public static string DoorNote(StudioLimits lim) => $"le ultime {1024 - lim.FirstDoorTile} le usa il gioco per le porte che si aprono";

      private static VisualOption Option(int index, string title, string shortText, string description) =>
         new() { Index = index, Option = title, ShortDescription = shortText, Description = description };

      private class Pending {
         public ModelArrayElement Blockset;
         public bool Compressed;
         public byte[] Tiles, Pal, Blocks, Attrs;
         public IReadOnlyList<byte> TileData;
      }

      public static StudioApplyResult Apply(IDataModel model, ChangeHistory<ModelDelta> history, IFileSystem fs, ModelArrayElement layout, int bank, int map, StudioInput input, StudioResult res) {
         return input.AddMode ? ApplyAdd(model, history, fs, layout, bank, map, input, res) : ApplyNew(model, history, fs, layout, bank, map, input, res);
      }

      private static StudioApplyResult Cancelled() => new() { Done = false, Message = $"{Title}: importazione annullata, la ROM non è stata modificata." };

      private static StudioApplyResult ApplyAdd(IDataModel model, ChangeHistory<ModelDelta> history, IFileSystem fs, ModelArrayElement layout, int bank, int map, StudioInput input, StudioResult res) {
         var ex = input.Existing; var lim = input.Limits;
         var gr = res.Groups[G.S];
         var cancel = Option(2, "Annulla", "Non scrivere niente", "Esci senza modificare la ROM.");
         // which tilesets change: new tiles / blocks / colours in their palette slots
         bool Changes(int g) => StudioEngine.Stats(input, res, g) is var st && (st.Tiles > 0 || st.Blocks > 0 || st.Overwrite > 0 || st.Colors > 0 || res.SlotChanges.Values.Any(c => c.Slot >= lim.FirstSlot(g) && c.Slot < lim.FirstSlot(g) + lim.MaxPals(g)));
         var plan = new List<(int g, bool copy)>();
         var texts = new Dictionary<int, string>();
         // existing blocks replaced by the new ones, and where the maps use them
         string ReplacedText(int g, string tail) {
            var slots = res.Blocks.Places[g]?.Taken.Keys.Where(s => StudioEngine.IsOccupied(ex, g, s)).ToList() ?? new List<int>();
            if (slots.Count == 0) return "";
            var used = slots.Select(s => ex.BlockUsage(g, s)).Where(u => u.cells > 0).ToList();
            return $" Blocchi sostituiti: {slots.Count}" + (used.Count == 0 ? " (nessuna mappa li usa)." : $" ({used.Count} sono usati nelle mappe, in {used.Sum(u => u.cells)} caselle{tail}).");
         }
         foreach (var g in new[] { G.P, G.S }) {
            if (!Changes(g)) continue;
            var raw = ex.Raw[g];
            var users = g == G.P ? Math.Max(raw.Users, ex.Share.Layouts) : raw.Users;
            int a = lim.FirstSlot(g), b = a + lim.MaxPals(g);
            var changes = res.SlotChanges.Values.Where(c => c.Overwritten && c.Slot >= a && c.Slot < b).OrderBy(c => c.Slot).ToList();
            var ownBlocks = changes.SelectMany(c => c.Blocks).Distinct().Count();
            var otherBlocks = changes.Sum(c => c.OtherBlocks);
            var changedBlocks = ownBlocks + otherBlocks;
            var slotList = string.Join(", ", changes.Select(c => c.Slot));
            var overText = changes.Count == 0 ? "" : $" Palette sovrascritte: {slotList} ({changedBlocks} blocchi esistenti cambiano colore" +
               (otherBlocks > 0 ? $": {ownBlocks} nei tileset di questa mappa, {otherBlocks} in altri tileset secondari che usano lo stesso primario" : "") + ").";
            var overCopyText = changes.Count == 0 ? "" : $" Palette sovrascritte: {slotList} ({ownBlocks} blocchi esistenti cambiano colore, solo in questa mappa).";
            texts[g] = overText;
            var label = g == G.P ? "primario" : "secondario";
            VisualOption[] options; string prompt;
            if (users > 1) {
               options = new[] {
                  Option(1, $"Tutte le {users} mappe", "Consigliato", $"Il tileset {label} resta quello di sempre, con in più la nuova grafica nei posti liberi: le altre mappe non cambiano (tranne eventuali blocchi che hai scelto di sovrascrivere)." +
                     (changedBlocks > 0 ? $" Attenzione: le palette sovrascritte cambiano colore anche nelle altre mappe." : "")),
                  Option(0, $"Solo la mappa {bank}.{map}", "Crea una copia", $"Copia il tileset {label} solo per questa mappa e aggiunge la grafica lì. Le altre mappe restano col tileset di prima." +
                     (changedBlocks > 0 ? $" Le palette sovrascritte cambiano solo qui ({ownBlocks} blocchi)." : "") +
                     (g == G.P ? " (Le altre mappe che usano lo stesso secondario non vedranno la grafica nuova del primario.)" + TilesetAnimWriter.PrimaryCopyWarning : "")),
                  cancel };
               prompt = g == G.P
                  ? $"Mappa {bank}.{map}: il tileset PRIMARIO è condiviso da {users} layout. La nuova grafica va nei suoi posti liberi (tile, colori e blocchi che nessuna di quelle mappe usa). Dove aggiungerla?" + overText
                  : $"Mappa {bank}.{map}: il suo tileset secondario è usato da {users} layout. Dove aggiungere la nuova grafica?" + overText;
            } else {
               options = new[] { Option(1, $"Aggiungi alla mappa {bank}.{map}", $"Tileset {label}", $"Aggiunge la nuova grafica al tileset {label} di questa mappa."), cancel };
               prompt = $"Aggiungere la nuova grafica al tileset {label} della mappa {bank}.{map}?" + overText;
            }
            prompt += ReplacedText(g, "");
            var choice = fs.ShowOptions(Title, prompt, null, options);
            if (choice != 0 && choice != 1) return Cancelled();
            if (choice == 0) texts[g] = overCopyText;
            texts[g] += ReplacedText(g, choice == 0 ? $", ma cambia solo la mappa {bank}.{map}" : "");
            plan.Add((g, choice == 0));
         }
         if (plan.Count == 0) return Cancelled();

         var token = history.CurrentChange;
         var pendings = new List<Pending>();
         var lines = new List<string>();
         foreach (var (g, copy) in plan) {
            var raw = ex.Raw[g];
            var field = g == G.P ? Format.PrimaryBlockset : Format.SecondaryBlockset;
            if (copy) {
               var bs0 = layout.GetSubTable(field)[0];
               var newStruct = MapRepointer.DuplicateData(model, history, bs0.Start, 24);
               layout.SetAddress(field, newStruct);
            }
            var bs = layout.GetSubTable(field)[0];
            var gt = res.Groups[g]; var pl = res.Blocks.Places[g];
            // tiles: existing + new ones (in free places or appended)
            var tiles = new byte[gt.Finals.Count * 32];
            Array.Copy(raw.Tiles, tiles, Math.Min(raw.Tiles.Length, tiles.Length));
            int newTiles = 0;
            for (int k = 0; k < gt.Finals.Count; k++) {
               var f = gt.Finals[k];
               if (f == null || f.Existing) continue;
               Array.Copy(StudioExisting.Pack(f.Data), 0, tiles, k * 32, 32);
               newTiles++;
            }
            // palettes: only the new colours, in free (or overwritten) indices of this tileset's slots
            var pal = (byte[])raw.Pal.Clone();
            int newColors = 0;
            for (int s = lim.FirstSlot(g); s < lim.FirstSlot(g) + lim.MaxPals(g) && s < gr.Added.Count; s++) {
               foreach (var (idx, color) in gr.Added[s]) {
                  pal[s * 32 + idx * 2] = (byte)(color & 0xFF);
                  pal[s * 32 + idx * 2 + 1] = (byte)((color >> 8) & 0x7F);
                  newColors++;
               }
            }
            // blocks + attributes: existing ones kept, new ones in their slots
            var maxSlot = pl != null && pl.Taken.Count > 0 ? pl.Taken.Keys.Max() : -1;
            var nb = Math.Max(raw.BlockCount, maxSlot + 1);
            var blocks = new byte[nb * 16]; Array.Copy(raw.Blocks, blocks, raw.Blocks.Length);
            var attrs = new byte[nb * lim.AttrBytes]; Array.Copy(raw.Attrs, attrs, raw.Attrs.Length);
            if (pl != null) foreach (var (slot, t) in pl.Taken) {
               var c = t.im.Blocks[t.i].Content;
               var attr = c.Attr;
               if (input.KeepBehavior && slot < raw.BlockCount && StudioEngine.IsOccupied(ex, g, slot)) attr |= ex.Groups[g].Blocks[slot].Attr & ~lim.LayerBits;   // still grass, water, a door...
               for (int j = 0; j < 8; j++) { blocks[slot * 16 + j * 2] = (byte)c.Words[j]; blocks[slot * 16 + j * 2 + 1] = (byte)(c.Words[j] >> 8); }
               for (int b = 0; b < lim.AttrBytes; b++) attrs[slot * lim.AttrBytes + b] = (byte)(attr >> (8 * b));
            }
            pendings.Add(new Pending { Blockset = bs, Compressed = raw.Compressed, Tiles = tiles, Pal = pal, Blocks = blocks, Attrs = attrs });
            var users = g == G.P ? Math.Max(raw.Users, ex.Share.Layouts) : raw.Users;
            var where = copy ? " (copia solo per questa mappa)" : users > 1 ? $" (tutte le {users} mappe che lo usano)" : "";
            lines.Add($"{(g == G.P ? "primario" : "secondario")}{where}: {newTiles} tile nuovi, {newColors} colori nuovi, {pl?.Taken.Count ?? 0} blocchi ({pl?.Overwrite ?? 0} al posto di blocchi esistenti)." + texts[g]);
         }
         var (start, total) = Store(model, token, pendings);
         history.ChangeCompleted();

         var msg = $"{Title}: grafica aggiunta alla mappa {bank}.{map}. " + string.Join(" ", lines) + $" Scritti a {start:X6} ({total} byte). " +
            "Controlla la mappa, poi Ctrl+S per salvare oppure Ctrl+Z per annullare.";
         return new StudioApplyResult { Done = true, Message = msg, Start = start, Total = total };
      }

      private static StudioApplyResult ApplyNew(IDataModel model, ChangeHistory<ModelDelta> history, IFileSystem fs, ModelArrayElement layout, int bank, int map, StudioInput input, StudioResult res) {
         var lim = input.Limits; var ex = input.Existing;
         var plan = new List<(int g, string field, bool copy)>();
         foreach (var g in G.Both) {
            if (!res.Imgs.Any(i => i.Img.Target == g)) continue;
            var field = g == G.P ? Format.PrimaryBlockset : Format.SecondaryBlockset;
            var label = g == G.P ? "primario" : "secondario";
            var users = ex?.Raw[g]?.Users ?? 1;
            var cancel = Option(2, "Annulla", "Non scrivere niente", "Esci senza modificare la ROM.");
            VisualOption[] options; string prompt;
            if (users > 1) {
               options = new[] {
                  Option(0, $"Solo la mappa {bank}.{map}", "Consigliato", $"Crea una copia del tileset {label} solo per la mappa {bank}.{map}. Le altre mappe restano come sono." + (g == G.P ? TilesetAnimWriter.PrimaryCopyWarning : "")),
                  Option(1, $"Tutte le {users} mappe", "Cambia anche le altre", "Il nuovo tileset sostituisce quello attuale in tutte le mappe che lo usano."),
                  cancel };
               prompt = $"Mappa {bank}.{map}: il suo tileset {label} è usato da {users} layout. Dove vuoi il nuovo tileset?";
            } else {
               options = new[] { Option(1, $"Importa nella mappa {bank}.{map}", $"Tileset {label}", $"Il tileset {label} è usato solo da questa mappa: viene sostituito."), cancel };
               prompt = $"Importare il nuovo tileset {label} nella mappa {bank}.{map}?";
            }
            var choice = fs.ShowOptions(Title, prompt, null, options);
            if (choice != 0 && choice != 1) return Cancelled();
            plan.Add((g, (string)field, choice == 0));
         }
         if (plan.Count == 0) return Cancelled();

         var token = history.CurrentChange;
         var pendings = new List<Pending>();
         var lines = new List<string>();
         foreach (var (g, field, copy) in plan) {
            if (copy) {
               var bs0 = layout.GetSubTable(field)[0];
               var newStruct = MapRepointer.DuplicateData(model, history, bs0.Start, 24);
               layout.SetAddress(field, newStruct);
            }
            var bs = layout.GetSubTable(field)[0];
            var gr = res.Groups[g]; var bl = res.Blocks.Out[g];
            var n = Math.Max(1, gr.Finals.Count);
            var tiles = new byte[n * 32];
            for (int i = 0; i < gr.Finals.Count; i++) Array.Copy(StudioExisting.Pack(gr.Finals[i].Data), 0, tiles, i * 32, 32);
            var pal = new byte[0x200];
            var oldPal = bs.GetAddress(Format.Palette);
            if (oldPal >= 0 && oldPal + 0x200 <= model.Count) Array.Copy(model.RawData, oldPal, pal, 0, 0x200);
            for (int b = 0; b < gr.Pals.Count; b++) {
               var s = StudioEngine.SlotOf(input, g, b);
               if (s < 0 || gr.Bins[b].Length == 0) continue;   // unused slots keep their old colours
               for (int k = 0; k < 16; k++) { pal[s * 32 + k * 2] = (byte)(gr.Pals[b][k] & 0xFF); pal[s * 32 + k * 2 + 1] = (byte)((gr.Pals[b][k] >> 8) & 0x7F); }
            }
            var blocks = new byte[bl.Count * 16]; var attrs = new byte[bl.Count * lim.AttrBytes];
            for (int i = 0; i < bl.Count; i++) {
               for (int j = 0; j < 8; j++) { blocks[i * 16 + j * 2] = (byte)bl[i].Words[j]; blocks[i * 16 + j * 2 + 1] = (byte)(bl[i].Words[j] >> 8); }
               for (int b = 0; b < lim.AttrBytes; b++) attrs[i * lim.AttrBytes + b] = (byte)(bl[i].Attr >> (8 * b));
            }
            pendings.Add(new Pending { Blockset = bs, Compressed = bs.GetValue("isCompressed") != 0, Tiles = tiles, Pal = pal, Blocks = blocks, Attrs = attrs });
            var slots = Enumerable.Range(0, gr.Pals.Count).Where(b => gr.Bins[b].Length > 0).Select(b => StudioEngine.SlotOf(input, g, b)).Where(s => s >= 0).ToList();
            lines.Add($"{(g == G.P ? "primario" : "secondario")}: {gr.Finals.Count} tile, palette {(slots.Count > 0 ? string.Join(",", slots) : "nessuna")}, {bl.Count} blocchi{(copy ? ", copia solo per questa mappa" : "")}");
         }
         var (start, total) = Store(model, token, pendings);
         history.ChangeCompleted();
         var msg = $"{Title}: mappa {bank}.{map} aggiornata. " + string.Join(" · ", lines) + $". Scritti a {start:X6} ({total} byte). Controlla la mappa, poi Ctrl+S per salvare oppure Ctrl+Z per annullare.";
         return new StudioApplyResult { Done = true, Message = msg, Start = start, Total = total };
      }

      // writes every pending blockset into one free-space region and repoints the structs
      private static (int start, int total) Store(IDataModel model, ModelDelta token, IReadOnlyList<Pending> pendings) {
         var offsets = new List<(int t, int p, int b, int a)>();
         int total = 0;
         foreach (var pd in pendings) {
            pd.TileData = pd.Compressed ? LZRun.Compress(pd.Tiles) : pd.Tiles;
            var oT = total;
            var oP = (oT + pd.TileData.Count + 3) & ~3;
            var oB = oP + 0x200;
            var oA = oB + pd.Blocks.Length;
            total = (oA + pd.Attrs.Length + 3) & ~3;
            offsets.Add((oT, oP, oB, oA));
         }
         var start = model.FindFreeSpace(model.FreeSpaceStart, total);
         if (start < 0) throw new InvalidOperationException($"{Title}: non c'è abbastanza spazio libero nella ROM (servono {total} byte).");
         for (int i = 0; i < pendings.Count; i++) {
            var pd = pendings[i]; var o = offsets[i];
            token.ChangeData(model, start + o.t, pd.TileData);
            token.ChangeData(model, start + o.p, pd.Pal);
            token.ChangeData(model, start + o.b, pd.Blocks);
            token.ChangeData(model, start + o.a, pd.Attrs);
         }
         for (int i = 0; i < pendings.Count; i++) {
            var pd = pendings[i]; var o = offsets[i];
            pd.Blockset.SetAddress(Format.Tileset, start + o.t);
            pd.Blockset.SetAddress(Format.Palette, start + o.p);
            pd.Blockset.SetAddress(Format.Blocks, start + o.b);
            pd.Blockset.SetAddress(Format.BlockAttributes, start + o.a);
         }
         return (start, total);
      }
   }
}
