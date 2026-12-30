using HavenSoft.HexManiac.Core.Models.Map;
using HavenSoft.HexManiac.Core.Models.Runs;
using HavenSoft.HexManiac.Core.Models.Runs.Sprites;
using HexManiac.Core.Models.Runs.Sprites;
using HavenSoft.HexManiac.Core.ViewModels;
using HavenSoft.HexManiac.Core.ViewModels.DataFormats;
using HavenSoft.HexManiac.Core.ViewModels.Map;
using System;
using System.Collections.Generic;
using System.Linq;

// Crispy tileset animations: writes them into the ROM.
// New data goes into free space and the tileset's own field points to it. ROMs with the table engine get a table in its format,
// every other ROM gets a small routine next to the table. Frames that didn't change stay where they are. One save = one Ctrl+Z.
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public static class TilesetAnimWriter {
      public const string Title = "Animazioni dei tileset";
      public const int MaxEntries = 20;        // copies the game can queue in one tick
      private const int RomBase = 0x08000000, MaxCycle = 0xFFFF, HeavyTiles = 256;

      public static bool CanWrite(AnimRom rom) => rom.TableEngine || rom.Valid;

      #region Limits

      private static bool PowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

      /// <summary> The table engine shifts the clock, so a frame can only last 1, 2, 4, 8... ticks; the other routine divides. </summary>
      public static bool TicksAllowed(AnimRom rom, int ticks) => rom.TableEngine ? PowerOfTwo(ticks) && ticks <= 4096 : ticks >= 1 && ticks <= 1024;
      public static bool FramesAllowed(AnimRom rom, int frames) => frames >= 1 && frames <= 255 && (!rom.TableEngine || rom.ExactCounts || PowerOfTwo(frames));

      /// <summary> The allowed duration closest to this one. </summary>
      public static int NearestTicks(AnimRom rom, int ticks) {
         if (!rom.TableEngine) return ticks.LimitToRange(1, 1024);
         var best = 1;
         for (int t = 1; t <= 256; t <<= 1) if (Math.Abs(t - ticks) < Math.Abs(best - ticks)) best = t;
         return best;
      }

      private static long Gcd(long a, long b) { while (b != 0) (a, b) = (b, a % b); return a; }
      private static long Lcm(long a, long b) => a / Gcd(a, b) * b;

      /// <summary> Ticks after which every animation of the tileset is back to its first frame. </summary>
      public static long Cycle(IEnumerable<TileAnim> anims) {
         long c = 1;
         foreach (var a in anims.Where(a => !a.Locked)) { c = Lcm(c, a.Period); if (c > int.MaxValue) return c; }
         return c;
      }

      /// <summary> Table engine: animations that don't end when the clock of the game restarts, so they jump once per turn. </summary>
      public static List<TileAnim> Jumping(AnimRom rom, IEnumerable<TileAnim> anims) => !rom.TableEngine ? new() : anims.Where(a => !a.Locked && a.Frames.Count > 1 && rom.Wrap % a.Period != 0).ToList();

      /// <summary> Table engine: the shortest clock that suits these animations and still suits all the others of the game, 0 = there is none. </summary>
      public static int BetterWrap(AnimRom rom, IEnumerable<TileAnim> anims) {
         if (rom.WrapAddress.Length == 0) return 0;
         long wrap = rom.Wrap;
         foreach (var a in anims.Where(a => !a.Locked)) { wrap = Lcm(wrap, a.Period); if (wrap > 255 * 256) return 0; }
         return wrap % 256 == 0 ? (int)wrap : 0;
      }

      #endregion

      #region Checks

      public static string Name(TileAnim a) => $"tile 0x{a.FirstTile:X3}–0x{a.FirstTile + a.TileCount - 1:X3}";
      private static bool Overlap(TileAnim a, TileAnim b) => a.FirstTile < b.FirstTile + b.TileCount && b.FirstTile < a.FirstTile + a.TileCount;

      /// <summary> Why these animations can't be written (empty = they can). </summary>
      public static List<string> Problems(AnimRom rom, StudioLimits lim, TilesetAnims before, TilesetAnims after) {
         var output = new List<string>();
         var name = G.Name(after.Group) + ": ";
         if (!CanWrite(rom)) { output.Add("in questa ROM non trovo le routine del gioco che copiano le tile animate: non posso scrivere animazioni"); return output; }
         int first = lim.TileBase(after.Group), last = first + lim.MaxTiles(after.Group);
         if (after.Anims.Count > MaxEntries) output.Add($"{name}{after.Anims.Count} animazioni, il gioco ne regge {MaxEntries} per tileset");
         foreach (var a in after.Anims.Where(a => !a.Locked)) {
            var known = before.Anims.Any(b => b.FirstTile == a.FirstTile && b.TileCount == a.TileCount);
            if (a.Frames.Count == 0) output.Add($"{name}{Name(a)} non ha fotogrammi");
            else if (!FramesAllowed(rom, a.Frames.Count)) output.Add(a.Frames.Count > 255 ? $"{name}{Name(a)} ha troppi fotogrammi (massimo 255)" : $"{name}{Name(a)} ha {a.Frames.Count} fotogrammi: il motore di questa ROM accetta solo 1, 2, 4, 8, 16…");
            if (!TicksAllowed(rom, a.Ticks)) output.Add($"{name}{Name(a)}: durata {a.Ticks} non possibile" + (rom.TableEngine ? " (solo 1, 2, 4, 8, 16…)" : ""));
            if (!known && (a.FirstTile < first || a.FirstTile + a.TileCount > last)) output.Add($"{name}{Name(a)} esce dalle tile di questo tileset");
         }
         for (int i = 0; i < after.Anims.Count; i++) for (int j = i + 1; j < after.Anims.Count; j++) {
            var (a, b) = (after.Anims[i], after.Anims[j]);
            if (!Overlap(a, b)) continue;
            bool Old(TileAnim x) => before.Anims.Any(o => o.FirstTile == x.FirstTile && o.TileCount == x.TileCount);
            if (!Old(a) || !Old(b)) output.Add($"{name}{Name(a)} e {Name(b)} scrivono le stesse tile");
         }
         if (!rom.TableEngine && Cycle(after.Anims) > MaxCycle)
            output.Add($"{name}le durate sono troppo diverse fra loro: il ciclo completo supera {MaxCycle} tick. Usa durate e numeri di fotogrammi che si dividono (per esempio 8, 16, 32)");
         return output;
      }

      /// <summary> Most tiles copied in the same tick (the game has to copy them all while the screen isn't being drawn). </summary>
      public static int HeaviestTick(AnimRom rom, IReadOnlyList<TileAnim> anims) {
         var list = anims.Where(a => !a.Locked).ToList();
         if (list.Count == 0) return 0;
         var phases = Phases(rom, anims);
         // two animations meet if their phases match modulo the common part of their durations
         return list.Max(a => list.Where(b => ReferenceEquals(a, b) || (phases[a] - phases[b]) % Gcd(a.Ticks, b.Ticks) == 0).Sum(b => b.TileCount));
      }
      public static bool TooHeavy(int tiles) => tiles > HeavyTiles;

      /// <summary> The tick each animation is copied at: spread out, so they don't all land on the same one. </summary>
      private static Dictionary<TileAnim, int> Phases(AnimRom rom, IReadOnlyList<TileAnim> anims) {
         var result = new Dictionary<TileAnim, int>();
         var free = anims.Where(a => !a.Locked).ToList();
         if (free.Count == 0) return result;
         if (rom.TableEngine) {
            // the engine stops at the first entry whose phase is still to come: longest first, phases never decreasing
            var last = free.Min(a => Mask(a.Ticks));
            var order = TableOrder(free);
            for (int i = 0; i < order.Count; i++) result[order[i]] = anims.Any(a => a.Locked) ? 0 : Math.Min(i, last);
            return result;
         }
         foreach (var a in free) {
            bool Clear(int p) => result.All(o => (p - o.Value) % Gcd(a.Ticks, o.Key.Ticks) != 0);
            var phase = a.Phase % a.Ticks;
            if (!Clear(phase)) phase = Enumerable.Range(0, Math.Min(a.Ticks, 64)).Cast<int?>().FirstOrDefault(p => Clear(p.Value)) ?? phase;
            result[a] = phase;
         }
         return result;
      }
      private static int Mask(int ticks) => Math.Min(255, ticks - 1);
      private static List<TileAnim> TableOrder(IEnumerable<TileAnim> anims) => anims.OrderByDescending(a => Mask(a.Ticks)).ThenBy(a => a.Phase).ToList();

      #endregion

      #region Data

      /// <summary> The bytes to put at `start`, and the value of the tileset's field. Frames known at an address outside `replaced` are only pointed to. </summary>
      public static (byte[] data, uint field, int frames, int newTiles) Build(AnimRom rom, TilesetAnims work, int start) {
         var normal = work.Anims.Where(a => !a.Locked).ToList();
         var locked = work.Anims.Where(a => a.Locked).ToList();
         var phases = Phases(rom, work.Anims);
         var order = rom.TableEngine ? TableOrder(normal) : normal;
         var head = rom.TableEngine ? AnimPlayer.TableHeader : AnimPlayer.TableOffset;
         int count = order.Count + locked.Count;
         var lists = head + count * 16;
         var frames = lists + order.Sum(a => a.Frames.Count) * 4 + 15 & ~15;
         // new pictures, each one once
         bool Known(AnimFrame f) => f.Address >= 0 && !(work.BlobStart >= 0 && f.Address >= work.BlobStart && f.Address < work.BlobStart + work.BlobSize);
         var offsets = new Dictionary<AnimFrame, int>(); var same = new Dictionary<string, int>(); var pictures = new List<(int at, byte[] data)>();
         var end = frames;
         foreach (var f in order.SelectMany(a => a.Frames)) {
            if (Known(f) || offsets.ContainsKey(f)) continue;
            var key = Convert.ToBase64String(f.Data);
            if (!same.TryGetValue(key, out var at)) { same[key] = at = end; pictures.Add((at, f.Data)); end += f.Data.Length; }
            offsets[f] = at;
         }
         var data = new byte[end];
         void Put(int at, uint value, int bytes) { for (int i = 0; i < bytes; i++) data[at + i] = (byte)(value >> (8 * i)); }
         if (rom.TableEngine) { Array.Copy(AnimPlayer.TableMagic, data, 8); Put(8, (uint)end, 4); }
         else AnimPlayer.Build(rom, work.Group, start, count, (int)Cycle(order), end).CopyTo(data, 0);
         var list = lists;
         for (int i = 0; i < order.Count; i++) {
            var a = order[i]; var e = head + i * 16;
            Put(e, (uint)(RomBase + start + list), 4);
            foreach (var f in a.Frames) { Put(list, (uint)(RomBase + (offsets.TryGetValue(f, out var at) ? start + at : f.Address)), 4); list += 4; }
            Put(e + 8, (uint)a.FirstTile, 2);
            if (rom.TableEngine) {
               var speed = 0; while (1 << speed < a.Ticks) speed++;
               var exact = !PowerOfTwo(a.Frames.Count);
               data[e + 4] = (byte)speed; data[e + 6] = (byte)Mask(a.Ticks); data[e + 7] = (byte)phases[a];
               Put(e + 10, (uint)(exact ? a.Frames.Count : a.Frames.Count - 1), 2); Put(e + 12, (uint)a.TileCount, 2);
               data[e + 14] = (byte)(exact ? 1 : 0); data[e + 15] = (byte)count;
            } else {
               Put(e + 4, (uint)a.Ticks, 2); Put(e + 6, (uint)phases[a], 2); Put(e + 10, (uint)a.Frames.Count, 2); Put(e + 12, (uint)a.TileCount, 2);
            }
         }
         // entries with options this editor doesn't know: last and in their order, exactly as they were
         for (int i = 0; i < locked.Count; i++) { locked[i].Raw.CopyTo(data, head + (order.Count + i) * 16); data[head + (order.Count + i) * 16 + 15] = (byte)count; }
         foreach (var (at, bytes) in pictures) bytes.CopyTo(data, at);
         return (data, rom.TableEngine ? (uint)(RomBase + start + AnimPlayer.TableHeader) : AnimPlayer.FieldValue(start), frames, (end - frames) / 32);
      }

      #endregion

      #region Writing

      private static VisualOption Option(int index, string title, string shortText, string description) =>
         new() { Index = index, Option = title, ShortDescription = shortText, Description = description };

      private static StudioApplyResult Cancelled() => new() { Done = false, Message = $"{Title}: annullato, la ROM non è stata modificata." };

      public const string PrimaryCopyWarning = " Attenzione: passando a piedi da una mappa vicina il gioco non ricarica il primario, quindi la copia si vede solo entrando da una porta o con un teletrasporto.";

      /// <summary> Tilesets of any map whose field has this address. </summary>
      private static int TilesetsWith(IDataModel model, StudioLimits lim, int offset, uint value) {
         var structs = new HashSet<int>();
         foreach (var layout in StudioExisting.AllLayouts(model)) foreach (var field in new[] { Format.PrimaryBlockset, Format.SecondaryBlockset }) {
            try { var a = layout.GetAddress(field); if (a >= 0 && a + 24 <= model.Count) structs.Add(a); } catch { }
         }
         return structs.Count(a => AnimRom.U32(model, a + offset) == value);
      }

      private static int FreeSpace(IDataModel model, int length) {
         var start = model.FindFreeSpace(model.FreeSpaceStart, length);
         if (start < 0) throw new InvalidOperationException($"non c'è abbastanza spazio libero nella ROM (servono {length} byte).");
         return start;
      }

      public static StudioApplyResult Apply(IDataModel model, ChangeHistory<ModelDelta> history, IFileSystem fs, ModelArrayElement layout, int bank, int map, StudioLimits lim, StudioExisting ex, AnimRom rom,
            IReadOnlyList<(TilesetAnims before, TilesetAnims after)> changes, int newWrap = 0) {
         var plan = new List<(TilesetAnims before, TilesetAnims after, bool copy)>();
         foreach (var (before, after) in changes) {
            var g = after.Group; var label = g == G.P ? "primario" : "secondario";
            var users = g == G.P && ex.Share.Valid ? Math.Max(ex.Raw[g].Users, ex.Share.Layouts) : ex.Raw[g].Users;
            var lost = before.Engine == AnimEngine.Unknown ? " Attenzione: l'animazione che c'è adesso non riesco a leggerla, e viene sostituita." : before.SideEffects ? " Attenzione: " + before.Problem : "";
            var words = after.Anims.SelectMany(a => a.Words.Keys.Select(k => k.slot)).Distinct().Count();
            var extra = (words > 0 ? $" {words} {(words == 1 ? "blocco passa" : "blocchi passano")} alle tile animate." : "") + (after.Colors.Count > 0 ? $" {after.Colors.Count} colori nuovi in posti liberi delle palette." : "");
            var cancel = Option(2, "Annulla", "Non scrivere niente", "Esci senza modificare la ROM.");
            VisualOption[] options; string prompt;
            if (users > 1) {
               options = new[] {
                  Option(1, $"Tutte le {users} mappe", "Consigliato", $"Le animazioni del tileset {label} cambiano in tutte le mappe che lo usano."),
                  Option(0, $"Solo la mappa {bank}.{map}", "Crea una copia", $"La mappa {bank}.{map} riceve una sua copia del tileset {label}. Le altre restano come sono." + (g == G.P ? PrimaryCopyWarning : "")),
                  cancel };
               prompt = $"Mappa {bank}.{map}: il suo tileset {label} è usato da {users} layout. Dove vuoi le nuove animazioni?";
            } else {
               options = new[] { Option(1, $"Salva nella mappa {bank}.{map}", $"Tileset {label}", $"Le animazioni del tileset {label} di questa mappa."), cancel };
               prompt = $"Salvare le animazioni del tileset {label} della mappa {bank}.{map}?";
            }
            var choice = fs.ShowOptions(Title, prompt + extra + lost, null, options);
            if (choice != 0 && choice != 1) return Cancelled();
            plan.Add((before, after, choice == 0));
         }
         if (plan.Count == 0) return Cancelled();

         var token = history.CurrentChange;
         var lines = new List<string>(); var result = new StudioApplyResult { Done = true, Start = -1 };
         foreach (var (before, after, copy) in plan) {
            var g = after.Group; var raw = ex.Raw[g];
            var field = g == G.P ? Format.PrimaryBlockset : Format.SecondaryBlockset;
            if (copy) layout.SetAddress(field, MapRepointer.DuplicateData(model, history, layout.GetSubTable(field)[0].Start, 24));
            var bs = layout.GetSubTable(field)[0];
            WriteTileset(model, token, bs, lim, raw, after, copy);

            // our old data goes away, unless another tileset still plays it
            if (!copy && before.BlobStart >= 0 && before.BlobSize > 0 && before.BlobStart + before.BlobSize <= model.Count && TilesetsWith(model, lim, TilesetAnimReader.CallbackOffset(lim), (uint)before.Callback) <= 1) {
               bs.SetAddress(Format.TileAnimationRoutine, Pointer.NULL);
               model.ClearAnchor(token, before.BlobStart, before.BlobSize);
               for (int i = 0; i < before.BlobSize; i++) token.ChangeData(model, before.BlobStart + i, 0xFF);
            }
            if (after.Anims.Count == 0) {
               bs.SetAddress(Format.TileAnimationRoutine, Pointer.NULL);
               lines.Add($"{G.Name(g).ToLowerInvariant()}: nessuna animazione");
            } else {
               var length = Build(rom, after, 0).data.Length;
               var start = FreeSpace(model, length);
               var (data, value, frames, newTiles) = Build(rom, after, start);
               token.ChangeData(model, start, data);
               bs.SetAddress(Format.TileAnimationRoutine, (int)(value - RomBase));
               // a frame can be full of 0xFF, which HMA takes for free space: this name keeps other tools of the editor out of it
               if (newTiles > 0 && !ArrayRun.TryParse(model, "[a:: b:: c:: d:: e:: f:: g:: h::]" + newTiles, start + frames, null, out var run).HasError)
                  model.ObserveAnchorWritten(token, $"graphics.tilesets.animations.x{start:X6}", run);
               if (result.Start < 0) result.Start = start;
               result.Total += length;
               lines.Add($"{G.Name(g).ToLowerInvariant()}{(copy ? $" (copia solo per la mappa {bank}.{map})" : "")}: {after.Anims.Count} {(after.Anims.Count == 1 ? "animazione" : "animazioni")} a {start:X6} ({length} byte)");
            }
         }
         if (newWrap > 0) {
            foreach (var a in rom.WrapAddress) token.ChangeData(model, a, (byte)(newWrap / 256));
            lines.Add($"il contatore del gioco ora riparte a {newWrap} invece che a {rom.Wrap}");
         }
         history.ChangeCompleted();
         result.Message = $"{Title}: " + string.Join(" · ", lines) + ". Controlla la mappa, poi Ctrl+S per salvare oppure Ctrl+Z per annullare.";
         return result;
      }

      // still tiles, blocks and colours that go with the animations: written in place when nobody else uses that data and it fits, otherwise in free space
      private static void WriteTileset(IDataModel model, ModelDelta token, ModelArrayElement bs, StudioLimits lim, BlocksetRaw raw, TilesetAnims work, bool copy) {
         bool Alone(string field, int address) {
            if (copy) return false;
            var run = model.GetNextRun(address);
            if (run.Start == address && run.PointerSources != null && run.PointerSources.Count > 1) return false;
            var offset = field == Format.Tileset ? 4 : field == Format.Palette ? 8 : 12;
            return TilesetsWith(model, lim, offset, (uint)(RomBase + address)) <= 1;
         }
         void Move(string field, IReadOnlyList<byte> data) {
            var start = FreeSpace(model, data.Count);
            token.ChangeData(model, start, data);
            bs.SetAddress(field, start);
         }

         var tiles = raw.Tiles;
         foreach (var a in work.Anims.Where(a => a.SetStill && !a.Locked && a.Frames.Count > 0)) for (int i = 0; i < a.TileCount; i++) {
            var t = a.FirstTile + i - lim.TileBase(work.Group);
            if (t < 0 || t >= lim.MaxTiles(work.Group)) continue;
            if (ReferenceEquals(tiles, raw.Tiles)) tiles = (byte[])tiles.Clone();
            if ((t + 1) * 32 > tiles.Length) Array.Resize(ref tiles, (t + 1) * 32);
            Array.Copy(a.Frames[0].Data, i * 32, tiles, t * 32, 32);
         }
         if (!tiles.AsSpan().SequenceEqual(raw.Tiles)) {
            if (!raw.Compressed) {
               if (tiles.Length == raw.Tiles.Length && Alone(Format.Tileset, raw.TilesetAddress)) token.ChangeData(model, raw.TilesetAddress, tiles);
               else Move(Format.Tileset, tiles);
            } else {
               var data = LZRun.Compress(tiles);
               var run = model.GetNextRun(raw.TilesetAddress);
               var known = run.Start == raw.TilesetAddress && run is not NoInfoRun;
               var room = new LZRun(model, raw.TilesetAddress).Length;
               if (data.Count <= room && Alone(Format.Tileset, raw.TilesetAddress) && (!known || run is LzTilesetRun)) {
                  token.ChangeData(model, raw.TilesetAddress, data);
                  for (int i = data.Count; i < room; i++) token.ChangeData(model, raw.TilesetAddress + i, 0xFF);
                  if (run is LzTilesetRun sheet && known) model.ObserveRunWritten(token, new LzTilesetRun(sheet.TilesetFormat, model, sheet.Start, sheet.PointerSources));
               } else Move(Format.Tileset, data);
            }
         }

         if (work.Colors.Count > 0) {
            var pal = (byte[])raw.Pal.Clone();
            foreach (var ((slot, index), color) in work.Colors) { pal[slot * 32 + index * 2] = (byte)color; pal[slot * 32 + index * 2 + 1] = (byte)((color >> 8) & 0x7F); }
            if (Alone(Format.Palette, raw.PalAddress)) token.ChangeData(model, raw.PalAddress, pal); else Move(Format.Palette, pal);
         }

         var words = work.Anims.SelectMany(a => a.Words).Where(w => (w.Key.slot + 1) * 16 <= raw.Blocks.Length).ToList();
         if (words.Count > 0) {
            var blocks = (byte[])raw.Blocks.Clone();
            foreach (var ((slot, word), value) in words) { blocks[slot * 16 + word * 2] = (byte)value; blocks[slot * 16 + word * 2 + 1] = (byte)(value >> 8); }
            if (Alone(Format.Blocks, raw.BlocksAddress)) token.ChangeData(model, raw.BlocksAddress, blocks); else Move(Format.Blocks, blocks);
         }
      }

      #endregion
   }
}
