using HavenSoft.HexManiac.Core.Models.Map;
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

   public class StudioExisting {
      public StudioLimits Limits;
      public BlocksetRaw[] Raw = new BlocksetRaw[2];
      public byte[][] TilesP = Array.Empty<byte[]>(), TilesS = Array.Empty<byte[]>();
      public int[][] PalsP = new int[16][], PalsS = new int[16][];
      public ExGroupInfo[] Groups = { new(), new() };
      public ulong Fingerprint;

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
         ex.Analyze();
         ulong h = 0xCBF29CE484222325;
         foreach (var raw in ex.Raw) {
            foreach (var v in new[] { raw.StructAddress, raw.TilesetAddress, raw.PalAddress, raw.BlocksAddress, raw.AttrAddress, raw.BlockCount }) h = (h ^ (uint)v) * 0x100000001B3;
            foreach (var arr in new[] { raw.Tiles, raw.Pal, raw.Blocks, raw.Attrs }) foreach (var b in arr) h = (h ^ b) * 0x100000001B3;
         }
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
      private void Analyze() {
         foreach (var g in G.Both) {
            var raw = Raw[g];
            var gi = Groups[g] = new ExGroupInfo { NTiles = TilesOf(g).Length };
            if (!raw.Valid) continue;
            for (int i = 0; i < raw.BlockCount; i++) {
               var words = new int[8];
               for (int j = 0; j < 8; j++) words[j] = raw.Blocks[i * 16 + j * 2] | (raw.Blocks[i * 16 + j * 2 + 1] << 8);
               bool empty = true, unknown = false;
               foreach (var w in words) {
                  int tn = w & 0x3FF, slot = w >> 12;
                  var t = Tile(tn);
                  if (t == null) { if (tn != 0) { unknown = true; gi.MissingTiles++; } continue; }
                  gi.TileUse[tn] = gi.TileUse.TryGetValue(tn, out var n) ? n + 1 : 1;   // used even if fully transparent: recycling it would change the block
                  if (!t.Any(p => p != 0)) continue;
                  empty = false;
                  if (Pal(slot) == null) gi.MissingPals.Add(slot);
                  if (!gi.UsedIdx.TryGetValue(slot, out var set)) gi.UsedIdx[slot] = set = new HashSet<int>();
                  foreach (var p in t) if (p != 0) set.Add(p);
                  if (!gi.TileHome.ContainsKey(tn)) gi.TileHome[tn] = slot;
               }
               uint attr = 0;
               for (int b = 0; b < Limits.AttrBytes; b++) attr |= (uint)raw.Attrs[i * Limits.AttrBytes + b] << (8 * b);
               gi.Blocks.Add(new ExBlock { Words = words, Empty = empty && !unknown, Unknown = unknown, Attr = attr });
            }
         }
         // tiles of the secondary that no block uses (primary blocks that point into the secondary count too)
         var gs = Groups[G.S];
         if (Raw[G.S].Valid) {
            for (int k = 0; k < TilesS.Length; k++) {
               var n = Limits.PrimaryTiles + k;
               if (!gs.TileUse.ContainsKey(n) && !Groups[G.P].TileUse.ContainsKey(n)) gs.UnusedTiles.Add(k);
            }
         }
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
