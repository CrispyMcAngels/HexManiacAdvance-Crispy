using System;
using System.Collections.Generic;
using System.Linq;

// Crispy Tileset Studio: data types shared by the engine, the ROM reader/writer and the view model.
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public static class G {
      public const int P = 0, S = 1;
      public static readonly int[] Both = { P, S };
      public static string Name(int g) => g == P ? "Primario" : "Secondario";
      public static string Letter(int g) => g == P ? "P" : "S";
   }

   /// <summary> Game limits: FireRed/LeafGreen or Ruby/Sapphire/Emerald. </summary>
   public class StudioLimits {
      public int PrimaryTiles { get; init; }
      public int SecondaryTiles { get; init; }
      public int PrimaryBlocks { get; init; }
      public int SecondaryBlocks { get; init; }
      public int PrimaryPals { get; init; }
      public int TotalPals { get; init; } = 13;
      public int AttrBytes { get; init; }
      public uint CoveredAttr { get; init; }
      public uint LayerMask { get; init; }
      public uint LayerBits => AttrBytes == 4 ? 0xF0000000 : 0xF000;        // everything that says which layers cover the player
      public uint BehaviorBits => AttrBytes == 4 ? 0x1FFu : 0xFFu;          // grass, water, door...

      public int MaxTiles(int g) => g == G.P ? PrimaryTiles : SecondaryTiles;
      public int FirstDoorTile => 1024 - (AttrBytes == 4 ? 8 : 16);         // from here on the game draws opening doors, over whatever is there
      public int UsableTiles(int g) => g == G.P ? PrimaryTiles : FirstDoorTile - PrimaryTiles;
      public int MaxBlocks(int g) => g == G.P ? PrimaryBlocks : SecondaryBlocks;
      public int MaxPals(int g) => g == G.P ? PrimaryPals : TotalPals - PrimaryPals;
      public int FirstSlot(int g) => g == G.P ? 0 : PrimaryPals;
      public int TileBase(int g) => g == G.P ? 0 : PrimaryTiles;
      public int BlockBase(int g) => g == G.P ? 0 : PrimaryBlocks;

      public static readonly StudioLimits FRLG = new() {
         PrimaryTiles = 640, SecondaryTiles = 384, PrimaryBlocks = 640, SecondaryBlocks = 384,
         PrimaryPals = 7, AttrBytes = 4, CoveredAttr = 0x20000000, LayerMask = 0x60000000,
      };
      public static readonly StudioLimits RSE = new() {
         PrimaryTiles = 512, SecondaryTiles = 512, PrimaryBlocks = 512, SecondaryBlocks = 512,
         PrimaryPals = 6, AttrBytes = 2, CoveredAttr = 0x1000, LayerMask = 0x3000,
      };
   }

   public enum TransMode { Alpha, Color, None }
   public enum BlockMode { Bottom, Top }
   public enum OverflowMode { None, Auto, Reduce, Split }

   /// <summary> Background of an image: one of its own (or another image's) blocks, or an existing block of a blockset (Group: primary or secondary). </summary>
   public record BgRef(bool Existing, int Slot, int ImageId, int Bx, int By, int Group = G.S, bool Top = false);   // Top: it goes on the upper layer, over the picture

   /// <summary> Add mode, where the new blocks go: each picture as a rectangle, the first free slots, or block by block where the user wants. </summary>
   public enum PlaceMode { Rect, Fill, Manual }

   public class PlaceRef {
      public int Slot { get; set; }
      public bool Overwrite { get; set; }
      public PlaceRef Clone() => new() { Slot = Slot, Overwrite = Overwrite };
   }

   public class StudioImage {
      public int Id { get; init; }
      public string Name { get; init; }
      public int W { get; init; }
      public int H { get; init; }
      public byte[] Rgba { get; init; }
      public int Target { get; set; } = G.S;
      public TransMode Trans { get; set; }
      public int TransR { get; set; }
      public int TransG { get; set; }
      public int TransB { get; set; }
      public Dictionary<(int bx, int by), BlockMode> BlockModes { get; set; } = new();
      public BgRef Bg { get; set; }
      public PlaceRef Place { get; set; }
      public Dictionary<int, int> PartSlot { get; set; } = new();   // palette part -> slot chosen by the user
      public Dictionary<(int bx, int by), int> Manual { get; set; } = new();   // block by block placement: block of the picture -> slot of the blockset
      public HashSet<(int bx, int by)> Skip { get; set; } = new();             // blocks of the picture the user doesn't want to import
      public int Version { get; set; }                               // bumped by the pixel editor

      // quantized pixels (GBA colours, padded to multiples of 16), cached per transparency setting
      private Quant quant;
      private string quantKey;
      public record Quant(int W, int H, int[] Px);

      public Quant GetQuant() {
         var key = Trans + ":" + TransR + "," + TransG + "," + TransB + ":" + Version;
         if (quant != null && quantKey == key) return quant;
         int W = (this.W + 15) / 16 * 16, H = (this.H + 15) / 16 * 16;
         var px = new int[W * H];
         Array.Fill(px, StudioColor.Transparent);
         var keyColor = Trans == TransMode.Color ? StudioColor.RgbToGba(TransR, TransG, TransB) : -2;
         for (int y = 0; y < this.H; y++) for (int x = 0; x < this.W; x++) {
            var i = (y * this.W + x) * 4;
            if (Rgba[i + 3] < 128) continue;
            var c = StudioColor.RgbToGba(Rgba[i], Rgba[i + 1], Rgba[i + 2]);
            if (c == keyColor) continue;
            px[y * W + x] = c;
         }
         quantKey = key;
         return quant = new Quant(W, H, px);
      }

      /// <summary> Copy of the mutable settings, for a background computation. Pixels and cache are shared. </summary>
      public StudioImage Snapshot() {
         GetQuant();
         return new StudioImage {
            Id = Id, Name = Name, W = W, H = H, Rgba = Rgba, Target = Target,
            Trans = Trans, TransR = TransR, TransG = TransG, TransB = TransB,
            BlockModes = new(BlockModes), Bg = Bg, Place = Place?.Clone(), PartSlot = new(PartSlot), Manual = new(Manual), Skip = new(Skip), Version = Version,
            quant = quant, quantKey = quantKey,
         };
      }

      public static (TransMode, int, int, int) AutoTrans(byte[] rgba) {
         for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] < 255) return (TransMode.Alpha, 0, 0, 0);
         return rgba.Length >= 4 ? (TransMode.Color, rgba[0], rgba[1], rgba[2]) : (TransMode.None, 0, 0, 0);
      }
   }

   public enum DecisionKind { Overflow, Sub, KeepUnused, PalSplit, Overwrite }
   public record ColorSub(int ImageId, int From, int To);

   public class Decision {
      public int Id { get; set; }
      public DecisionKind Kind { get; init; }
      public int ImageId { get; init; }
      public bool Split { get; init; }
      public List<ColorSub> Subs { get; init; }
      public string Label { get; init; }
      public int N { get; init; }      // PalSplit: palettes for the image
      public int Max { get; init; } = StudioColor.Cap;   // PalSplit with one palette: how many colours it may use
      public int Slot { get; init; }   // Overwrite: palette slot whose colours may be replaced
   }

   public record struct BinRef(int G, int B);
   public record struct TileRef(int G, int N);

   public class UTile {
      public int Id;
      public int[] Px;            // canonical orientation, GBA colours
      public int[] Colors;        // sorted
      public int Group;
      public int Occ;
      public Dictionary<int, int> Imgs = new();
      public BinRef Bin;
      public (string key, byte[] arr, int f)? Cf;
      public (TileRef r, int f)? Final;
   }

   public class Part {
      public int U, F, Layer;
      public TileRef Tile;
      public int Flip;
      public BinRef Bin;
   }

   public class Cell {
      public int Tx, Ty;
      public List<Part> Parts = new();
      public int Ncol;
      public OverflowMode Ov;
      public double Err;
      public int[] Orig;
      public bool Empty;
   }

   public class ColorSet {
      public int[] Colors;
      public int Weight;
      public List<UTile> Us = new();
   }

   public class FixedBin {
      public int Slot;
      public bool Usable, ReadOnly;
      public bool Overwritten;              // the user lets new colours replace the ones the blocks use
      public List<int> Colors = new();
      public int Cap;
      public int[] Pal;
      public HashSet<int> UsedIdx = new();
      public int[] IdxUse = new int[16];    // existing blocks drawing with each index
      public int Group = G.S;               // tileset the palette belongs to (add mode: slots 0-6 = primary)
      public List<int> Original = new();    // colours of the locked indices before the import (a secondary may reuse them in a primary palette)
      public bool Locked(int i) => !Overwritten && UsedIdx.Contains(i);
   }

   /// <summary> A palette's worth of one image: the tiles that share one palette. </summary>
   public class ImgPart {
      public int ImageId, Index;
      public int[] Colors;                  // sorted
      public List<UTile> Us = new();
      public int Weight;
      public BinRef? Bin;
      public int Pin = -1;                  // slot chosen by the user
      public bool PinFailed;                // doesn't fit the chosen slot
      public string Letter => ((char)('A' + Index)).ToString();
   }

   /// <summary> How an image is spread over palettes (palettes per image mode). </summary>
   public class ImgPalPlan {
      public int Colors;                    // distinct colours of the image
      public int Natural;                   // palettes needed without changing colours
      public bool Decided;                  // the user chose the number of palettes
      public int Wanted;                    // the number the user chose
      public int Max = StudioColor.Cap;     // one palette: how many colours it may use
      public bool Auto;                     // reduced to one palette by the "reduce by itself" option, not by an explicit choice
      public List<(int from, int to)> Merges = new();   // colours merged to fit in fewer palettes
      public double MaxD;
      public int MergedPx;
      public List<ImgPart> Parts = new();
   }

   /// <summary> Add mode: an existing palette whose colours change. </summary>
   public class SlotChange {
      public int Slot;
      public bool Overwritten;
      public List<int> ChangedIdx = new();
      public List<(int g, int b)> Blocks = new();   // existing blocks of this map's tilesets that change colour
      public int OtherBlocks;                       // primary palette: blocks of the other secondaries that change colour
      public int OtherTilesets;                     // ...in how many other secondaries
      public int AllBlocks => Blocks.Count + OtherBlocks;
   }

   public class FinalTile {
      public byte[] Data;
      public BinRef? Bin;
      public bool Existing, Recycled;
   }

   public class GroupResult {
      public List<int[]> Bins = new();
      public List<ColorSet> Sets = new();
      public int[] Assign = Array.Empty<int>();
      public List<HashSet<int>> BinSets = new();
      public List<Dictionary<int, int>> PalMap = new();
      public List<int[]> Pals = new();
      public List<FinalTile> Finals = new();
      public bool Used;
      public int ExTiles;
      // add mode
      public List<List<(int idx, int color)>> Added = new();
      public int Extra;
      public List<int> ExtraGroup = new();   // tileset each "outside" palette would belong to
      public List<int> UnplacedGroups = new();
      public List<FixedBin> Fixed = new();
      public List<ColorSet> UnplacedSets = new();
   }

   public class Entry {
      public TileRef Tile;
      public int Flip;
      public BinRef? Bin;
      public int? Raw;
      public static readonly Entry Empty = new() { Tile = new TileRef(G.P, 0) };
      public bool IsBlank => Bin == null && Raw == null;
   }

   public class BlockContent {
      public Entry[] Entries;
      public int[] Words;
      public uint Attr;
      public (int imageId, int bx, int by)? From;
      public bool Empty;
      public string Key => string.Join(",", Words) + "|" + Attr;
   }

   public class BlockSlot {
      public BlockContent Content;
      public TileRef? Ref;
      public BlockMode Mode;
      public uint Attr;
      public string Conflict;   // null, "top", "bg"
      public bool UsesBg;
   }

   public class ImgResult {
      public StudioImage Img;
      public int Id, W, H, Tw, Th;
      public int[] Px, Base;
      public Cell[] Cells;
      public List<Cell> Seq = new();
      public List<Cell> Overflow = new();
      public int Ncol;
      public List<BinRef> PalsUsed = new();
      public int Bw, Bh;
      public BlockSlot[] Blocks = Array.Empty<BlockSlot>();
      public int Conflicts;
      public int? Anchor;
   }

   public record PlaceConflict(ImgResult Im, int I, int Slot, string Kind, ImgResult Other);
   public record Unplaced(ImgResult Im, int N, string Reason);

   public class Placement {
      public int Group = G.S;
      public Dictionary<int, (ImgResult im, int i)> Taken = new();
      public List<PlaceConflict> Conflicts = new();
      public List<Unplaced> Unplaced = new();
      public int N, Overwrite, Added;
   }

   public class BlocksResult {
      public List<BlockContent>[] Out = { new(), new() };
      public Placement[] Places = new Placement[2];   // add mode: where the new blocks go, per tileset
      public Placement Place => Places[G.S];
   }

   public class GroupStats {
      public int Tiles, Pals, Colors, Blocks, Recycled, Overwrite, UnplacedBlocks, Conflicts;
      public int Over;           // palettes beyond the limit (new mode) or outside the existing ones (add mode)
      public int ChangedBlocks;  // add mode: existing blocks that change colour (overwritten palettes)
   }

   public class StudioResult {
      public List<ImgResult> Imgs = new();
      public List<UTile> UTiles = new();
      public GroupResult[] Groups = new GroupResult[2];
      public int TransColor;
      public Dictionary<int, ImgResult> ById = new();
      public BlocksResult Blocks;
      public bool Add;
      public bool PerTile;
      public StudioExisting Free;   // add mode: the existing tilesets without the blocks being replaced (their tiles and colours are free)
      public Dictionary<int, ImgPalPlan> Plans = new();
      public Dictionary<int, SlotChange> SlotChanges = new();
      public IEnumerable<ImgPart> Parts => Plans.Values.SelectMany(p => p.Parts);
   }

   /// <summary> Everything the engine needs for one run. </summary>
   public class StudioInput {
      public List<StudioImage> Images = new();
      public List<Decision> Decisions = new();
      public bool AddMode;
      public bool ShapeLayout;        // new tileset: keep each image's shape in the blockset (rows of 8)
      public PlaceMode PlaceMode;     // add mode: rectangles, first free blocks, or block by block
      public bool FillPlacement { get => PlaceMode == PlaceMode.Fill; set => PlaceMode = value ? PlaceMode.Fill : PlaceMode.Rect; }
      public bool KeepBehavior = true;   // add mode: a block put over an existing one keeps its behaviour (grass, water, door...)
      public bool AutoReduce;         // a picture with more than 15 colours is reduced to 15 by itself (the user can still split it)
      public bool PerTile;            // old method: every 8x8 tile packed on its own (palettes shared across images)
      public StudioExisting Existing; // required in add mode
      public StudioLimits Limits = StudioLimits.FRLG;

      public bool AddActive => AddMode && Existing != null && Existing.HasSecondary;
      /// <summary> Add mode with graphics for the primary too (its free tiles, blocks and colours, shared by every map using it). </summary>
      public bool AddPrimary => AddActive && Images.Any(i => i.Target == G.P);

      public StudioInput With(IEnumerable<Decision> decisions) => new() {
         Images = Images, Decisions = decisions.ToList(), AddMode = AddMode, ShapeLayout = ShapeLayout,
         PlaceMode = PlaceMode, KeepBehavior = KeepBehavior, AutoReduce = AutoReduce, PerTile = PerTile, Existing = Existing, Limits = Limits,
      };

      /// <summary> Same input with one image's palette part pinned to a slot (for trial runs). </summary>
      public StudioInput WithPin(int imageId, int part, int slot) {
         var copy = With(Decisions);
         copy.Images = Images.Select(i => {
            if (i.Id != imageId) return i;
            var s = i.Snapshot(); s.PartSlot[part] = slot; return s;
         }).ToList();
         return copy;
      }

      public HashSet<int> OverwrittenSlots => new(Decisions.Where(d => d.Kind == DecisionKind.Overwrite).Select(d => d.Slot));

      public StudioInput Snapshot() => new() {
         Images = Images.Select(i => i.Snapshot()).ToList(), Decisions = Decisions.ToList(), AddMode = AddMode,
         ShapeLayout = ShapeLayout, PlaceMode = PlaceMode, KeepBehavior = KeepBehavior, AutoReduce = AutoReduce, PerTile = PerTile, Existing = Existing, Limits = Limits,
      };
   }
}
