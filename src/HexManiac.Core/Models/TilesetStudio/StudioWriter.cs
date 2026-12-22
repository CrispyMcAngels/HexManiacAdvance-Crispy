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
            var st = StudioEngine.Stats(input, res, G.S);
            var tot = res.Groups[G.S].Finals.Count;
            if (st.Pals > 0) output.Add($"{st.Pals} palette \"fuori\": una parte della grafica non entra nelle palette esistenti");
            if (tot > lim.SecondaryTiles) output.Add($"{tot} tile su {lim.SecondaryTiles}");
            if (st.UnplacedBlocks > 0) output.Add($"{st.UnplacedBlocks} blocchi senza posto");
            if (st.Conflicts > 0) output.Add($"{st.Conflicts} blocchi in conflitto (sovrascrittura da confermare o posizione da cambiare)");
            return output;
         }
         foreach (var g in G.Both) {
            if (!res.Imgs.Any(i => i.Img.Target == g)) continue;
            var st = StudioEngine.Stats(input, res, g);
            if (st.Pals > lim.MaxPals(g)) output.Add($"{G.Name(g)}: {st.Pals} palette su {lim.MaxPals(g)}");
            if (st.Tiles > lim.MaxTiles(g)) output.Add($"{G.Name(g)}: {st.Tiles} tile su {lim.MaxTiles(g)}");
            if (st.Blocks > lim.MaxBlocks(g)) output.Add($"{G.Name(g)}: {st.Blocks} blocchi su {lim.MaxBlocks(g)}");
         }
         return output;
      }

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
         var ex = input.Existing; var lim = input.Limits; var raw = ex.Raw[G.S];
         var users = raw.Users;
         var cancel = Option(2, "Annulla", "Non scrivere niente", "Esci senza modificare la ROM.");
         VisualOption[] options; string prompt;
         if (users > 1) {
            options = new[] {
               Option(1, $"Tutte le {users} mappe", "Consigliato", "Il tileset resta quello di sempre, con in più la nuova grafica: le altre mappe non cambiano (tranne eventuali blocchi che hai scelto di sovrascrivere)."),
               Option(0, $"Solo la mappa {bank}.{map}", "Crea una copia", "Copia il tileset solo per questa mappa e aggiunge la grafica lì. Le altre mappe restano col tileset di prima."),
               cancel };
            prompt = $"Mappa {bank}.{map}: il suo tileset secondario è usato da {users} layout. Dove aggiungere la nuova grafica?";
         } else {
            options = new[] { Option(1, $"Aggiungi alla mappa {bank}.{map}", "Tileset secondario", "Aggiunge la nuova grafica al tileset di questa mappa."), cancel };
            prompt = $"Aggiungere la nuova grafica al tileset secondario della mappa {bank}.{map}?";
         }
         var choice = fs.ShowOptions(Title, prompt, null, options);
         if (choice != 0 && choice != 1) return Cancelled();
         var copy = choice == 0;

         var token = history.CurrentChange;
         if (copy) {
            var bs0 = layout.GetSubTable(Format.SecondaryBlockset)[0];
            var newStruct = MapRepointer.DuplicateData(model, history, bs0.Start, 24);
            layout.SetAddress(Format.SecondaryBlockset, newStruct);
         }
         var bs = layout.GetSubTable(Format.SecondaryBlockset)[0];

         var gr = res.Groups[G.S]; var pl = res.Blocks.Place;
         // tiles: existing + new ones (in recycled slots or appended)
         var tiles = new byte[gr.Finals.Count * 32];
         Array.Copy(raw.Tiles, tiles, Math.Min(raw.Tiles.Length, tiles.Length));
         int newTiles = 0;
         for (int k = 0; k < gr.Finals.Count; k++) {
            var f = gr.Finals[k];
            if (f == null || f.Existing) continue;
            Array.Copy(StudioExisting.Pack(f.Data), 0, tiles, k * 32, 32);
            newTiles++;
         }
         // palettes: only the new colours, in free indices of the secondary's palettes
         var pal = (byte[])raw.Pal.Clone();
         int newColors = 0;
         for (int s = lim.PrimaryPals; s < lim.TotalPals && s < gr.Added.Count; s++) {
            foreach (var (idx, color) in gr.Added[s]) {
               pal[s * 32 + idx * 2] = (byte)(color & 0xFF);
               pal[s * 32 + idx * 2 + 1] = (byte)((color >> 8) & 0x7F);
               newColors++;
            }
         }
         // blocks + attributes: existing ones kept, new ones in their slots
         var maxSlot = pl.Taken.Count > 0 ? pl.Taken.Keys.Max() : -1;
         var nb = Math.Max(raw.BlockCount, maxSlot + 1);
         var blocks = new byte[nb * 16]; Array.Copy(raw.Blocks, blocks, raw.Blocks.Length);
         var attrs = new byte[nb * lim.AttrBytes]; Array.Copy(raw.Attrs, attrs, raw.Attrs.Length);
         foreach (var (slot, t) in pl.Taken) {
            var c = t.im.Blocks[t.i].Content;
            for (int j = 0; j < 8; j++) { blocks[slot * 16 + j * 2] = (byte)c.Words[j]; blocks[slot * 16 + j * 2 + 1] = (byte)(c.Words[j] >> 8); }
            for (int b = 0; b < lim.AttrBytes; b++) attrs[slot * lim.AttrBytes + b] = (byte)(c.Attr >> (8 * b));
         }
         var pending = new Pending { Blockset = bs, Compressed = raw.Compressed, Tiles = tiles, Pal = pal, Blocks = blocks, Attrs = attrs };
         var (start, total) = Store(model, token, new[] { pending });
         history.ChangeCompleted();

         var where = copy ? " (copia solo per questa mappa)" : users > 1 ? $" e delle altre {users - 1} mappe che lo usano" : "";
         var msg = $"{Title}: grafica aggiunta al secondario della mappa {bank}.{map}{where}. " +
            $"{newTiles} tile nuovi, {newColors} colori nuovi, {pl.Taken.Count} blocchi ({pl.Overwrite} al posto di blocchi esistenti), scritti a {start:X6} ({total} byte). " +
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
                  Option(0, $"Solo la mappa {bank}.{map}", "Consigliato", $"Crea una copia del tileset {label} solo per la mappa {bank}.{map}. Le altre mappe restano come sono."),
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
               if (s < 0) continue;
               for (int k = 0; k < 16; k++) { pal[s * 32 + k * 2] = (byte)(gr.Pals[b][k] & 0xFF); pal[s * 32 + k * 2 + 1] = (byte)((gr.Pals[b][k] >> 8) & 0x7F); }
            }
            var blocks = new byte[bl.Count * 16]; var attrs = new byte[bl.Count * lim.AttrBytes];
            for (int i = 0; i < bl.Count; i++) {
               for (int j = 0; j < 8; j++) { blocks[i * 16 + j * 2] = (byte)bl[i].Words[j]; blocks[i * 16 + j * 2 + 1] = (byte)(bl[i].Words[j] >> 8); }
               for (int b = 0; b < lim.AttrBytes; b++) attrs[i * lim.AttrBytes + b] = (byte)(bl[i].Attr >> (8 * b));
            }
            pendings.Add(new Pending { Blockset = bs, Compressed = bs.GetValue("isCompressed") != 0, Tiles = tiles, Pal = pal, Blocks = blocks, Attrs = attrs });
            var slots = Enumerable.Range(0, gr.Pals.Count).Select(b => StudioEngine.SlotOf(input, g, b)).Where(s => s >= 0).ToList();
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
