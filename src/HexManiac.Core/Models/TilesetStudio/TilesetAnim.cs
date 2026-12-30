using HavenSoft.HexManiac.Core.Models.Map;
using System;
using System.Collections.Generic;
using System.Linq;

// Crispy tileset animations: the model, and how they are read from the ROM.
// A tileset animation copies the tiles of one frame after the other over a fixed range of tiles in video memory:
// every block drawn with those tiles moves, in every map using the tileset.
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public enum AnimEngine {
      None,      // the tileset has no animation
      Code,      // the game's own way: a routine written for that tileset (read by running it in a sandbox)
      Table,     // ROMs patched with "Advance Tile Animation Editor": a table of 16-byte entries
      Crispy,    // tables written by this editor, with the small routine that plays them
      Unknown,   // something this editor can't read
   }

   /// <summary> The tiles of one frame (4bpp, 32 bytes each), never changed once made. The same frame can appear more than once in an animation. </summary>
   public class AnimFrame {
      public byte[] Data;
      public int Address = -1;       // where it is in the ROM, -1 = new or changed
      public int[] Colors;           // pictures: the pixels in GBA colours (row by row), to match them again when the palette changes
      public int Pixel(int tile, int x, int y) => (Data[tile * 32 + (y * 8 + x >> 1)] >> ((x & 1) * 4)) & 15;
   }

   public class TileAnim {
      public int FirstTile, TileCount;       // range in video memory: 0-639 primary, 640-1023 secondary (FRLG)
      public int Ticks = 16;                 // 1/60 s each frame stays
      public int Phase;                      // tick (inside the frame) when the tiles are copied
      public List<AnimFrame> Frames = new();
      public int Width = 2;                  // tiles per row when shown (not in the ROM)
      public bool InBlocks;                  // shown four by four, as the 2x2 squares of the blocks (not in the ROM)
      public int Palette = -1;               // palette it is shown with (not in the ROM: each block has its own)
      public bool SetStill;                  // write frame 1 in the tileset too, so the map editor shows it
      public Dictionary<(int slot, int word), int> Words = new();   // blocks that must use the animated tiles (not written yet): block, entry 0-7 -> new value
      public byte[] Raw;                     // table engine: entry with options this editor doesn't handle, kept as it is
      public bool Locked => Raw != null;
      public int Height => InBlocks ? ((TileCount + 3) / 4 + Width / 2 - 1) / (Width / 2) * 2 : (TileCount + Width - 1) / Width;
      /// <summary> Where a tile is shown, in tiles. </summary>
      public (int x, int y) Place(int k) => InBlocks ? (k / 4 % (Width / 2) * 2 + (k & 1), k / 4 / (Width / 2) * 2 + (k >> 1 & 1)) : (k % Width, k / Width);
      /// <summary> The tile shown there, -1 = none. </summary>
      public int TileAt(int x, int y) {
         if (x < 0 || y < 0 || x >= Width) return -1;
         var k = InBlocks ? (y / 2 * (Width / 2) + x / 2) * 4 + (y & 1) * 2 + (x & 1) : y * Width + x;
         return k < TileCount ? k : -1;
      }
      public int Period => Ticks * Math.Max(1, Frames.Count);
      public TileAnim Clone() => new() {
         FirstTile = FirstTile, TileCount = TileCount, Ticks = Ticks, Phase = Phase, Frames = new(Frames), Width = Width, InBlocks = InBlocks, Palette = Palette, SetStill = SetStill, Raw = Raw, Words = new(Words),
      };
      public bool Same(TileAnim o) => FirstTile == o.FirstTile && TileCount == o.TileCount && Ticks == o.Ticks && SetStill == o.SetStill && Words.Count == o.Words.Count && Raw == o.Raw &&
         Frames.Count == o.Frames.Count && Enumerable.Range(0, Frames.Count).All(i => ReferenceEquals(Frames[i], o.Frames[i]));
   }

   /// <summary> The animations of one tileset (primary or secondary). </summary>
   public class TilesetAnims {
      public int Group;
      public AnimEngine Engine;
      public int Callback;                   // raw value of the tileset's field
      public int BlobStart = -1, BlobSize;   // the data written by this editor, if any: replaced by the next save
      public string Problem;                 // why it can't be read (Unknown), or what would get lost
      public bool SideEffects;               // Code: the routine does something else too (palettes...)
      public List<TileAnim> Anims = new();
      public Dictionary<(int slot, int index), int> Colors = new();   // colours to add to the palettes, in places nobody uses
      public TilesetAnims Clone() => new() {
         Group = Group, Engine = Engine, Callback = Callback, BlobStart = BlobStart, BlobSize = BlobSize, Problem = Problem, SideEffects = SideEffects,
         Anims = Anims.Select(a => a.Clone()).ToList(), Colors = new(Colors),
      };
      public bool Same(TilesetAnims o) => Engine == o.Engine && Anims.Count == o.Anims.Count && Colors.Count == o.Colors.Count && Colors.All(c => o.Colors.TryGetValue(c.Key, out var v) && v == c.Value) &&
         Enumerable.Range(0, Anims.Count).All(i => Anims[i].Same(o.Anims[i]));

      /// <summary> Changes when anything of the animations in the ROM changes. </summary>
      public ulong Hash() {
         ulong h = 0xCBF29CE484222325;
         void Add(int v) => h = (h ^ (uint)v) * 0x100000001B3;
         Add(Callback); Add((int)Engine);
         foreach (var a in Anims) {
            Add(a.FirstTile); Add(a.TileCount); Add(a.Ticks); Add(a.Phase);
            foreach (var f in a.Frames) { Add(f.Address); foreach (var b in f.Data) Add(b); }
            if (a.Raw != null) foreach (var b in a.Raw) Add(b);
         }
         return h;
      }
   }

   /// <summary> Where this ROM keeps the routines and variables of the tileset animations (found by their code, so it works on every version). </summary>
   public class AnimRom {
      public int Append = -1;                              // copies tiles during the next v-blank: (source, destination, bytes)
      public uint[] Counter = new uint[2], Max = new uint[2], Callback = new uint[2];   // primary, secondary
      public bool TableEngine;
      public bool ExactCounts;                             // table engine: any number of frames, not only 2, 4, 8, 16...
      public int[] WrapAddress = Array.Empty<int>();       // table engine: the two instructions that set where the counters restart
      public int Wrap = 256;
      public bool Valid => Append >= 0 && Counter[0] != 0 && Counter[1] != 0;

      private static readonly byte[] appendCode = { 0x70, 0xB5, 0x04, 0x1C, 0x0D, 0x1C, 0x12, 0x04, 0x16, 0x0C, 0x0F, 0x4B, 0x18, 0x78, 0x13, 0x28 };
      private static readonly byte[] initCode = { 0x00, 0xB5, 0x0A, 0x48, 0x00, 0x21, 0x01, 0x80, 0x09, 0x48, 0x01, 0x80, 0x09, 0x49, 0x00, 0x20, 0x08, 0x60, 0x09, 0x48, 0x00, 0x68 };
      private static readonly byte[] tableHook = { 0x03, 0x4C, 0x00, 0xF0, 0x03, 0xF8, 0x10, 0xBC, 0x01, 0xBC, 0x00, 0x47, 0x20, 0x47 };
      private static readonly byte[] exactCode = { 0x01, 0x26, 0x3E, 0x40, 0x01, 0x2E };

      public static AnimRom Find(IDataModel model) {
         var rom = new AnimRom();
         var data = new ReadOnlySpan<byte>(model.RawData);
         var code = data.Slice(0, Math.Min(data.Length, 0x200000));
         rom.Append = code.IndexOf(appendCode);
         if (rom.Append < 0) return rom;
         var near = code.Slice(rom.Append, Math.Min(0x400, code.Length - rom.Append));
         for (int from = 0; from < near.Length;) {
            var i = near.Slice(from).IndexOf(initCode);
            if (i < 0) break;
            i += from; from = i + 2;
            // the last instruction reads the map's primary (+0x10) or secondary (+0x14) tileset
            var g = near[i + 22] == 0x00 && near[i + 23] == 0x69 ? G.P : near[i + 22] == 0x40 && near[i + 23] == 0x69 ? G.S : -1;
            if (g < 0) continue;
            var start = rom.Append + i;
            rom.Counter[g] = U32(model, start + 0x2C); rom.Max[g] = U32(model, start + 0x30); rom.Callback[g] = U32(model, start + 0x34);
         }
         var hook = near.IndexOf(tableHook);
         if (hook >= 0) {
            var literal = (rom.Append + hook + 4 & ~3) + 12;
            var engine = (int)(U32(model, literal) & ~1u) - 0x08000000;
            rom.TableEngine = engine > 0 && engine < model.Count - 0x200;
            if (rom.TableEngine) {
               rom.ExactCounts = data.Slice(engine, 0x120).IndexOf(exactCode) >= 0;
               // "movs r1, #n; lsls r1, r1, #8": the counters restart at n * 256
               var wraps = new List<int>();
               for (int a = rom.Append + hook - 0x60; a < rom.Append + hook; a += 2) if (model[a + 1] == 0x21 && model[a + 2] == 0x09 && model[a + 3] == 0x02) wraps.Add(a);
               rom.WrapAddress = wraps.ToArray();
               if (wraps.Count > 0) rom.Wrap = Math.Max(1, (int)model[wraps[0]]) * 256;
            }
         }
         return rom;
      }

      public static uint U32(IDataModel model, int a) => a < 0 || a + 4 > model.Count ? 0 : (uint)(model[a] | (model[a + 1] << 8) | (model[a + 2] << 16) | (model[a + 3] << 24));
      public static int U16(IDataModel model, int a) => a < 0 || a + 2 > model.Count ? 0 : model[a] | (model[a + 1] << 8);
   }

   public static class TilesetAnimReader {
      private const int RomBase = 0x08000000;
      public static int CallbackOffset(StudioLimits lim) => lim.AttrBytes == 4 ? 0x10 : 0x14;

      public static TilesetAnims Read(IDataModel model, ModelArrayElement layout, int g, StudioLimits lim, AnimRom rom = null) {
         rom ??= AnimRom.Find(model);
         var bs = layout.GetAddress(g == G.P ? Format.PrimaryBlockset : Format.SecondaryBlockset);
         return Read(model, bs, g, lim, rom);
      }

      public static TilesetAnims Read(IDataModel model, int blockset, int g, StudioLimits lim, AnimRom rom) {
         var result = new TilesetAnims { Group = g };
         if (blockset < 0 || blockset + 24 > model.Count) { result.Engine = AnimEngine.Unknown; result.Problem = "il tileset non si legge"; return result; }
         var raw = AnimRom.U32(model, blockset + CallbackOffset(lim));
         result.Callback = (int)raw;
         if (raw == 0) return result;
         if (raw < RomBase || raw - RomBase >= model.Count) { result.Engine = AnimEngine.Unknown; result.Problem = $"il puntatore dell'animazione non è valido ({raw:X8})"; return result; }
         var address = (int)(raw & ~1u) - RomBase;
         if (rom.TableEngine) {
            if ((raw & 1) != 0) { result.Engine = AnimEngine.Unknown; result.Problem = "questa ROM usa le tabelle di animazione, ma qui c'è una routine: il gioco la ignora"; return result; }
            ReadTable(model, result, address, lim);
            return result;
         }
         if ((raw & 1) == 0) { result.Engine = AnimEngine.Unknown; result.Problem = "è una tabella di animazione, ma in questa ROM non trovo il motore che la legge"; return result; }
         if (ReadCrispy(model, result, address - 8, lim)) return result;
         ReadCode(model, result, address, g, lim, rom);
         return result;
      }

      private static AnimFrame FrameAt(IDataModel model, Dictionary<int, AnimFrame> known, uint pointer, int tiles) {
         var a = (int)(pointer - RomBase);
         if (pointer < RomBase || a + tiles * 32 > model.Count || tiles <= 0) return null;
         if (known.TryGetValue(a, out var f)) return f;
         f = new AnimFrame { Address = a, Data = new byte[tiles * 32] };
         Array.Copy(model.RawData, a, f.Data, 0, f.Data.Length);
         return known[a] = f;
      }

      private static void ReadTable(IDataModel model, TilesetAnims result, int table, StudioLimits lim) {
         result.Engine = AnimEngine.Table;
         var own = table - AnimPlayer.TableHeader;   // written by this editor?
         if (own >= 0 && Enumerable.Range(0, 8).All(i => model[own + i] == AnimPlayer.TableMagic[i])) { result.BlobStart = own; result.BlobSize = (int)AnimRom.U32(model, own + 8); }
         int count = table + 16 <= model.Count ? model[table + 15] : 0, broken = 0;
         for (int i = 0; i < count && table + i * 16 + 16 <= model.Count; i++) {
            var e = table + i * 16;
            var list = AnimRom.U32(model, e);
            if (list == 0xFFFFFFFF) break;
            int speed = model[e + 4], tile = AnimRom.U16(model, e + 8), n = AnimRom.U16(model, e + 10), tiles = AnimRom.U16(model, e + 12), flags = model[e + 14];
            var anim = new TileAnim { FirstTile = tile, TileCount = tiles, Ticks = 1 << Math.Min(speed, 12), Phase = model[e + 7] };
            bool special = (flags & ~1) != 0, valid = list >= RomBase && list - RomBase < model.Count && tiles > 0 && tile + tiles <= 1024 && n < 1024 && speed <= 12;
            var known = new Dictionary<int, AnimFrame>();
            if (valid && !special) {
               // bit 0 set: exact number of frames; clear: number - 1, used as a mask
               var steps = n;
               if ((flags & 1) == 0) { steps = 1; while (steps <= n) steps <<= 1; }
               for (int k = 0; k < steps; k++) {
                  var f = FrameAt(model, known, AnimRom.U32(model, (int)(list - RomBase) + ((flags & 1) == 0 ? k & n : k) * 4), tiles);
                  if (f == null) { valid = false; break; }
                  anim.Frames.Add(f);
               }
               valid &= anim.Frames.Count > 0;
            }
            if (!valid || special) {
               anim.Raw = new byte[16]; Array.Copy(model.RawData, e, anim.Raw, 0, 16);
               anim.Frames.Clear();
               if (!valid) broken++;
               if (tile + tiles > 1024) { anim.FirstTile = 0; anim.TileCount = 0; }
            }
            result.Anims.Add(anim);
         }
         if (broken > 0) result.Problem = $"{broken} animazioni della tabella hanno dati non validi: restano come sono.";
      }

      private static void ReadCode(IDataModel model, TilesetAnims result, int routine, int g, StudioLimits lim, AnimRom rom) {
         result.Engine = AnimEngine.Unknown;
         if (!rom.Valid) { result.Problem = "non trovo le routine delle animazioni in questa ROM"; return; }
         try {
            var events = Trace(model, rom, routine, g, out var max, out var side);
            result.SideEffects = side;
            result.Anims.AddRange(FromEvents(model, events, max));
            result.Engine = AnimEngine.Code;
            if (side) result.Problem = "questa routine fa anche altro (per esempio cambia i colori): se la converti, quella parte si perde.";
         } catch (ThumbRunner.UnsupportedException e) {
            result.Anims.Clear();
            result.Problem = "non riesco a leggere questa routine (" + e.Message + ")";
         }
      }

      /// <summary> Runs an animation routine for a whole cycle and lists the copies it asks for: (tick, source, video tile, tiles). </summary>
      public static List<(int tick, uint source, int tile, int tiles)> Trace(IDataModel model, AnimRom rom, int routine, int g, out int max, out bool sideEffects) {
         var run = new ThumbRunner(i => model[i], model.Count);
         var events = new List<(int, uint, int, int)>();
         int tick = 0; var other = false;
         run.Hooks[rom.Append] = (source, destination, size) => {
            size &= 0xFFFF;
            if (destination < 0x06000000 || destination >= 0x06008000 || size % 32 != 0) { other = true; return; }
            events.Add((tick, source, (int)(destination - 0x06000000) / 32, (int)size / 32));
         };
         run.Call(routine);
         max = (int)run.Read(rom.Max[g], 2);
         var handler = run.Read(rom.Callback[g], 4);
         if (max == 0 || (handler & 1) == 0 || handler < RomBase || handler - RomBase >= model.Count) throw new ThumbRunner.UnsupportedException("non prepara nessuna animazione");
         for (; tick < max; tick++) { run.Call((int)(handler & ~1u) - RomBase, (uint)tick); if (run.Writes.Count > 0) other = true; }
         sideEffects = other;
         return events;
      }

      private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }

      private static List<TileAnim> FromEvents(IDataModel model, List<(int tick, uint source, int tile, int tiles)> events, int max) {
         var list = new List<TileAnim>();
         foreach (var group in events.GroupBy(e => (e.tile, e.tiles))) {
            var ev = group.OrderBy(e => e.tick).ToList();
            var ticks = max;
            for (int i = 1; i < ev.Count; i++) ticks = Gcd(ticks, ev[i].tick - ev[i - 1].tick);
            var phase = ev[0].tick % ticks;
            // what is on screen at every step, then the shortest cycle
            var steps = new uint[max / ticks];
            int k = ev.Count - 1;   // before the first copy: the last one of the previous cycle
            for (int s = 0, next = 0; s < steps.Length; s++) {
               while (next < ev.Count && ev[next].tick <= s * ticks + phase) k = next++;
               steps[s] = ev[k].source;
            }
            var cycle = Enumerable.Range(1, steps.Length).First(n => steps.Length % n == 0 && Enumerable.Range(n, steps.Length - n).All(i => steps[i] == steps[i - n]));
            var known = new Dictionary<int, AnimFrame>();
            var frames = steps.Take(cycle).Select(p => FrameAt(model, known, p, group.Key.tiles)).ToList();
            if (frames.Any(f => f == null)) throw new ThumbRunner.UnsupportedException("i fotogrammi non sono nella ROM");
            list.Add(new TileAnim { FirstTile = group.Key.tile, TileCount = group.Key.tiles, Ticks = ticks, Phase = phase, Frames = frames });
         }
         return list.OrderBy(a => a.FirstTile).ToList();
      }

      private static bool ReadCrispy(IDataModel model, TilesetAnims result, int start, StudioLimits lim) {
         if (start < 0 || start + AnimPlayer.TableOffset > model.Count) return false;
         for (int i = 0; i < AnimPlayer.Magic.Length; i++) if (model[start + i] != AnimPlayer.Magic[i]) return false;
         result.Engine = AnimEngine.Crispy;
         result.BlobStart = start; result.BlobSize = (int)AnimRom.U32(model, start + AnimPlayer.SizeOffset);
         int table = (int)AnimRom.U32(model, start + AnimPlayer.TablePointerOffset) - RomBase, count = (int)AnimRom.U32(model, start + AnimPlayer.CountOffset);
         if (table < 0 || count < 0 || count > 64) { result.Engine = AnimEngine.Unknown; result.Problem = "i dati dell'animazione sono rovinati"; return true; }
         var known = new Dictionary<int, AnimFrame>();
         for (int i = 0; i < count; i++) {
            var e = table + i * 16;
            var list = (int)AnimRom.U32(model, e) - RomBase;
            var anim = new TileAnim { Ticks = Math.Max(1, AnimRom.U16(model, e + 4)), Phase = AnimRom.U16(model, e + 6), FirstTile = AnimRom.U16(model, e + 8), TileCount = AnimRom.U16(model, e + 12) };
            for (int k = 0, n = AnimRom.U16(model, e + 10); k < n; k++) {
               var f = FrameAt(model, known, AnimRom.U32(model, list + k * 4), anim.TileCount);
               if (f == null) { result.Engine = AnimEngine.Unknown; result.Problem = "i dati dell'animazione sono rovinati"; return true; }
               anim.Frames.Add(f);
            }
            result.Anims.Add(anim);
         }
         return true;
      }
   }

   /// <summary>
   /// The routine this editor writes next to its tables, for ROMs that keep tileset animations as code (every unpatched ROM).
   /// The tileset's own field points to it, as it does for the routines of the game: nothing else in the ROM changes.
   /// Entry (16 bytes): frame list, ticks per frame, phase, first tile, frames, tiles, 0.
   /// </summary>
   public static class AnimPlayer {
      public static readonly byte[] Magic = System.Text.Encoding.ASCII.GetBytes("CRSPANM1");
      public static readonly byte[] TableMagic = System.Text.Encoding.ASCII.GetBytes("CRSPANM2");   // table engine: written before the table, only to find our own data again
      public const int TableHeader = 0x10;
      public const int MaxOffset = 0x68, TablePointerOffset = 0x74, CountOffset = 0x78, SizeOffset = 0x80, TableOffset = 0x90;
      private const int Init = 8, HandlerCode = 0x1C;
      private const string Code =
         "1549002008801549154808801549164808607047" +   // start: counter = 0, cycle length, routine to run
         "f0b507043f0c144c144e" +   // every tick (r0): table, number of entries
         "381ca18806dfe28891420ed1618906df89002068405821894901062212068918a28952010c4b00f006f8" +   // one entry: is it time? then copy the frame (r0 / ticks % frames)
         "1034013ee7d1f0bc01bc00471847c046";

      /// <summary> The routine for a tileset, to be written at `start`; the tileset's field must hold start + 9 (Thumb). </summary>
      public static byte[] Build(AnimRom rom, int g, int start, int count, int max, int size) {
         var result = new byte[TableOffset];
         Array.Copy(Magic, result, 8);
         var code = Convert.FromHexString(Code);
         Array.Copy(code, 0, result, Init, code.Length);
         void Word(int at, uint value) { for (int i = 0; i < 4; i++) result[at + i] = (byte)(value >> (8 * i)); }
         Word(0x60, rom.Counter[g]); Word(0x64, rom.Max[g]); Word(MaxOffset, (uint)max); Word(0x6C, rom.Callback[g]);
         Word(0x70, (uint)(0x08000000 + start + HandlerCode + 1)); Word(TablePointerOffset, (uint)(0x08000000 + start + TableOffset)); Word(CountOffset, (uint)count);
         Word(0x7C, (uint)(0x08000000 + rom.Append + 1)); Word(SizeOffset, (uint)size);
         return result;
      }
      public static uint FieldValue(int start) => (uint)(0x08000000 + start + Init + 1);
   }
}
