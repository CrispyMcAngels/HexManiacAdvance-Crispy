using System;
using System.Collections.Generic;
using System.Linq;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy Tileset Studio: the conversion pipeline (port of run() and friends from the web tool).
// images -> 8x8 tiles (dedup with flips) -> palettes -> final 4bpp tiles -> 16x16 blocks.
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public static class StudioEngine {
      public static int RestartsFor(int n) => n > 1500 ? 6 : n > 600 ? 12 : 20;

      // ---------------------------------------------------------------- palette slots
      public static int SlotOf(StudioInput input, int g, int b) {
         var lim = input.Limits;
         if (g == G.S && input.AddActive) return b < lim.TotalPals ? b : -1;
         return g == G.P ? (b < lim.MaxPals(G.P) ? b : -1) : (b < lim.MaxPals(G.S) ? lim.FirstSlot(G.S) + b : -1);
      }
      public static string SlotLabel(StudioInput input, int g, int b) {
         var s = SlotOf(input, g, b);
         if (s >= 0) return s.ToString();
         return g == G.S && input.AddActive ? "fuori " + (b - input.Limits.TotalPals + 1) : G.Letter(g) + "+" + (b - input.Limits.MaxPals(g) + 1);
      }
      public static int TileNum(StudioInput input, TileRef r) => input.Limits.TileBase(r.G) + r.N;
      public static int BlockNum(StudioInput input, TileRef r) => input.Limits.BlockBase(r.G) + r.N;

      // ---------------------------------------------------------------- palette packing
      // sets: each set of colours must fit whole in one palette of `cap` colours
      public static (List<int[]> bins, int[] assign) Pack(List<ColorSet> sets, int cap, int restarts) {
         int n = sets.Count;
         if (n == 0) return (new List<int[]>(), Array.Empty<int>());
         var cidx = new Dictionary<int, int>();
         var colorsList = new List<int>();
         foreach (var s in sets) foreach (var c in s.Colors) if (!cidx.ContainsKey(c)) { cidx[c] = cidx.Count; colorsList.Add(c); }
         int W = (cidx.Count + 31) >> 5;
         var bits = sets.Select(s => { var b = new uint[W]; foreach (var c in s.Colors) { var i = cidx[c]; b[i >> 5] |= 1u << (i & 31); } return b; }).ToArray();
         var sizes = sets.Select(s => s.Colors.Length).ToArray();
         int UnionCount(uint[] a, uint[] b) { int k = 0; for (int i = 0; i < W; i++) k += PopCount(a[i] | b[i]); return k; }

         (PackBin, int) Place(int si, List<PackBin> targets) {
            PackBin best = null; int ba = int.MaxValue;
            foreach (var t in targets) {
               var u = UnionCount(t.Bits, bits[si]); if (u > cap) continue;
               var add = u - t.Count;
               if (add < ba || (add == ba && t.Count > best.Count)) { best = t; ba = add; }
            }
            return (best, ba);
         }
         void Put(PackBin t, int si, int add) { for (int i = 0; i < W; i++) t.Bits[i] |= bits[si][i]; t.Count += add; t.Members.Add(si); }

         void Improve(List<PackBin> bins) {
            var changed = true;
            while (changed && bins.Count > 1) {
               changed = false;
               var order = Enumerable.Range(0, bins.Count).OrderBy(i => bins[i].Count).ThenBy(i => bins[i].Members.Count).ThenBy(i => i).ToList();
               foreach (var k in order) {
                  var targets = bins.Where((_, i) => i != k).Select(b => new PackBin { Bits = (uint[])b.Bits.Clone(), Count = b.Count, Members = b.Members.ToList() }).ToList();
                  var ms = bins[k].Members.Select((m, idx) => (m, idx)).OrderByDescending(x => sizes[x.m]).ThenBy(x => x.idx).Select(x => x.m).ToList();
                  var ok = true;
                  foreach (var si in ms) { var (t, add) = Place(si, targets); if (t == null) { ok = false; break; } Put(t, si, add); }
                  if (ok) { bins.Clear(); bins.AddRange(targets); changed = true; break; }
               }
            }
         }
         List<PackBin> Greedy(IEnumerable<int> order) {
            var bins = new List<PackBin>();
            foreach (var si in order) {
               var (t, add) = Place(si, bins);
               if (t == null) { t = new PackBin { Bits = new uint[W] }; bins.Add(t); add = sizes[si]; }
               Put(t, si, add);
            }
            Improve(bins);
            return bins;
         }

         var rnd = Mulberry32(0x5EED);
         var baseOrder = Enumerable.Range(0, n).OrderByDescending(i => sizes[i]).ThenByDescending(i => sets[i].Weight).ThenBy(i => i).ToList();
         List<PackBin> bestBins = null; int bestTotal = 0;
         for (int r = 0; r < restarts; r++) {
            var order = baseOrder;
            if (r > 0) {
               var key = new double[n];
               for (int i = 0; i < n; i++) key[i] = sizes[i] + rnd() * 4;
               order = baseOrder.Select((v, idx) => (v, idx)).OrderByDescending(x => key[x.v]).ThenBy(x => x.idx).Select(x => x.v).ToList();
            }
            var bins = Greedy(order);
            var total = bins.Sum(b => b.Count);
            if (bestBins == null || bins.Count < bestBins.Count || (bins.Count == bestBins.Count && total < bestTotal)) { bestBins = bins; bestTotal = total; }
         }
         // palettes in the order of the images
         var sorted = bestBins.OrderBy(b => b.Members.Min()).ToList();
         var assign = new int[n];
         var result = new List<int[]>();
         for (int bi = 0; bi < sorted.Count; bi++) {
            foreach (var m in sorted[bi].Members) assign[m] = bi;
            var cols = new List<int>();
            for (int i = 0; i < colorsList.Count; i++) if ((sorted[bi].Bits[i >> 5] & (1u << (i & 31))) != 0) cols.Add(colorsList[i]);
            result.Add(cols.ToArray());
         }
         return (result, assign);
      }

      private class PackBin { public uint[] Bits; public int Count; public List<int> Members = new(); }

      // add mode: the secondary's palettes are fixed bins (index = slot: primary read-only, secondary with locked colours)
      public static List<FixedBin> ExistingBins(StudioInput input) {
         var ex = input.Existing; var lim = input.Limits;
         var used = ex.Groups[G.S].UsedIdx;
         var result = new List<FixedBin>();
         for (int s = 0; s < lim.TotalPals; s++) {
            var pal = ex.Pal(s);
            if (pal == null) { result.Add(new FixedBin { Slot = s }); continue; }
            if (s < lim.PrimaryPals) {
               var set = pal.Skip(1).Distinct().ToList();
               result.Add(new FixedBin { Slot = s, Usable = true, ReadOnly = true, Colors = set, Cap = set.Count, Pal = pal });
               continue;
            }
            var u = used.TryGetValue(s, out var uu) ? uu : new HashSet<int>();
            var locked = u.Select(i => pal[i]).Distinct().ToList();
            result.Add(new FixedBin { Slot = s, Usable = true, Colors = locked, Cap = locked.Count + (15 - u.Count), Pal = pal, UsedIdx = u });
         }
         return result;
      }

      // like Pack(), but into palettes that already exist: locked colours and a cap per bin, no new palettes
      public static int[] PackFixed(List<ColorSet> sets, List<FixedBin> fixedBins, int restarts) {
         int n = sets.Count;
         var cidx = new Dictionary<int, int>();
         void Reg(int c) { if (!cidx.ContainsKey(c)) cidx[c] = cidx.Count; }
         foreach (var s in sets) foreach (var c in s.Colors) Reg(c);
         foreach (var f in fixedBins) foreach (var c in f.Colors) Reg(c);
         int W = Math.Max(1, (cidx.Count + 31) >> 5);
         uint[] Mk(IEnumerable<int> cols) { var b = new uint[W]; foreach (var c in cols) { var i = cidx[c]; b[i >> 5] |= 1u << (i & 31); } return b; }
         var bits = sets.Select(s => Mk(s.Colors)).ToArray();
         var fb = fixedBins.Select(f => Mk(f.Colors)).ToArray();
         var sizes = sets.Select(s => s.Colors.Length).ToArray();
         int UnionCount(uint[] a, uint[] b) { int k = 0; for (int i = 0; i < W; i++) k += PopCount(a[i] | b[i]); return k; }
         var rnd = Mulberry32(0x5EED);
         var baseOrder = Enumerable.Range(0, n).OrderByDescending(i => sizes[i]).ThenByDescending(i => sets[i].Weight).ThenBy(i => i).ToList();
         int[] bestAssign = null; long bestLost = 0, bestAdded = 0;
         for (int r = 0; r < Math.Max(1, restarts); r++) {
            var order = baseOrder;
            if (r > 0) {
               var key = new double[n];
               for (int i = 0; i < n; i++) key[i] = sizes[i] + rnd() * 4;
               order = baseOrder.Select((v, idx) => (v, idx)).OrderByDescending(x => key[x.v]).ThenBy(x => x.idx).Select(x => x.v).ToList();
            }
            var binBits = fb.Select(b => (uint[])b.Clone()).ToArray();
            var binCount = fixedBins.Select(f => f.Colors.Count).ToArray();
            var assign = Enumerable.Repeat(-1, n).ToArray();
            long lost = 0, added = 0;
            foreach (var si in order) {
               int bb = -1, ba = int.MaxValue;
               for (int b = 0; b < fixedBins.Count; b++) {
                  if (!fixedBins[b].Usable) continue;
                  var u = UnionCount(binBits[b], bits[si]); if (u > fixedBins[b].Cap) continue;
                  var add = u - binCount[b];
                  if (add < ba || (add == ba && binCount[b] > binCount[bb])) { ba = add; bb = b; }
               }
               if (bb < 0) { lost += sizes[si] * (long)sets[si].Weight; continue; }
               for (int i = 0; i < W; i++) binBits[bb][i] |= bits[si][i];
               binCount[bb] += ba; added += ba; assign[si] = bb;
            }
            if (bestAssign == null || lost < bestLost || (lost == bestLost && added < bestAdded)) { bestAssign = assign; bestLost = lost; bestAdded = added; }
         }
         return bestAssign ?? Array.Empty<int>();
      }

      // add mode, group S: fixed bins, new colours in free indices, the rest in "outside" palettes
      private static GroupResult PackIntoExisting(StudioInput input, List<ColorSet> sets, int transColor) {
         var fixedBins = ExistingBins(input);
         var assign = PackFixed(sets, fixedBins, RestartsFor(sets.Count));
         var usedBy = fixedBins.Select(_ => new HashSet<int>()).ToList();
         var rest = new List<ColorSet>();
         for (int i = 0; i < sets.Count; i++) {
            var b = assign[i];
            if (b >= 0) { foreach (var c in sets[i].Colors) usedBy[b].Add(c); foreach (var u in sets[i].Us) u.Bin = new BinRef(G.S, b); }
            else rest.Add(sets[i]);
         }
         var gr = new GroupResult { Sets = sets, Assign = assign, Fixed = fixedBins, UnplacedSets = rest };
         for (int b = 0; b < fixedBins.Count; b++) {
            var f = fixedBins[b];
            if (!f.Usable) { gr.Pals.Add(new int[16]); gr.PalMap.Add(new()); gr.Bins.Add(Array.Empty<int>()); gr.Added.Add(new()); continue; }
            var pal = (int[])f.Pal.Clone();
            var map = new Dictionary<int, int>();
            for (int i = 15; i >= 1; i--) if (f.ReadOnly || f.UsedIdx.Contains(i)) map[pal[i]] = i;
            var free = new List<int>();
            if (!f.ReadOnly) for (int i = 1; i < 16; i++) if (!f.UsedIdx.Contains(i)) free.Add(i);
            var need = usedBy[b].Where(c => !map.ContainsKey(c)).OrderBy(c => Lum(c)).ThenBy(c => c).ToList();
            var nw = new List<(int, int)>();
            foreach (var c in need) {   // colour already sitting in a free index
               var k = free.FindIndex(i => pal[i] == c);
               if (k >= 0) { map[c] = free[k]; free.RemoveAt(k); }
            }
            foreach (var c in need) {
               if (map.ContainsKey(c)) continue;
               if (free.Count == 0) break;
               var i = free[0]; free.RemoveAt(0);
               pal[i] = c; map[c] = i; nw.Add((i, c));
            }
            gr.Pals.Add(pal); gr.PalMap.Add(map); gr.Bins.Add(usedBy[b].ToArray()); gr.Added.Add(nw);
         }
         var (bins2, assign2) = Pack(rest, Cap, RestartsFor(rest.Count));
         foreach (var cols in bins2) {
            var c = cols.OrderBy(x => Lum(x)).ThenBy(x => x).ToArray();
            var p = new int[16]; p[0] = transColor;
            for (int i = 0; i < c.Length; i++) p[i + 1] = c[i];
            gr.Bins.Add(c); gr.Pals.Add(p);
            var m = new Dictionary<int, int>(); for (int i = 0; i < c.Length; i++) m[c[i]] = i + 1;
            gr.PalMap.Add(m); gr.Added.Add(new());
         }
         for (int i = 0; i < rest.Count; i++) foreach (var u in rest[i].Us) u.Bin = new BinRef(G.S, fixedBins.Count + assign2[i]);
         gr.Extra = bins2.Count;
         gr.BinSets = gr.Bins.Select(b => new HashSet<int>(b)).ToList();
         return gr;
      }

      // ---------------------------------------------------------------- pipeline
      private static Dictionary<int, Dictionary<int, int>> CollectSubs(List<Decision> decisions) {
         var m = new Dictionary<int, Dictionary<int, int>>();
         foreach (var d in decisions) {
            if (d.Kind != DecisionKind.Sub) continue;
            foreach (var s in d.Subs) {
               if (!m.TryGetValue(s.ImageId, out var mm)) m[s.ImageId] = mm = new Dictionary<int, int>();
               foreach (var k in mm.Keys.ToList()) if (mm[k] == s.From) mm[k] = s.To;
               if (!mm.ContainsKey(s.From)) mm[s.From] = s.To;
            }
         }
         foreach (var mm in m.Values) foreach (var k in mm.Keys.ToList()) if (mm[k] == k) mm.Remove(k);
         return m;
      }

      public static StudioResult Run(StudioInput input) {
         var lim = input.Limits;
         var decisions = input.Decisions;
         var subsByImg = CollectSubs(decisions);
         var ovf = new Dictionary<int, bool>();   // imageId -> split
         foreach (var d in decisions) if (d.Kind == DecisionKind.Overflow) ovf[d.ImageId] = d.Split;
         var res = new StudioResult { Add = input.AddActive };
         var utiles = res.UTiles;
         var ukey = new Dictionary<string, UTile>();
         var order = input.Images.Where(i => i.Target == G.P).Concat(input.Images.Where(i => i.Target == G.S)).ToList();
         if (res.Add) order = input.Images.ToList();
         foreach (var img in order) {
            var target = res.Add ? G.S : img.Target;
            var q = img.GetQuant();
            var px = q.Px;
            if (subsByImg.TryGetValue(img.Id, out var sm) && sm.Count > 0) {
               px = (int[])px.Clone();
               for (int i = 0; i < px.Length; i++) if (sm.TryGetValue(px[i], out var t)) px[i] = t;
            }
            int tw = q.W / 8, th = q.H / 8;
            var im = new ImgResult { Img = img, Id = img.Id, W = q.W, H = q.H, Tw = tw, Th = th, Px = px, Base = q.Px, Cells = new Cell[tw * th] };
            var allCols = new HashSet<int>();
            for (int by = 0; by < th / 2; by++) for (int bx = 0; bx < tw / 2; bx++) for (int sub = 0; sub < 4; sub++) {
               int tx = bx * 2 + (sub & 1), ty = by * 2 + (sub >> 1);
               var t = new int[64];
               for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) t[y * 8 + x] = px[(ty * 8 + y) * q.W + tx * 8 + x];
               var counts = CountColors(t);
               foreach (var c in counts.Keys) allCols.Add(c);
               var cell = new Cell { Tx = tx, Ty = ty, Ncol = counts.Count, Orig = t };
               im.Cells[ty * tw + tx] = cell; im.Seq.Add(cell);
               if (counts.Count == 0) { cell.Empty = true; continue; }
               var parts = new List<int[]> { t };
               if (counts.Count > Cap) {
                  var mode = ovf.TryGetValue(img.Id, out var split) ? (split ? OverflowMode.Split : OverflowMode.Reduce) : OverflowMode.Auto;
                  cell.Ov = mode; im.Overflow.Add(cell);
                  if (mode == OverflowMode.Split) {
                     parts = SplitTile(t).Select(p => {
                        if (CountColors(p).Count > Cap) { var r = ReduceTile(p); cell.Err = Math.Max(cell.Err, r.maxD); return r.px; }
                        return p;
                     }).ToList();
                  } else {
                     var r = ReduceTile(t); parts = new List<int[]> { r.px }; cell.Err = r.maxD;
                  }
               }
               for (int layer = 0; layer < parts.Count; layer++) {
                  var c = Canon(parts[layer]);
                  if (!ukey.TryGetValue(c.key, out var u)) {
                     u = new UTile { Id = utiles.Count, Px = c.arr, Colors = CountColors(c.arr).Keys.OrderBy(v => v).ToArray(), Group = target };
                     utiles.Add(u); ukey[c.key] = u;
                  }
                  if (target == G.P) u.Group = G.P;
                  u.Occ++; u.Imgs[img.Id] = u.Imgs.TryGetValue(img.Id, out var nn) ? nn + 1 : 1;
                  cell.Parts.Add(new Part { U = u.Id, F = c.f, Layer = layer });
               }
            }
            im.Ncol = allCols.Count;
            res.Imgs.Add(im);
         }

         // palettes: primary first, then secondary (which can reuse primary palettes)
         var firstKey = order.FirstOrDefault(i => i.Trans == TransMode.Color);
         res.TransColor = firstKey != null ? RgbToGba(firstKey.TransR, firstKey.TransG, firstKey.TransB) : 0x7C1F;
         List<ColorSet> MkSets(IEnumerable<UTile> list) {
            var sm = new Dictionary<string, ColorSet>(); var sets = new List<ColorSet>();
            foreach (var u in list) {
               var k = string.Join(",", u.Colors);
               if (!sm.TryGetValue(k, out var s)) { s = new ColorSet { Colors = u.Colors }; sm[k] = s; sets.Add(s); }
               s.Weight += u.Occ; s.Us.Add(u);
            }
            return sets;
         }
         foreach (var g in G.Both) {
            var us = utiles.Where(u => u.Group == g).ToList();
            if (g == G.S && res.Add) { res.Groups[G.S] = PackIntoExisting(input, MkSets(us), res.TransColor); res.Groups[G.S].Used = us.Count > 0; continue; }
            var pending = new List<UTile>();
            foreach (var u in us) {
               if (g == G.S && res.Groups[G.P] != null) {
                  var b = res.Groups[G.P].BinSets.FindIndex(bs => u.Colors.All(bs.Contains));
                  if (b >= 0) { u.Bin = new BinRef(G.P, b); continue; }
               }
               pending.Add(u);
            }
            var sets = MkSets(pending);
            var (bins0, assign) = Pack(sets, Cap, RestartsFor(sets.Count));
            var bins = bins0.Select(cols => cols.OrderBy(c => Lum(c)).ThenBy(c => c).ToArray()).ToList();
            for (int i = 0; i < sets.Count; i++) foreach (var u in sets[i].Us) u.Bin = new BinRef(g, assign[i]);
            var gr = new GroupResult { Bins = bins, Sets = sets, Assign = assign, Used = us.Count > 0 };
            gr.BinSets = bins.Select(b => new HashSet<int>(b)).ToList();
            gr.PalMap = bins.Select(b => { var m = new Dictionary<int, int>(); for (int i = 0; i < b.Length; i++) m[b[i]] = i + 1; return m; }).ToList();
            gr.Pals = bins.Select(b => { var p = new int[16]; p[0] = res.TransColor; for (int i = 0; i < b.Length; i++) p[i + 1] = b[i]; return p; }).ToList();
            res.Groups[g] = gr;
         }

         // final 4bpp tiles, deduplicated across palettes too
         var fkey = new[] { new Dictionary<string, (TileRef r, int f)>(), new Dictionary<string, (TileRef r, int f)>() };
         var recycle = new List<int>();
         TileRef PushFinal(int g, byte[] arr, string key, BinRef bin) {
            var finals = res.Groups[g].Finals;
            int n = finals.Count;
            if (g == G.S && recycle.Count > 0) { n = recycle[0]; recycle.RemoveAt(0); finals[n] = new FinalTile { Data = arr, Bin = bin, Recycled = true }; }
            else finals.Add(new FinalTile { Data = arr, Bin = bin });
            var r = new TileRef(g, n); fkey[g][key] = (r, 0); return r;
         }
         (string key, byte[] arr, int f) CanonFinal(UTile u) {
            if (u.Cf == null) {
               var pm = res.Groups[u.Bin.G].PalMap[u.Bin.B];
               var data = new byte[64];
               for (int i = 0; i < 64; i++) data[i] = (byte)(u.Px[i] == Transparent ? 0 : pm[u.Px[i]]);
               u.Cf = Canon(data);
            }
            return u.Cf.Value;
         }
         if (res.Add) {
            // existing tiles join the list (same numbers as in the ROM) and can be reused; for equal drawings a tile used by blocks wins
            var ex = input.Existing;
            var unused = new HashSet<int>(ex.Groups[G.S].UnusedTiles);
            foreach (var g in G.Both) {
               var tiles = ex.TilesOf(g);
               foreach (var t in tiles) res.Groups[g].Finals.Add(new FinalTile { Data = t, Existing = true });
               var ks = Enumerable.Range(0, tiles.Length).ToList();
               if (g == G.S) ks = ks.OrderBy(k => unused.Contains(k) ? 1 : 0).ThenBy(k => k).ToList();
               foreach (var k in ks) {
                  var c = Canon(tiles[k]);
                  if (!fkey[g].ContainsKey(c.key)) fkey[g][c.key] = (new TileRef(g, k), c.f);
               }
               res.Groups[g].ExTiles = tiles.Length;
            }
            // new tiles fill the tileset from the top: first the tiles no block uses, then at the end
            // (except free tiles the new graphics reuse as they are)
            if (!decisions.Any(d => d.Kind == DecisionKind.KeepUnused)) {
               var reused = new HashSet<int>();
               foreach (var u in utiles) {
                  if (u.Group != G.S) continue;
                  var c = CanonFinal(u);
                  if (fkey[G.P].TryGetValue(c.key, out var rp)) continue;
                  if (fkey[G.S].TryGetValue(c.key, out var rs)) reused.Add(rs.r.N);
               }
               recycle = unused.Where(k => !reused.Contains(k)).OrderBy(k => k).ToList();
            }
         } else if (res.Groups[G.P].Used) {
            var z = new byte[64];
            PushFinal(G.P, z, Key(z), new BinRef(G.P, 0));   // tile 0 stays empty
         }
         foreach (var im in res.Imgs) foreach (var cell in im.Seq) foreach (var part in cell.Parts) {
            var u = utiles[part.U];
            if (u.Final == null) {
               var c = CanonFinal(u);
               (TileRef r, int f) found;
               if (u.Group == G.S && fkey[G.P].TryGetValue(c.key, out var rp)) found = rp;
               else if (fkey[u.Group].TryGetValue(c.key, out var rg)) found = rg;
               else found = (PushFinal(u.Group, c.arr, c.key, u.Bin), 0);
               u.Final = (found.r, c.f ^ found.f);   // found.f: orientation of an existing tile against the canonical form
            }
            part.Tile = u.Final.Value.r; part.Flip = part.F ^ u.Final.Value.f; part.Bin = u.Bin;
         }
         foreach (var im in res.Imgs) {
            var ps = new Dictionary<BinRef, BinRef>();
            foreach (var cell in im.Seq) foreach (var p in cell.Parts) ps[p.Bin] = p.Bin;
            im.PalsUsed = ps.Values.OrderBy(b => b.G).ThenBy(b => b.B).ToList();
         }
         foreach (var im in res.Imgs) res.ById[im.Id] = im;
         res.Blocks = BuildBlocks(input, res);
         return res;
      }

      // ---------------------------------------------------------------- 16x16 blocks (metatiles)
      // a block = 8 entries of 16 bits (bottom layer: top-left, top-right, bottom-left, bottom-right; then top layer) + attribute
      public static int EncEntry(StudioInput input, Entry e) {
         if (e.Raw != null) return e.Raw.Value;
         if (e.Bin == null) return 0;
         var s = Math.Max(0, SlotOf(input, e.Bin.Value.G, e.Bin.Value.B));
         return (TileNum(input, e.Tile) & 0x3FF) | ((e.Flip & 1) << 10) | ((e.Flip & 2) << 10) | (s << 12);
      }
      private static Entry EntryOf(Part p) => p == null ? Entry.Empty : new Entry { Tile = p.Tile, Flip = p.Flip, Bin = p.Bin };
      public static Cell[] BlockCells(ImgResult im, int bx, int by) => Enumerable.Range(0, 4).Select(s => im.Cells[(by * 2 + (s >> 1)) * im.Tw + bx * 2 + (s & 1)]).ToArray();

      // background: a block of an image, or (add mode) an existing block of the blockset (entries copied as they are)
      private static Entry[] BgOf(StudioInput input, StudioResult res, StudioImage img) {
         var r = img.Bg; if (r == null) return null;
         if (r.Existing) {
            if (!input.AddActive) return null;
            var blocks = input.Existing.Groups[G.S].Blocks;
            if (r.Slot >= blocks.Count || blocks[r.Slot].Empty) return null;
            return blocks[r.Slot].Words.Take(4).Select(w => new Entry { Raw = w }).ToArray();
         }
         if (!res.ById.TryGetValue(r.ImageId, out var b)) return null;
         var imgTarget = res.Add ? G.S : img.Target;
         var bTarget = res.Add ? G.S : b.Img.Target;
         if (!(bTarget == G.P || bTarget == imgTarget) || r.Bx >= b.Tw / 2 || r.By >= b.Th / 2) return null;
         return BlockCells(b, r.Bx, r.By).Select(c => EntryOf(c.Parts.FirstOrDefault())).ToArray();
      }

      private static BlocksResult BuildBlocks(StudioInput input, StudioResult res) {
         var lim = input.Limits;
         bool add = res.Add, shape = input.ShapeLayout && !add;
         var output = new BlocksResult();
         var keys = new[] { new Dictionary<string, TileRef>(), new Dictionary<string, TileRef>() };
         var E4 = new[] { Entry.Empty, Entry.Empty, Entry.Empty, Entry.Empty };
         var emptyBlock = new BlockContent { Entries = E4.Concat(E4).ToArray(), Words = new int[8], Attr = 0, Empty = true };
         foreach (var g in G.Both) foreach (var im in res.Imgs.Where(i => (res.Add ? G.S : i.Img.Target) == g)) {
            int bw = im.Tw / 2, bh = im.Th / 2;
            var modes = im.Img.BlockModes;
            var bg = BgOf(input, res, im.Img);
            im.Bw = bw; im.Bh = bh; im.Blocks = new BlockSlot[bw * bh]; im.Conflicts = 0;
            for (int by = 0; by < bh; by++) {
               if (shape) while (output.Out[g].Count % 8 != 0) output.Out[g].Add(emptyBlock);
               for (int bx = 0; bx < bw; bx++) {
                  var cells = BlockCells(im, bx, by);
                  var mode = modes.TryGetValue((bx, by), out var md) ? md : BlockMode.Bottom;
                  bool hasSplit = cells.Any(c => c.Parts.Count > 1), hasTr = cells.Any(c => c.Empty || c.Orig.Contains(Transparent));
                  if (cells.All(c => c.Empty) && bg == null) { if (shape) output.Out[g].Add(emptyBlock); continue; }
                  Entry[] P0() => cells.Select(c => EntryOf(c.Parts.Count > 0 ? c.Parts[0] : null)).ToArray();
                  Entry[] P1() => cells.Select(c => EntryOf(c.Parts.Count > 1 ? c.Parts[1] : null)).ToArray();
                  Entry[] bottom, top; uint attr = 0; string conflict = null; bool usesBg = false;
                  if (hasSplit) { bottom = P0(); top = P1(); attr = lim.CoveredAttr; if (mode == BlockMode.Top) conflict = "top"; else if (bg != null && hasTr) conflict = "bg"; }
                  else if (bg != null && hasTr) { bottom = bg; top = P0(); attr = mode == BlockMode.Top ? 0 : lim.CoveredAttr; usesBg = true; }
                  else if (mode == BlockMode.Top) { bottom = bg ?? E4; top = P0(); usesBg = bg != null; }
                  else { bottom = P0(); top = E4; }
                  if (top.All(e => e.IsBlank)) attr = 0;   // empty top layer: the type doesn't matter, so duplicates merge
                  var entries = bottom.Concat(top).ToArray();
                  var content = new BlockContent { Entries = entries, Words = entries.Select(e => EncEntry(input, e)).ToArray(), Attr = attr, From = (im.Id, bx, by) };
                  if (conflict != null) im.Conflicts++;
                  if (add && g == G.S) { im.Blocks[by * bw + bx] = new BlockSlot { Content = content, Mode = mode, Attr = attr, Conflict = conflict, UsesBg = usesBg }; continue; }
                  var key = content.Key;
                  TileRef? r = null;
                  if (!shape) {
                     if (g == G.S && keys[G.P].TryGetValue(key, out var rp)) r = rp;
                     else if (keys[g].TryGetValue(key, out var rg)) r = rg;
                  }
                  if (r == null) {
                     r = new TileRef(g, output.Out[g].Count); output.Out[g].Add(content);
                     if (!keys[g].ContainsKey(key)) keys[g][key] = r.Value;
                  }
                  im.Blocks[by * bw + bx] = new BlockSlot { Content = output.Out[r.Value.G][r.Value.N], Ref = r, Mode = mode, Attr = attr, Conflict = conflict, UsesBg = usesBg };
               }
            }
         }
         if (add) output.Place = PlaceBlocks(input, res.Imgs);
         return output;
      }

      // add mode: which slot of the secondary blockset gets each new block
      private static Placement PlaceBlocks(StudioInput input, List<ImgResult> imgs) {
         var exB = input.Existing.Groups[G.S].Blocks;
         int N = exB.Count, MAX = input.Limits.SecondaryBlocks;
         bool Occupied(int s) => s < N && !exB[s].Empty;
         var pl = new Placement { N = N };
         var keys = new Dictionary<string, int>();
         foreach (var im in imgs) {
            var list = new List<int>();
            for (int i = 0; i < im.Blocks.Length; i++) if (im.Blocks[i] != null) list.Add(i);
            im.Anchor = null;
            if (list.Count == 0) continue;
            var place = im.Img.Place;
            var rect = !input.FillPlacement && im.Bw <= 8;
            int Target(int a, int i) => a + i / im.Bw * 8 + i % im.Bw;
            if (rect) {
               bool Fits(int a) => a % 8 + im.Bw <= 8 && list.All(i => { var s = Target(a, i); return s < MAX && !pl.Taken.ContainsKey(s) && !Occupied(s); });
               var a = place != null ? place.Slot : -1;
               if (a < 0) for (int s = 0; s < MAX; s++) if (Fits(s)) { a = s; break; }
               if (a < 0) { pl.Unplaced.Add(new Unplaced(im, list.Count, "spazio")); continue; }
               im.Anchor = a;
               foreach (var i in list) {
                  var s = Target(a, i); var b = im.Blocks[i];
                  if (s >= MAX || a % 8 + im.Bw > 8) { pl.Conflicts.Add(new PlaceConflict(im, i, s, "fuori", null)); continue; }
                  if (pl.Taken.TryGetValue(s, out var other)) { pl.Conflicts.Add(new PlaceConflict(im, i, s, "altro", other.im)); continue; }
                  if (Occupied(s) && !(place != null && place.Overwrite)) pl.Conflicts.Add(new PlaceConflict(im, i, s, "esistente", null));
                  pl.Taken[s] = (im, i); b.Ref = new TileRef(G.S, s);
               }
            } else {
               int miss = 0;
               foreach (var i in list) {
                  var b = im.Blocks[i]; var key = b.Content.Key;
                  if (keys.TryGetValue(key, out var known)) { b.Ref = new TileRef(G.S, known); continue; }
                  int s = 0;
                  while (s < MAX && (pl.Taken.ContainsKey(s) || Occupied(s))) s++;
                  if (s >= MAX) { miss++; continue; }
                  pl.Taken[s] = (im, i); keys[key] = s; b.Ref = new TileRef(G.S, s);
               }
               if (miss > 0) pl.Unplaced.Add(new Unplaced(im, miss, "spazio"));
            }
         }
         pl.Overwrite = pl.Taken.Keys.Count(Occupied);
         pl.Added = pl.Taken.Count - pl.Overwrite;
         return pl;
      }

      // ---------------------------------------------------------------- stats
      public static GroupStats Stats(StudioInput input, StudioResult res, int g) {
         var gr = res.Groups[g];
         if (g == G.S && res.Add) {
            var pl = res.Blocks.Place;
            return new GroupStats {
               Tiles = gr.Finals.Count(f => f != null && !f.Existing), Pals = gr.Extra, Colors = gr.Added.Sum(a => a.Count),
               Blocks = pl?.Added ?? 0, Recycled = gr.Finals.Count(f => f != null && f.Recycled), Overwrite = pl?.Overwrite ?? 0,
               UnplacedBlocks = pl?.Unplaced.Sum(u => u.N) ?? 0, Conflicts = pl?.Conflicts.Count ?? 0,
            };
         }
         return new GroupStats { Tiles = gr.Finals.Count - gr.ExTiles, Pals = gr.Bins.Count, Colors = gr.Bins.Sum(b => b.Length), Blocks = res.Blocks.Out[g].Count };
      }

      // ---------------------------------------------------------------- rendering (ARGB, 0 = transparent)
      public static void DrawTile(int[] d, int W, int ox, int oy, byte[] data, int flip, int[] pal) {
         var t = Flip(data, flip);
         for (int p = 0; p < 64; p++) {
            var idx = t[p]; if (idx == 0) continue;
            int x = ox + (p & 7), y = oy + (p >> 3);
            if (x < 0 || y < 0 || x >= W || (y * W + x) >= d.Length) continue;
            d[y * W + x] = GbaToArgb(pal[idx]);
         }
      }

      public static void DrawExWord(StudioExisting ex, int[] d, int W, int tx, int ty, int w) {
         var t = ex.Tile(w & 0x3FF); var pal = ex.Pal(w >> 12);
         int hf = (w >> 10) & 1, vf = (w >> 11) & 1;
         if (t == null && (w & 0x3FF) == 0) return;
         for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) {
            var o = (ty + y) * W + tx + x;
            if (o < 0 || o >= d.Length) continue;
            var idx = t == null ? -1 : t[(vf != 0 ? 7 - y : y) * 8 + (hf != 0 ? 7 - x : x)];
            if (t == null || pal == null) {
               if (t != null && idx == 0) continue;
               var c = ((x >> 1) + (y >> 1)) & 1;
               d[o] = c != 0 ? unchecked((int)0xFFFF00FF) : unchecked((int)0xFF780078);
               continue;
            }
            if (idx == 0) continue;
            d[o] = GbaToArgb(pal[idx]);
         }
      }
      public static void DrawExBlock(StudioExisting ex, int[] d, int W, int ox, int oy, int[] words) {
         for (int i = 0; i < 8; i++) DrawExWord(ex, d, W, ox + ((i & 1) << 3), oy + ((i & 2) << 2), words[i]);
      }

      public static void DrawBlock(StudioInput input, StudioResult res, int[] d, int W, int ox, int oy, BlockContent blk) {
         for (int i = 0; i < 8; i++) {
            var e = blk.Entries[i];
            int tx = ox + ((i & 1) << 3), ty = oy + ((i & 2) << 2);
            if (e.Raw != null) { DrawExWord(input.Existing, d, W, tx, ty, e.Raw.Value); continue; }
            if (e.Bin == null) continue;
            var ft = res.Groups[e.Tile.G].Finals[e.Tile.N];
            var pal = res.Groups[e.Bin.Value.G].Pals[e.Bin.Value.B];
            DrawTile(d, W, tx, ty, ft.Data, e.Flip, pal);
         }
      }

      public static int[] RenderResult(StudioResult res, ImgResult im) {
         var d = new int[im.W * im.H];
         foreach (var cell in im.Seq) foreach (var p in cell.Parts.OrderBy(p => p.Layer)) {
            var ft = res.Groups[p.Tile.G].Finals[p.Tile.N];
            var pal = res.Groups[p.Bin.G].Pals[p.Bin.B];
            DrawTile(d, im.W, cell.Tx * 8, cell.Ty * 8, ft.Data, p.Flip, pal);
         }
         return d;
      }

      public static int[] RenderBlocksView(StudioInput input, StudioResult res, ImgResult im) {
         var d = new int[im.W * im.H];
         for (int i = 0; i < im.Blocks.Length; i++) {
            var b = im.Blocks[i]; if (b == null) continue;
            DrawBlock(input, res, d, im.W, i % im.Bw * 16, i / im.Bw * 16, b.Content);
         }
         return d;
      }

      public static int[] PxToArgb(int[] px) {
         var d = new int[px.Length];
         for (int i = 0; i < px.Length; i++) d[i] = px[i] == Transparent ? 0 : GbaToArgb(px[i]);
         return d;
      }

      public static int[] OrigToArgb(StudioImage img, int W, int H) {
         var d = new int[W * H];
         for (int y = 0; y < img.H; y++) for (int x = 0; x < img.W; x++) {
            var i = (y * img.W + x) * 4;
            var a = img.Rgba[i + 3];
            if (a == 0) continue;
            d[y * W + x] = (a << 24) | (img.Rgba[i] << 16) | (img.Rgba[i + 1] << 8) | img.Rgba[i + 2];
         }
         return d;
      }
   }
}
