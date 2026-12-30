using HavenSoft.HexManiac.Core.Models.Map;
using HavenSoft.HexManiac.Core.Models.Runs;
using HavenSoft.HexManiac.Core.Models.Runs.Sprites;
using HexManiac.Core.Models.Runs.Sprites;
using System;
using System.Collections.Generic;
using System.Linq;

// Crispy Tileset Studio: the map's current tilesets, read straight from the ROM
// (replaces the HMA exports the web tool needed).
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public class ExBlock {
      public int[] Words;
      public bool Empty, Unknown;
      public uint Attr;
      public Dictionary<int, int> PalIdx = new();   // palette slot -> bit mask of the colour indices the block draws with it
      public Dictionary<int, int> VisIdx = new();   // same, only pixels you can see (bottom pixels under an opaque top pixel left out)

      /// <summary> Colour indices a block shows on screen, per palette slot: a bottom-layer pixel covered by an opaque top-layer pixel never shows. </summary>
      public static Dictionary<int, int> VisibleMasks(int[] words, Func<int, byte[]> tileOf) {
         var result = new Dictionary<int, int>();
         var top = new bool[256];
         for (int pass = 0; pass < 2; pass++) {
            for (int q = 0; q < 4; q++) {
               var w = words[pass == 0 ? 4 + q : q];
               var t = tileOf(w & 0x3FF);
               if (t == null) continue;
               int slot = w >> 12, hf = (w >> 10) & 1, vf = (w >> 11) & 1, ox = (q & 1) * 8, oy = (q >> 1) * 8;
               for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) {
                  var px = t[(vf == 1 ? 7 - y : y) * 8 + (hf == 1 ? 7 - x : x)];
                  if (px == 0) continue;
                  var pos = (oy + y) * 16 + ox + x;
                  if (pass == 0) top[pos] = true; else if (top[pos]) continue;
                  result[slot] = (result.TryGetValue(slot, out var m) ? m : 0) | (1 << px);
               }
            }
         }
         return result;
      }
   }

   public class ExGroupInfo {
      public int NTiles;
      public List<ExBlock> Blocks = new();
      public Dictionary<int, HashSet<int>> UsedIdx = new();   // palette slot -> colour indices drawn by the blocks
      public Dictionary<int, int> TileUse = new();            // tile number -> block entries using it
      public Dictionary<int, int> TileHome = new();           // tile number -> palette of the first block using it
      public int MissingTiles;
      public HashSet<int> MissingPals = new();
      public List<int> UnusedTiles = new();                   // secondary only: tiles no block uses
      public Dictionary<int, int[]> IdxUse = new();            // palette slot -> blocks drawing with each colour index
      public Dictionary<int, int> SlotBlocks = new();          // palette slot -> blocks drawing with it
   }

   /// <summary> Raw data of one blockset (tileset, palettes, blocks, attributes) as found in the ROM. </summary>
   public class BlocksetRaw {
      public int StructAddress, TilesetAddress, PalAddress, BlocksAddress, AttrAddress;
      public bool Compressed;
      public byte[] Tiles = Array.Empty<byte>();   // uncompressed 4bpp
      public byte[] Pal = new byte[0x200];
      public byte[] Blocks = Array.Empty<byte>();  // BlockCount * 16
      public byte[] Attrs = Array.Empty<byte>();   // BlockCount * AttrBytes
      public int BlockCount;
      public int Users;                            // layouts pointing to this blockset struct
      public bool Valid;
   }

   /// <summary>
   /// Who else uses this map's primary tileset: every layout pointing to the same primary blockset, and the secondaries paired with it.
   /// A secondary's blocks can draw primary tiles with primary palettes, and every map can place primary blocks,
   /// so a primary tile / colour / block is free only if none of them uses it.
   /// </summary>
   public class PrimaryShare {
      public bool Valid;
      public string Error;
      public int Layouts;                                       // layouts using the primary
      public int Secondaries;                                   // other secondaries paired with it (this map's one excluded)
      public HashSet<int> Tiles = new();                        // primary tiles used by the other secondaries' blocks
      public Dictionary<int, HashSet<int>> UsedIdx = new();     // primary palette slot -> colour indices the other secondaries draw with
      public Dictionary<int, int[]> IdxUse = new();             // slot -> blocks of the other secondaries drawing with each index
      public Dictionary<int, int> SlotBlocks = new();           // slot -> blocks of the other secondaries drawing with it
      public HashSet<int> MapBlocks = new();                    // primary blocks placed on some map (or border)
      public List<(int sec, Dictionary<int, int> palIdx)> Blocks = new();   // per block of the other secondaries: slot -> mask of the indices it shows (primary slots only)

      /// <summary> Blocks of the other secondaries drawing with any of these colour indices, and in how many secondaries. </summary>
      public (int blocks, int tilesets) BlocksUsing(int slot, IEnumerable<int> idx) {
         var mask = 0; foreach (var i in idx) mask |= 1 << i;
         if (mask == 0) return (0, 0);
         int n = 0; var secs = new HashSet<int>();
         foreach (var (sec, palIdx) in Blocks) if (palIdx.TryGetValue(slot, out var m) && (m & mask) != 0) { n++; secs.Add(sec); }
         return (n, secs.Count);
      }
   }

   public class StudioExisting {
      public StudioLimits Limits;
      public BlocksetRaw[] Raw = new BlocksetRaw[2];
      public byte[][] TilesP = Array.Empty<byte[]>(), TilesS = Array.Empty<byte[]>();
      public int[][] PalsP = new int[16][], PalsS = new int[16][];
      public ExGroupInfo[] Groups = { new(), new() };
      public ulong Fingerprint;
      private Func<PrimaryShare> shareLoader;
      private PrimaryShare share;
      private readonly object shareLock = new();
      private Func<int, Dictionary<int, (int cells, int maps)>> usageLoader;
      private readonly Dictionary<int, (int cells, int maps)>[] usage = new Dictionary<int, (int, int)>[2];

      /// <summary> Tiles the tileset animations write to: no block may be using them, yet they are never free. </summary>
      public HashSet<int> AnimatedTiles = new();
      private readonly Dictionary<int, int> animPixels = new();   // animated tile -> bit mask of the colour indices its frames draw: they are in use even if the still tile lacks them
      public bool[] UnreadAnims = new bool[2];   // per tileset: it has an animation this tool can't read

      /// <summary> How many map cells (and in how many layouts) use each block of a tileset, in every map sharing it. </summary>
      public (int cells, int maps) BlockUsage(int g, int slot) {
         lock (shareLock) {
            var own = Placed(g, slot);
            if (!IsThirdLayer(g, slot)) return own;
            var over = slot > 0 ? Placed(g, slot - 1) : Placed(G.P, Limits.PrimaryBlocks - 1);   // it's also seen wherever the triple block is
            return (own.cells + over.cells, Math.Max(own.maps, over.maps));
         }
      }
      private (int cells, int maps) Placed(int g, int slot) {
         if (usage[g] == null) { try { usage[g] = usageLoader?.Invoke(g) ?? new(); } catch { usage[g] = new(); } }
         return usage[g].TryGetValue(slot, out var u) ? u : (0, 0);
      }

      /// <summary> Triple blocks (3 and 6) and Top-2 blocks (8) of the triple-layer engines draw the bottom half of the NEXT block as their third layer. </summary>
      public bool IsThirdLayer(int g, int slot) {
         if (Limits.AttrBytes != 4) return false;
         var (pg, ps) = slot > 0 ? (g, slot - 1) : (G.P, g == G.S ? Limits.PrimaryBlocks - 1 : -1);
         if (ps < 0 || ps >= Groups[pg].Blocks.Count) return false;
         return (Groups[pg].Blocks[ps].Attr >> 28) is 3 or 6 or 8;
      }

      /// <summary> A block is free if it draws nothing, no map places it and it isn't the third layer of the block before. </summary>
      public bool BlockFree(int g, int slot) {
         if (g == G.P && slot == 0) return false;
         var bl = Groups[g].Blocks;
         if (slot < bl.Count && !bl[slot].Empty) return false;
         if (IsThirdLayer(g, slot)) return false;
         return g == G.P ? !Share.MapBlocks.Contains(slot) : BlockUsage(g, slot).cells == 0;
      }

      /// <summary> The same tilesets as if these blocks didn't exist: the tiles and colours only they use become free. </summary>
      public StudioExisting Without(ICollection<(int g, int b)> blocks) {
         if (blocks == null || blocks.Count == 0) return this;
         var key = string.Join(",", blocks.OrderBy(x => x.g).ThenBy(x => x.b).Select(x => x.g + "." + x.b));
         lock (withoutCache) {
            if (withoutCache.TryGetValue(key, out var known)) return known;
            var copy = (StudioExisting)MemberwiseClone();
            copy.Groups = new ExGroupInfo[] { new(), new() };
            copy.Analyze(new HashSet<(int, int)>(blocks));
            if (withoutCache.Count > 40) withoutCache.Clear();
            return withoutCache[key] = copy;
         }
      }
      private readonly Dictionary<string, StudioExisting> withoutCache = new();

      /// <summary> How the primary is shared with the other maps (computed the first time it's needed). </summary>
      public PrimaryShare Share {
         get {
            lock (shareLock) {
               if (share != null) return share;
               try { share = shareLoader?.Invoke() ?? new PrimaryShare { Error = "nessun dato" }; }
               catch (Exception e) { share = new PrimaryShare { Error = e.Message }; }
               return share;
            }
         }
      }

      public bool HasSecondary => Raw[G.S]?.Valid == true;
      public byte[][] TilesOf(int g) => g == G.P ? TilesP : TilesS;
      public int[] Pal(int slot) => slot < 0 || slot > 15 ? null : slot < Limits.PrimaryPals ? PalsP[slot] : PalsS[slot];
      public byte[] Tile(int n) {
         if (n < Limits.PrimaryTiles) return n < TilesP.Length ? TilesP[n] : null;
         n -= Limits.PrimaryTiles;
         return n < TilesS.Length ? TilesS[n] : null;
      }

      public static StudioLimits LimitsFor(IDataModel model) => model.IsFRLG() ? StudioLimits.FRLG : StudioLimits.RSE;

      public static StudioExisting Read(IDataModel model, ModelArrayElement layout, StudioLimits lim) {
         var ex = new StudioExisting { Limits = lim };
         int maxUsedP = -1, maxUsedS = -1;
         try {
            int width = layout.GetValue("width"), height = layout.GetValue("height");
            var mapStart = layout.GetAddress(Format.BlockMap);
            if (mapStart >= 0 && mapStart < model.Count) {
               maxUsedP = BlockmapRun.GetMaxUsedBlock(model, mapStart, width, height, lim.PrimaryBlocks);
               maxUsedS = BlockmapRun.GetMaxUsedBlock(model, mapStart, width, height, 1024) - lim.PrimaryBlocks;
            }
         } catch { }
         ex.Raw[G.P] = ReadBlockset(model, layout, Format.PrimaryBlockset, lim, G.P, maxUsedP);
         ex.Raw[G.S] = ReadBlockset(model, layout, Format.SecondaryBlockset, lim, G.S, maxUsedS);
         ex.TilesP = Unpack(ex.Raw[G.P].Tiles);
         ex.TilesS = Unpack(ex.Raw[G.S].Tiles);
         ex.PalsP = Colors(ex.Raw[G.P].Pal);
         ex.PalsS = Colors(ex.Raw[G.S].Pal);
         try {
            var rom = AnimRom.Find(model);
            foreach (var g in G.Both) {
               var anims = TilesetAnimReader.Read(model, layout, g, lim, rom);
               ex.UnreadAnims[g] = anims.Engine == AnimEngine.Unknown;
               foreach (var a in anims.Anims) for (int i = 0; i < a.TileCount; i++) {
                  ex.AnimatedTiles.Add(a.FirstTile + i);
                  var mask = 0;
                  foreach (var f in a.Frames.Distinct()) for (int b = i * 32; b < i * 32 + 32; b++) mask |= (1 << (f.Data[b] & 15)) | (1 << (f.Data[b] >> 4));
                  if ((mask &= ~1) != 0) ex.animPixels[a.FirstTile + i] = (ex.animPixels.TryGetValue(a.FirstTile + i, out var m) ? m : 0) | mask;
               }
            }
         } catch { ex.UnreadAnims = new[] { true, true }; }
         ex.Analyze();
         ex.usageLoader = g => ReadUsage(model, ex, lim, g);
         ex.shareLoader = () => ReadShare(model, ex, lim);
         ulong h = 0xCBF29CE484222325;
         foreach (var raw in ex.Raw) {
            foreach (var v in new[] { raw.StructAddress, raw.TilesetAddress, raw.PalAddress, raw.BlocksAddress, raw.AttrAddress, raw.BlockCount }) h = (h ^ (uint)v) * 0x100000001B3;
            foreach (var arr in new[] { raw.Tiles, raw.Pal, raw.Blocks, raw.Attrs }) foreach (var b in arr) h = (h ^ b) * 0x100000001B3;
         }
         foreach (var t in ex.AnimatedTiles.OrderBy(t => t)) h = ((h ^ (uint)t) * 0x100000001B3 ^ (uint)(ex.animPixels.TryGetValue(t, out var m) ? m : 0)) * 0x100000001B3;
         ex.Fingerprint = h;
         return ex;
      }

      private static BlocksetRaw ReadBlockset(IDataModel model, ModelArrayElement layout, string field, StudioLimits lim, int g, int maxUsed) {
         var raw = new BlocksetRaw();
         var table = layout.GetSubTable(field);
         if (table == null) return raw;
         var bs = table[0];
         raw.StructAddress = bs.Start;
         var run = model.GetNextRun(bs.Start);
         raw.Users = run != null && run.Start == bs.Start && run.PointerSources != null ? run.PointerSources.Count : 1;
         raw.Compressed = bs.GetValue("isCompressed") != 0;
         raw.TilesetAddress = bs.GetAddress(Format.Tileset);
         raw.PalAddress = bs.GetAddress(Format.Palette);
         raw.BlocksAddress = bs.GetAddress(Format.Blocks);
         raw.AttrAddress = bs.GetAddress(Format.BlockAttributes);
         bool InRom(int a, int len = 1) => a >= 0 && a + len <= model.Count;
         if (!InRom(raw.TilesetAddress) || !InRom(raw.PalAddress, 0x200) || !InRom(raw.BlocksAddress) || !InRom(raw.AttrAddress)) return raw;

         // tiles
         if (raw.Compressed) {
            var data = LZRun.Decompress(model.RawData, raw.TilesetAddress, true);
            if (data == null) return raw;
            raw.Tiles = data.Length % 32 == 0 ? data : data.Take(data.Length / 32 * 32).ToArray();
         } else {
            var count = lim.MaxTiles(g);
            BlocksetModel.EstimateTileCount(model, ref count, raw.TilesetAddress);
            count = Math.Min(count, (model.Count - raw.TilesetAddress) / 32);
            raw.Tiles = new byte[count * 32];
            Array.Copy(model.RawData, raw.TilesetAddress, raw.Tiles, 0, raw.Tiles.Length);
         }

         // palettes
         Array.Copy(model.RawData, raw.PalAddress, raw.Pal, 0, 0x200);

         // blocks + attributes (same estimate HMA uses for its block export, plus the blocks this map uses)
         var blockCount = lim.MaxBlocks(g);
         BlocksetModel.EstimateBlockCount(model, ref blockCount, raw.BlocksAddress, raw.AttrAddress);
         blockCount = Math.Max(blockCount, Math.Min(lim.MaxBlocks(g), maxUsed + 1));
         blockCount = Math.Min(blockCount, (model.Count - raw.BlocksAddress) / 16);
         blockCount = Math.Min(blockCount, (model.Count - raw.AttrAddress) / lim.AttrBytes);
         raw.BlockCount = Math.Max(0, blockCount);
         raw.Blocks = new byte[raw.BlockCount * 16];
         raw.Attrs = new byte[raw.BlockCount * lim.AttrBytes];
         Array.Copy(model.RawData, raw.BlocksAddress, raw.Blocks, 0, raw.Blocks.Length);
         Array.Copy(model.RawData, raw.AttrAddress, raw.Attrs, 0, raw.Attrs.Length);
         raw.Valid = true;
         return raw;
      }

      // every layout of the layout table (plus the ones map headers point to), with its primary / secondary blockset
      internal static IEnumerable<ModelArrayElement> AllLayouts(IDataModel model) {
         var seen = new HashSet<int>();
         var list = new List<ModelArrayElement>();
         void Take(ModelArrayElement layout) { if (layout != null && seen.Add(layout.Start)) list.Add(layout); }
         if (model.GetTable(HardcodeTablesModel.MapLayoutTable) is ITableRun lt) {
            foreach (var entry in new ModelTable(model, lt.Start, null, lt)) {
               try { Take(entry.GetSubTable("layout")?[0]); } catch { }
            }
         }
         if (model.GetTable(HardcodeTablesModel.MapBankTable) is ITableRun bt) {
            foreach (var bank in new ModelTable(model, bt.Start, null, bt)) {
               try {
                  var maps = bank.GetSubTable("maps");
                  if (maps == null) continue;
                  foreach (var m in maps) { try { Take(m.GetSubTable("map")?[0]?.GetSubTable("layout")?[0]); } catch { } }
               } catch { }
            }
         }
         return list;
      }

      private static Dictionary<int, (int cells, int maps)> ReadUsage(IDataModel model, StudioExisting ex, StudioLimits lim, int g) {
         var result = new Dictionary<int, (int cells, int maps)>();
         var field = g == G.P ? Format.PrimaryBlockset : Format.SecondaryBlockset;
         int first = lim.BlockBase(g), last = first + lim.MaxBlocks(g);
         foreach (var layout in AllLayouts(model)) {
            try { if (layout.GetAddress(field) != ex.Raw[g].StructAddress) continue; } catch { continue; }
            var here = new Dictionary<int, int>();
            void Count(int start, int n) {
               if (start < 0 || n <= 0 || start + n * 2 > model.Count) return;
               for (int i = 0; i < n; i++) {
                  var b = model.ReadMultiByteValue(start + i * 2, 2) & 0x3FF;
                  if (b >= first && b < last) here[b - first] = here.TryGetValue(b - first, out var c) ? c + 1 : 1;
               }
            }
            try { Count(layout.GetAddress(Format.BlockMap), layout.GetValue("width") * layout.GetValue("height")); } catch { }
            try {
               int bw = 2, bh = 2;
               if (lim.AttrBytes == 4) { bw = layout.GetValue(Format.BorderWidth); bh = layout.GetValue(Format.BorderHeight); }
               if (bw * bh <= 1024) Count(layout.GetAddress(Format.BorderBlock), bw * bh);
            } catch { }
            foreach (var (b, c) in here) result[b] = result.TryGetValue(b, out var u) ? (u.cells + c, u.maps + 1) : (c, 1);
         }
         return result;
      }

      private static PrimaryShare ReadShare(IDataModel model, StudioExisting ex, StudioLimits lim) {
         var sh = new PrimaryShare();
         var pStruct = ex.Raw[G.P].StructAddress;
         var mySec = ex.Raw[G.S].StructAddress;
         if (!ex.Raw[G.P].Valid) { sh.Error = "primario non leggibile"; return sh; }
         var secs = new Dictionary<int, (ModelArrayElement layout, int maxUsed)>();
         foreach (var layout in AllLayouts(model)) {
            int p, s2;
            try { p = layout.GetAddress(Format.PrimaryBlockset); s2 = layout.GetAddress(Format.SecondaryBlockset); } catch { continue; }
            if (p != pStruct) continue;
            sh.Layouts++;
            int width = 0, height = 0, mapStart = -1;
            try { width = layout.GetValue("width"); height = layout.GetValue("height"); mapStart = layout.GetAddress(Format.BlockMap); } catch { }
            int maxS = -1;
            if (mapStart >= 0 && width > 0 && height > 0 && mapStart + width * height * 2 <= model.Count) {
               for (int i = 0; i < width * height; i++) {
                  var b = model.ReadMultiByteValue(mapStart + i * 2, 2) & 0x3FF;
                  if (b < lim.PrimaryBlocks) sh.MapBlocks.Add(b); else maxS = Math.Max(maxS, b - lim.PrimaryBlocks);
               }
            }
            try {   // border blocks (FRLG: any size, RSE: 2x2)
               var border = layout.GetAddress(Format.BorderBlock);
               int bw = 2, bh = 2;
               try { if (lim.AttrBytes == 4) { bw = layout.GetValue(Format.BorderWidth); bh = layout.GetValue(Format.BorderHeight); } } catch { }
               if (border >= 0 && bw > 0 && bh > 0 && bw * bh <= 1024 && border + bw * bh * 2 <= model.Count)
                  for (int i = 0; i < bw * bh; i++) { var b = model.ReadMultiByteValue(border + i * 2, 2) & 0x3FF; if (b < lim.PrimaryBlocks) sh.MapBlocks.Add(b); else maxS = Math.Max(maxS, b - lim.PrimaryBlocks); }
            } catch { }
            if (s2 < 0 || s2 >= model.Count || s2 == mySec) continue;
            secs[s2] = secs.TryGetValue(s2, out var known) ? (known.layout, Math.Max(known.maxUsed, maxS)) : (layout, maxS);
         }
         foreach (var (addr, (layout, maxUsed)) in secs) {
            BlocksetRaw raw;
            try { raw = ReadBlockset(model, layout, Format.SecondaryBlockset, lim, G.S, maxUsed); } catch { continue; }
            if (!raw.Valid) continue;
            sh.Secondaries++;
            var tiles = Unpack(raw.Tiles);
            for (int i = 0; i < raw.BlockCount; i++) {
               var palIdx = new Dictionary<int, int>();
               for (int j = 0; j < 8; j++) {
                  var w = raw.Blocks[i * 16 + j * 2] | (raw.Blocks[i * 16 + j * 2 + 1] << 8);
                  int tn = w & 0x3FF, slot = w >> 12;
                  byte[] t;
                  if (tn < lim.PrimaryTiles) { sh.Tiles.Add(tn); t = tn < ex.TilesP.Length ? ex.TilesP[tn] : null; }
                  else t = tn - lim.PrimaryTiles < tiles.Length ? tiles[tn - lim.PrimaryTiles] : null;
                  if (t == null || slot >= lim.PrimaryPals) continue;
                  if (tn < lim.PrimaryTiles && ex.animPixels.TryGetValue(tn, out var moving)) palIdx[slot] = (palIdx.TryGetValue(slot, out var mm) ? mm : 0) | moving;
                  foreach (var px in t) if (px != 0) palIdx[slot] = (palIdx.TryGetValue(slot, out var mk) ? mk : 0) | (1 << px);
               }
               if (palIdx.Count == 0) continue;
               var words = new int[8];
               for (int j = 0; j < 8; j++) words[j] = raw.Blocks[i * 16 + j * 2] | (raw.Blocks[i * 16 + j * 2 + 1] << 8);
               var vis = ExBlock.VisibleMasks(words, tn => tn < lim.PrimaryTiles ? (tn < ex.TilesP.Length ? ex.TilesP[tn] : null) : (tn - lim.PrimaryTiles < tiles.Length ? tiles[tn - lim.PrimaryTiles] : null));
               foreach (var k in vis.Keys.Where(k => k >= lim.PrimaryPals).ToList()) vis.Remove(k);
               sh.Blocks.Add((addr, vis));
               foreach (var (slot, mask) in palIdx) {
                  if (!sh.UsedIdx.TryGetValue(slot, out var set)) sh.UsedIdx[slot] = set = new HashSet<int>();
                  for (int k = 1; k < 16; k++) if ((mask & (1 << k)) != 0) set.Add(k);
                  sh.SlotBlocks[slot] = (sh.SlotBlocks.TryGetValue(slot, out var nb) ? nb : 0) + 1;
               }
               foreach (var (slot, mask) in vis) {
                  if (!sh.IdxUse.TryGetValue(slot, out var cnt)) sh.IdxUse[slot] = cnt = new int[16];
                  for (int k = 1; k < 16; k++) if ((mask & (1 << k)) != 0) cnt[k]++;
               }
            }
         }
         sh.Valid = sh.Layouts > 0;
         if (!sh.Valid) sh.Error = "nessun layout usa questo primario";
         return sh;
      }

      /// <summary> Colour indices of a primary palette used by any block of any map sharing the primary. </summary>
      public HashSet<int> PrimaryUsedIdx(int slot) {
         var set = new HashSet<int>();
         foreach (var gi in Groups) if (gi.UsedIdx.TryGetValue(slot, out var u)) set.UnionWith(u);
         if (Share.UsedIdx.TryGetValue(slot, out var o)) set.UnionWith(o);
         return set;
      }
      public int[] PrimaryIdxUse(int slot) {
         var r = IdxUse(slot);
         if (Share.IdxUse.TryGetValue(slot, out var o)) for (int k = 0; k < 16; k++) r[k] += o[k];
         return r;
      }
      public int PrimarySlotBlocks(int slot) => SlotBlocks(slot) + (Share.SlotBlocks.TryGetValue(slot, out var n) ? n : 0);

      /// <summary> Primary tiles no block of any map sharing the primary uses (tile 0 always stays). </summary>
      public List<int> UnusedPrimaryTiles() {
         var result = new List<int>();
         if (!Share.Valid) return result;
         for (int k = 1; k < TilesP.Length; k++)
            if (!Groups[G.P].TileUse.ContainsKey(k) && !Groups[G.S].TileUse.ContainsKey(k) && !Share.Tiles.Contains(k) && !AnimatedTiles.Contains(k)) result.Add(k);
         return result;
      }

      public bool PrimaryBlockFree(int b) => BlockFree(G.P, b);

      public static byte[][] Unpack(byte[] src) {
         var n = src.Length / 32;
         var result = new byte[n][];
         for (int k = 0; k < n; k++) {
            var t = new byte[64];
            for (int i = 0; i < 32; i++) { var v = src[k * 32 + i]; t[i * 2] = (byte)(v & 15); t[i * 2 + 1] = (byte)(v >> 4); }
            result[k] = t;
         }
         return result;
      }

      public static byte[] Pack(byte[] t) {
         var u = new byte[32];
         for (int p = 0; p < 64; p += 2) u[p >> 1] = (byte)(t[p] | (t[p + 1] << 4));
         return u;
      }

      private static int[][] Colors(byte[] pal) {
         var result = new int[16][];
         for (int s = 0; s < 16; s++) {
            result[s] = new int[16];
            for (int i = 0; i < 16; i++) result[s][i] = (pal[s * 32 + i * 2] | (pal[s * 32 + i * 2 + 1] << 8)) & 0x7FFF;
         }
         return result;
      }

      // which colours / tiles the blocks really use (port of analyzeExisting)
      private void Analyze(HashSet<(int g, int b)> without = null) {
         foreach (var g in G.Both) {
            var raw = Raw[g];
            var gi = Groups[g] = new ExGroupInfo { NTiles = TilesOf(g).Length };
            if (!raw.Valid) continue;
            for (int i = 0; i < raw.BlockCount; i++) {
               var words = new int[8];
               if (without != null && without.Contains((g, i))) { gi.Blocks.Add(new ExBlock { Words = words, Empty = true }); continue; }
               for (int j = 0; j < 8; j++) words[j] = raw.Blocks[i * 16 + j * 2] | (raw.Blocks[i * 16 + j * 2 + 1] << 8);
               bool empty = true, unknown = false;
               var palIdx = new Dictionary<int, int>();
               foreach (var w in words) {
                  int tn = w & 0x3FF, slot = w >> 12;
                  var t = Tile(tn);
                  if (t == null) { if (tn != 0) { unknown = true; gi.MissingTiles++; } continue; }
                  gi.TileUse[tn] = gi.TileUse.TryGetValue(tn, out var n) ? n + 1 : 1;   // used even if fully transparent: recycling it would change the block
                  if (animPixels.TryGetValue(tn, out var moving)) {
                     empty = false;
                     if (!gi.UsedIdx.TryGetValue(slot, out var inFrames)) gi.UsedIdx[slot] = inFrames = new HashSet<int>();
                     for (int p = 1; p < 16; p++) if ((moving & (1 << p)) != 0) inFrames.Add(p);
                     palIdx[slot] = (palIdx.TryGetValue(slot, out var mm) ? mm : 0) | moving;
                     if (!gi.TileHome.ContainsKey(tn)) gi.TileHome[tn] = slot;
                  }
                  if (!t.Any(p => p != 0)) continue;
                  empty = false;
                  if (Pal(slot) == null) gi.MissingPals.Add(slot);
                  if (!gi.UsedIdx.TryGetValue(slot, out var set)) gi.UsedIdx[slot] = set = new HashSet<int>();
                  foreach (var p in t) if (p != 0) { set.Add(p); palIdx[slot] = (palIdx.TryGetValue(slot, out var mk) ? mk : 0) | (1 << p); }
                  if (!gi.TileHome.ContainsKey(tn)) gi.TileHome[tn] = slot;
               }
               uint attr = 0;
               for (int b = 0; b < Limits.AttrBytes; b++) attr |= (uint)raw.Attrs[i * Limits.AttrBytes + b] << (8 * b);
               var vis = ExBlock.VisibleMasks(words, Tile);
               gi.Blocks.Add(new ExBlock { Words = words, Empty = empty && !unknown, Unknown = unknown, Attr = attr, PalIdx = palIdx, VisIdx = vis });
               foreach (var slot in palIdx.Keys) gi.SlotBlocks[slot] = (gi.SlotBlocks.TryGetValue(slot, out var nb) ? nb : 0) + 1;
               foreach (var (slot, mask) in vis) {   // what changes on screen when a colour changes
                  if (!gi.IdxUse.TryGetValue(slot, out var cnt)) gi.IdxUse[slot] = cnt = new int[16];
                  for (int k = 1; k < 16; k++) if ((mask & (1 << k)) != 0) cnt[k]++;
               }
            }
         }
         // tiles of the secondary that no block uses (primary blocks that point into the secondary count too)
         var gs = Groups[G.S];
         if (Raw[G.S].Valid) {
            for (int k = 0; k < TilesS.Length; k++) {
               var n = Limits.PrimaryTiles + k;
               if (!gs.TileUse.ContainsKey(n) && !Groups[G.P].TileUse.ContainsKey(n) && !AnimatedTiles.Contains(n) && n < Limits.FirstDoorTile) gs.UnusedTiles.Add(k);
            }
         }
      }

      /// <summary> Blocks of both groups using each colour index of a palette slot. </summary>
      public int[] IdxUse(int slot) {
         var result = new int[16];
         foreach (var gi in Groups) if (gi.IdxUse.TryGetValue(slot, out var c)) for (int k = 0; k < 16; k++) result[k] += c[k];
         return result;
      }
      public int SlotBlocks(int slot) => Groups.Sum(gi => gi.SlotBlocks.TryGetValue(slot, out var n) ? n : 0);

      /// <summary> Existing blocks (group, index) that show any of these colour indices of a palette slot (their look changes if the colours change). </summary>
      public List<(int g, int b)> BlocksUsing(int slot, IEnumerable<int> idx) {
         var mask = 0; foreach (var i in idx) mask |= 1 << i;
         var result = new List<(int, int)>();
         if (mask == 0) return result;
         foreach (var g in G.Both) {
            var bl = Groups[g].Blocks;
            for (int b = 0; b < bl.Count; b++) if (bl[b].VisIdx.TryGetValue(slot, out var m) && (m & mask) != 0) result.Add((g, b));
         }
         return result;
      }

      public string LayerName(uint attr) {
         if (Limits.AttrBytes == 2) {
            var l = (attr >> 12) & 3;
            return l switch { 0 => "normale", 1 => "coperto", 2 => "split", _ => "layer " + l };
         }
         var layer = (attr >> 28) & 0xF;
         return layer switch { 0 => "normale", 1 => "normale", 2 => "coperto", 3 => "triple", 4 => "split", 6 => "triple", 8 => "top-2", _ => "layer " + layer };
      }
   }
}
