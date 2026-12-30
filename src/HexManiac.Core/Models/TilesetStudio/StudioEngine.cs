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
      /// <summary> "albero" or "albero B" when the image is spread over more palettes. </summary>
      public static string PartName(StudioResult res, ImgPart p) {
         var name = res.ById.TryGetValue(p.ImageId, out var im) ? im.Img.Name : "?";
         return res.Plans.TryGetValue(p.ImageId, out var plan) && plan.Parts.Count > 1 ? name + " " + p.Letter : name;
      }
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

      // add mode: the existing palettes are fixed bins (index = slot), with locked colours.
      // Primary palettes are read-only, unless some image goes into the primary: then their free indices
      // (free in every map sharing the primary) can take new colours too.
      public static List<FixedBin> ExistingBins(StudioInput input, StudioExisting free = null) {
         var ex = free ?? input.Existing; var lim = input.Limits;
         var used = ex.Groups[G.S].UsedIdx;
         var over = input.OverwrittenSlots;
         var wp = input.AddPrimary && ex.Share.Valid;
         var result = new List<FixedBin>();
         for (int s = 0; s < lim.TotalPals; s++) {
            var pal = ex.Pal(s);
            var grp = s < lim.PrimaryPals ? G.P : G.S;
            if (pal == null) { result.Add(new FixedBin { Slot = s, Group = grp }); continue; }
            if (grp == G.P && !wp) {
               var set = pal.Skip(1).Distinct().ToList();
               result.Add(new FixedBin { Slot = s, Usable = true, ReadOnly = true, Colors = set, Original = set, Cap = set.Count, Pal = pal, Group = G.P });
               continue;
            }
            var u = grp == G.P ? ex.PrimaryUsedIdx(s) : used.TryGetValue(s, out var uu) ? uu : new HashSet<int>();
            var f = new FixedBin { Slot = s, Usable = true, Pal = pal, UsedIdx = u, IdxUse = grp == G.P ? ex.PrimaryIdxUse(s) : ex.IdxUse(s), Overwritten = over.Contains(s), Group = grp };
            f.Original = u.Select(i => pal[i]).Distinct().ToList();
            if (f.Overwritten) { f.Colors = new List<int>(); f.Cap = 15; }   // every index can take a new colour
            else { f.Colors = f.Original.ToList(); f.Cap = f.Colors.Count + (15 - u.Count); }
            result.Add(f);
         }
         return result;
      }

      // like Pack(), but into palettes that already exist: locked colours and a cap per bin, no new palettes
      // keepOrder: the first try follows the order of the sets (image order), so equal choices give consecutive palettes
      // groups: tileset of each set. Primary sets go first and only into writable primary palettes;
      // a secondary set may use a primary palette only with colours that were already there.
      public static int[] PackFixed(List<ColorSet> sets, List<FixedBin> fixedBins, int restarts, int[] pins = null, bool keepOrder = false, int[] groups = null) {
         int n = sets.Count;
         var cidx = new Dictionary<int, int>();
         void Reg(int c) { if (!cidx.ContainsKey(c)) cidx[c] = cidx.Count; }
         foreach (var s in sets) foreach (var c in s.Colors) Reg(c);
         foreach (var f in fixedBins) { foreach (var c in f.Colors) Reg(c); foreach (var c in f.Original) Reg(c); }
         int W = Math.Max(1, (cidx.Count + 31) >> 5);
         uint[] Mk(IEnumerable<int> cols) { var b = new uint[W]; foreach (var c in cols) { var i = cidx[c]; b[i >> 5] |= 1u << (i & 31); } return b; }
         var bits = sets.Select(s => Mk(s.Colors)).ToArray();
         var fb = fixedBins.Select(f => Mk(f.Colors)).ToArray();
         var ob = fixedBins.Select(f => Mk(f.Original)).ToArray();
         var obCount = fixedBins.Select(f => f.Original.Distinct().Count()).ToArray();
         var sizes = sets.Select(s => s.Colors.Length).ToArray();
         int UnionCount(uint[] a, uint[] b) { int k = 0; for (int i = 0; i < W; i++) k += PopCount(a[i] | b[i]); return k; }
         int GroupOf(int si) => groups == null ? G.S : groups[si];
         var rnd = Mulberry32(0x5EED);
         var baseOrder = keepOrder ? Enumerable.Range(0, n).ToList() : Enumerable.Range(0, n).OrderByDescending(i => sizes[i]).ThenByDescending(i => sets[i].Weight).ThenBy(i => i).ToList();
         int[] bestAssign = null; long bestLost = 0, bestAdded = 0;
         for (int r = 0; r < Math.Max(1, restarts); r++) {
            var order = baseOrder;
            if (r > 0) {
               var key = new double[n];
               for (int i = 0; i < n; i++) key[i] = sizes[i] + rnd() * 4;
               order = baseOrder.Select((v, idx) => (v, idx)).OrderByDescending(x => key[x.v]).ThenBy(x => x.idx).Select(x => x.v).ToList();
            }
            if (groups != null) order = order.Where(si => groups[si] == G.P).Concat(order.Where(si => groups[si] != G.P)).ToList();
            var binBits = fb.Select(b => (uint[])b.Clone()).ToArray();
            var binCount = fixedBins.Select(f => f.Colors.Count).ToArray();
            var assign = Enumerable.Repeat(-1, n).ToArray();
            long lost = 0, added = 0;
            bool Fits(int si, int b, out int u) {
               var f = fixedBins[b]; u = 0;
               if (!f.Usable) return false;
               if (GroupOf(si) == G.P) {
                  if (f.Group != G.P || f.ReadOnly) return false;
                  u = UnionCount(binBits[b], bits[si]); return u <= f.Cap;
               }
               if (f.Group == G.P && !f.ReadOnly) {   // secondary graphics in a primary palette: only the colours it already had
                  if (f.Overwritten || UnionCount(ob[b], bits[si]) != obCount[b]) return false;
                  u = UnionCount(binBits[b], bits[si]); return true;
               }
               u = UnionCount(binBits[b], bits[si]); return u <= f.Cap;
            }
            var pinOrder = Enumerable.Range(0, n).Where(si => pins != null && pins[si] >= 0).OrderBy(si => GroupOf(si) == G.P ? 0 : 1).ThenBy(si => si);
            foreach (var si in pinOrder) {   // sets the user put in a given palette go first
               var b = pins[si];
               if (b < fixedBins.Count && Fits(si, b, out var u)) { for (int i = 0; i < W; i++) binBits[b][i] |= bits[si][i]; added += u - binCount[b]; binCount[b] = u; assign[si] = b; continue; }
               lost += sizes[si] * (long)sets[si].Weight;
            }
            foreach (var si in order) {
               if (pins != null && pins[si] >= 0) continue;
               int bb = -1, ba = int.MaxValue;
               for (int b = 0; b < fixedBins.Count; b++) {
                  if (!Fits(si, b, out var u)) continue;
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

      // add mode: fixed bins, new colours in free indices, the rest in "outside" palettes (one list per tileset)
      private static GroupResult PackIntoExisting(StudioInput input, StudioExisting ex, List<ColorSet> sets, int transColor, int[] pins = null, int[] groups = null) {
         var fixedBins = ExistingBins(input, ex);
         var assign = PackFixed(sets, fixedBins, RestartsFor(sets.Count), pins, keepOrder: pins != null, groups: groups);
         var usedBy = fixedBins.Select(_ => new HashSet<int>()).ToList();
         var restP = new List<ColorSet>(); var restS = new List<ColorSet>();
         for (int i = 0; i < sets.Count; i++) {
            var b = assign[i];
            if (b >= 0) { foreach (var c in sets[i].Colors) usedBy[b].Add(c); foreach (var u in sets[i].Us) u.Bin = new BinRef(G.S, b); }
            else if (groups != null && groups[i] == G.P) restP.Add(sets[i]);
            else restS.Add(sets[i]);
         }
         var rest = restP.Concat(restS).ToList();
         var gr = new GroupResult { Sets = sets, Assign = assign, Fixed = fixedBins, UnplacedSets = rest, UnplacedGroups = restP.Select(_ => G.P).Concat(restS.Select(_ => G.S)).ToList() };
         for (int b = 0; b < fixedBins.Count; b++) {
            var f = fixedBins[b];
            if (!f.Usable) { gr.Pals.Add(new int[16]); gr.PalMap.Add(new()); gr.Bins.Add(Array.Empty<int>()); gr.Added.Add(new()); continue; }
            var pal = (int[])f.Pal.Clone();
            var map = new Dictionary<int, int>();
            for (int i = 15; i >= 1; i--) if (f.ReadOnly || f.Locked(i)) map[pal[i]] = i;
            var free = new List<int>();
            if (!f.ReadOnly) for (int i = 1; i < 16; i++) if (!f.Locked(i)) free.Add(i);
            // overwritten palette: colours already there keep their index, the others replace first the indices fewer blocks use
            if (f.Overwritten) free = free.OrderBy(i => f.IdxUse[i]).ThenBy(i => i).ToList();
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
         foreach (var (list, g) in new[] { (restP, G.P), (restS, G.S) }) {
            var (bins2, assign2) = Pack(list, Cap, RestartsFor(list.Count));
            var first = gr.Bins.Count;
            foreach (var cols in bins2) {
               var c = cols.OrderBy(x => Lum(x)).ThenBy(x => x).ToArray();
               var p = new int[16]; p[0] = transColor;
               for (int i = 0; i < c.Length; i++) p[i + 1] = c[i];
               gr.Bins.Add(c); gr.Pals.Add(p);
               var m = new Dictionary<int, int>(); for (int i = 0; i < c.Length; i++) m[c[i]] = i + 1;
               gr.PalMap.Add(m); gr.Added.Add(new()); gr.ExtraGroup.Add(g);
            }
            for (int i = 0; i < list.Count; i++) foreach (var u in list[i].Us) u.Bin = new BinRef(G.S, first + assign2[i]);
         }
         gr.Extra = gr.ExtraGroup.Count;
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

      private static List<ColorSet> MkSets(IEnumerable<UTile> list) {
         var sm = new Dictionary<string, ColorSet>(); var sets = new List<ColorSet>();
         foreach (var u in list) {
            var k = string.Join(",", u.Colors);
            if (!sm.TryGetValue(k, out var s)) { s = new ColorSet { Colors = u.Colors }; sm[k] = s; sets.Add(s); }
            s.Weight += u.Occ; s.Us.Add(u);
         }
         return sets;
      }

      // one image -> 8x8 cells -> unique tiles (UTile ids are indices into `utiles`)
      private static ImgResult BuildImage(StudioImage img, StudioImage.Quant q, int[] px, int target, Dictionary<int, bool> ovf, List<UTile> utiles, Dictionary<string, UTile> ukey) {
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
         return im;
      }

      // palettes per image: how many palettes the image's tiles need (each tile's colours stay together in one palette).
      // With a limit, the closest colours are merged (the more used one stays) until the image fits in that many palettes.
      public static ImgPalPlan PlanImage(int imageId, List<UTile> us, int? limit) {
         var plan = new ImgPalPlan();
         var sets = MkSets(us);
         var cols = new HashSet<int>(); foreach (var u in us) foreach (var c in u.Colors) cols.Add(c);
         plan.Colors = cols.Count;
         var (bins, assign) = Pack(sets, Cap, RestartsFor(sets.Count));
         plan.Natural = bins.Count;
         if (limit == null || bins.Count <= limit.Value) {
            for (int b = 0; b < bins.Count; b++) plan.Parts.Add(new ImgPart { ImageId = imageId, Index = b, Colors = bins[b].OrderBy(c => c).ToArray() });
            for (int i = 0; i < sets.Count; i++) { var p = plan.Parts[assign[i]]; p.Us.AddRange(sets[i].Us); p.Weight += sets[i].Weight; }
            return plan;
         }
         var k = Math.Max(1, limit.Value);
         var weight = new Dictionary<int, long>();
         foreach (var u in us) foreach (var (c, n) in CountColors(u.Px)) weight[c] = (weight.TryGetValue(c, out var w) ? w : 0) + (long)n * u.Occ;
         var map = cols.ToDictionary(c => c, c => c);
         var reps = cols.OrderBy(c => c).ToList();
         if (reps.Count > Math.Max(220, Cap * k)) {   // many shades: a quick first pass, so the pair search below stays fast
            var quick = StudioReduce.Map(weight, Math.Max(220, Cap * k));
            foreach (var (from, to) in quick) { map[from] = to; weight[to] += weight[from]; reps.Remove(from); }
         }
         while (reps.Count > 1) {
            if (reps.Count <= Cap * k) {
               var msets = sets.Select(st => new ColorSet { Colors = st.Colors.Select(c => map[c]).Distinct().OrderBy(c => c).ToArray(), Weight = st.Weight }).ToList();
               if (msets.All(m => m.Colors.Length <= Cap) && Pack(msets, Cap, 4).bins.Count <= k) break;
            }
            int bi = 0, bj = 1; double bd = double.PositiveInfinity;
            for (int i = 0; i < reps.Count; i++) for (int j = i + 1; j < reps.Count; j++) {
               var d = DE(reps[i], reps[j]);
               if (d < bd) { bd = d; bi = i; bj = j; }
            }
            int keep = reps[bi], drop = reps[bj];
            if (weight[drop] > weight[keep]) (keep, drop) = (drop, keep);
            weight[keep] += weight[drop];
            foreach (var key in map.Keys.ToList()) if (map[key] == drop) map[key] = keep;
            reps.Remove(drop);
         }
         foreach (var (c, t) in map) if (c != t) { plan.Merges.Add((c, t)); plan.MaxD = Math.Max(plan.MaxD, DE(c, t)); }
         return plan;   // the parts come from a second plan, after the tiles are rebuilt with the merged colours
      }

      // new tileset, palettes per image: each part goes in a palette slot (the one the user chose, else the fullest one it fits in)
      private static GroupResult AssignParts(StudioInput input, StudioResult res, int g, List<ImgPart> parts) {
         var lim = input.Limits;
         int maxP = lim.MaxPals(g), first = lim.FirstSlot(g);
         var bins = new List<HashSet<int>>();
         for (int i = 0; i < maxP; i++) bins.Add(new HashSet<int>());
         var gp = g == G.S ? res.Groups[G.P] : null;
         bool Fits(HashSet<int> b, ImgPart p) => b.Count + p.Colors.Count(c => !b.Contains(c)) <= Cap;
         void Put(int b, ImgPart p) { while (bins.Count <= b) bins.Add(new HashSet<int>()); foreach (var c in p.Colors) bins[b].Add(c); p.Bin = new BinRef(g, b); }
         var auto = new List<ImgPart>();
         foreach (var p in parts) {
            p.Bin = null; p.PinFailed = false;
            var pb = p.Pin - first;
            if (p.Pin >= 0 && pb >= 0 && pb < maxP) {
               if (Fits(bins[pb], p)) Put(pb, p); else p.PinFailed = true;
               continue;
            }
            if (gp != null) {   // a secondary part whose colours are all in a primary palette uses that one
               var b = gp.BinSets.FindIndex(bs => bs.Count > 0 && p.Colors.All(bs.Contains));
               if (b >= 0) { p.Bin = new BinRef(G.P, b); continue; }
            }
            auto.Add(p);
         }
         foreach (var p in auto) {   // image order: equal choices give consecutive palettes
            int best = -1, ba = int.MaxValue;
            for (int b = 0; b < bins.Count; b++) {
               if (bins[b].Count == 0 || !Fits(bins[b], p)) continue;
               var add = p.Colors.Count(c => !bins[b].Contains(c));
               if (add < ba || (add == ba && bins[b].Count > bins[best].Count)) { ba = add; best = b; }
            }
            if (best < 0) { best = bins.FindIndex(b => b.Count == 0); if (best < 0) best = bins.Count; }
            Put(best, p);
         }
         foreach (var p in parts.Where(p => p.PinFailed)) {   // doesn't fit where the user wanted it: shown outside the limit
            var best = -1;
            for (int b = maxP; b < bins.Count; b++) if (bins[b].Count > 0 && Fits(bins[b], p)) { best = b; break; }
            Put(best >= 0 ? best : Math.Max(maxP, bins.Count), p);
         }
         var gr = new GroupResult { Bins = bins.Select(b => b.OrderBy(c => Lum(c)).ThenBy(c => c).ToArray()).ToList() };
         gr.BinSets = gr.Bins.Select(b => new HashSet<int>(b)).ToList();
         gr.PalMap = gr.Bins.Select(b => { var m = new Dictionary<int, int>(); for (int i = 0; i < b.Length; i++) m[b[i]] = i + 1; return m; }).ToList();
         gr.Pals = gr.Bins.Select(b => { var pal = new int[16]; pal[0] = res.TransColor; for (int i = 0; i < b.Length; i++) pal[i + 1] = b[i]; return pal; }).ToList();
         foreach (var p in parts) if (p.Bin != null) foreach (var u in p.Us) u.Bin = p.Bin.Value;
         return gr;
      }

      // add mode: existing palettes whose colours change, and the existing blocks that change with them
      private static Dictionary<int, SlotChange> SlotChangesOf(StudioInput input, StudioExisting ex, GroupResult gr) {
         var output = new Dictionary<int, SlotChange>();
         foreach (var f in gr.Fixed) {
            if (!f.Usable || f.ReadOnly || f.Slot >= gr.Added.Count) continue;
            var changed = gr.Added[f.Slot].Where(a => f.Pal[a.idx] != a.color).Select(a => a.idx).ToList();
            var blocks = ex.BlocksUsing(f.Slot, changed);
            var (ob, ot) = f.Group == G.P ? input.Existing.Share.BlocksUsing(f.Slot, changed) : (0, 0);
            if (!f.Overwritten && blocks.Count == 0 && ob == 0) continue;
            output[f.Slot] = new SlotChange { Slot = f.Slot, Overwritten = f.Overwritten, ChangedIdx = changed, Blocks = blocks, OtherBlocks = ob, OtherTilesets = ot };
         }
         return output;
      }

      /// <summary> A palette slot as it will be after the import (add mode), else as it is in the ROM. </summary>
      public static int[] PalAfter(StudioInput input, StudioResult res, int slot) {
         var old = input.Existing?.Pal(slot);
         if (old == null) return null;
         if (res != null && res.Add && slot < input.Limits.TotalPals && slot < res.Groups[G.S].Pals.Count) return res.Groups[G.S].Pals[slot];
         return old;
      }

      public static StudioResult Run(StudioInput input) {
         var lim = input.Limits;
         var decisions = input.Decisions;
         var subsByImg = CollectSubs(decisions);
         var ovf = new Dictionary<int, bool>();   // imageId -> split
         var splitK = new Dictionary<int, (int n, int max)>(); // imageId -> palettes (and colours) chosen by the user
         foreach (var d in decisions) {
            if (d.Kind == DecisionKind.Overflow) ovf[d.ImageId] = d.Split;
            if (d.Kind == DecisionKind.PalSplit) splitK[d.ImageId] = (d.N, d.Max);
         }
         var res = new StudioResult { Add = input.AddActive, PerTile = input.PerTile };
         var utiles = res.UTiles;
         var ukey = new Dictionary<string, UTile>();
         var order = input.Images.Where(i => i.Target == G.P).Concat(input.Images.Where(i => i.Target == G.S)).ToList();
         if (res.Add) order = input.Images.ToList();
         foreach (var img in order) {
            var target = img.Target;
            var q = img.GetQuant();
            var px = q.Px;
            if (img.Skip.Count > 0) {   // blocks left out: no tiles, no colours
               px = (int[])px.Clone();
               foreach (var (bx, by) in img.Skip) for (int y = by * 16; y < by * 16 + 16 && y < q.H; y++) for (int x = bx * 16; x < bx * 16 + 16 && x < q.W; x++) px[y * q.W + x] = Transparent;
               q = new StudioImage.Quant(q.W, q.H, px);
            }
            if (subsByImg.TryGetValue(img.Id, out var sm) && sm.Count > 0) {
               px = (int[])px.Clone();
               for (int i = 0; i < px.Length; i++) if (sm.TryGetValue(px[i], out var t)) px[i] = t;
            }
            if (input.PerTile) { res.Imgs.Add(BuildImage(img, q, px, target, ovf, utiles, ukey)); continue; }
            // palettes per image: the image's own tiles, then how many palettes it takes
            var lu = new List<UTile>(); var lk = new Dictionary<string, UTile>();
            var im = BuildImage(img, q, px, target, ovf, lu, lk);
            var decided = splitK.TryGetValue(img.Id, out var want);
            var auto = !decided && input.AutoReduce && im.Ncol > Cap;
            if (auto) want = (1, Cap);
            var plan = PlanImage(img.Id, lu, null);
            plan.Colors = im.Ncol;   // counted before touching the tiles with more than 15 colours
            if ((decided || auto) && want.n == 1 && im.Ncol > want.max) {
               // one palette: the colours of the whole picture are reduced together, so no tile is left with more than 15
               var weight = new Dictionary<int, long>();
               foreach (var c in px) if (c != Transparent) weight[c] = weight.TryGetValue(c, out var n) ? n + 1 : 1;
               Merge(StudioReduce.Map(weight, want.max), px);
            } else if (decided && plan.Natural > want.n) {
               // tiles with more than 15 colours first (reduced or split in 2 layers, as decided), then the whole picture
               var px1 = px; var before = im; var splitTiles = ovf.TryGetValue(img.Id, out var sp) && sp;
               if (im.Overflow.Count > 0 && !splitTiles) {
                  px1 = (int[])px.Clone();
                  foreach (var cell in im.Overflow) { var r = ReduceTile(cell.Orig).px; for (int i = 0; i < 64; i++) px1[(cell.Ty * 8 + (i >> 3)) * q.W + cell.Tx * 8 + (i & 7)] = r[i]; }
               }
               var limited = PlanImage(img.Id, lu, want.n);
               Merge(limited.Merges.ToDictionary(m => m.from, m => m.to), px1);
               if (!splitTiles) foreach (var cell in before.Overflow) {   // still tiles to decide on
                  var c2 = im.Cells[cell.Ty * im.Tw + cell.Tx];
                  c2.Ov = cell.Ov; c2.Err = cell.Err; c2.Orig = cell.Orig; c2.Ncol = cell.Ncol; im.Overflow.Add(c2);
               }
            }
            void Merge(Dictionary<int, int> mm, int[] from) {
               var px2 = (int[])from.Clone();
               for (int i = 0; i < px2.Length; i++) if (px2[i] != Transparent && mm.TryGetValue(px2[i], out var t)) { px2[i] = t; plan.MergedPx++; }
               foreach (var (c, t) in mm) { plan.Merges.Add((c, t)); plan.MaxD = Math.Max(plan.MaxD, DE(c, t)); }
               lu = new List<UTile>(); lk = new Dictionary<string, UTile>();
               im = BuildImage(img, q, px2, target, ovf, lu, lk);
               plan.Parts = PlanImage(img.Id, lu, null).Parts;
            }
            plan.Decided = decided || auto; plan.Auto = auto; plan.Wanted = plan.Decided ? want.n : 0; plan.Max = plan.Decided && want.n == 1 ? want.max : Cap;
            foreach (var p in plan.Parts) p.Pin = img.PartSlot.TryGetValue(p.Index, out var ps) ? ps : -1;
            int off = utiles.Count;
            foreach (var u in lu) { u.Id += off; utiles.Add(u); }
            foreach (var cell in im.Seq) foreach (var part in cell.Parts) part.U += off;
            res.Plans[img.Id] = plan;
            res.Imgs.Add(im);
         }

         foreach (var im in res.Imgs) res.ById[im.Id] = im;

         // palettes: primary first, then secondary (which can reuse primary palettes)
         var firstKey = order.FirstOrDefault(i => i.Trans == TransMode.Color);
         res.TransColor = firstKey != null ? RgbToGba(firstKey.TransR, firstKey.TransG, firstKey.TransB) : 0x7C1F;
         if (res.Add) {
            // add mode: every palette lives in Groups[S] (bin = slot 0-12, then the "outside" ones); the primary group only holds tiles
            var tgt = input.Images.ToDictionary(i => i.Id, i => i.Target);
            res.Free = input.Existing.Without(ReplacedBlocks(input, res));
            GroupResult gra;
            if (!input.PerTile) {
               var parts = res.Imgs.SelectMany(im => res.Plans[im.Id].Parts).ToList();
               var psets = parts.Select(p => new ColorSet { Colors = p.Colors, Weight = p.Weight, Us = p.Us }).ToList();
               var groups = parts.Select(p => tgt.TryGetValue(p.ImageId, out var t) ? t : G.S).ToArray();
               var pins = parts.Select((p, i) => groups[i] == G.P ? (p.Pin >= 0 && p.Pin < lim.PrimaryPals ? p.Pin : -1) : (p.Pin >= lim.PrimaryPals && p.Pin < lim.TotalPals ? p.Pin : -1)).ToArray();
               gra = PackIntoExisting(input, res.Free, psets, res.TransColor, pins, groups);
               for (int i = 0; i < parts.Count; i++) {
                  parts[i].Bin = parts[i].Us.Count > 0 ? parts[i].Us[0].Bin : null;
                  parts[i].PinFailed = pins[i] >= 0 && gra.Assign[i] != pins[i];
               }
            } else {
               var setsP = MkSets(utiles.Where(u => u.Group == G.P)); var setsS = MkSets(utiles.Where(u => u.Group == G.S));
               gra = PackIntoExisting(input, res.Free, setsP.Concat(setsS).ToList(), res.TransColor, null, setsP.Select(_ => G.P).Concat(setsS.Select(_ => G.S)).ToArray());
            }
            gra.Used = utiles.Any(u => u.Group == G.S);
            res.Groups[G.S] = gra;
            res.Groups[G.P] = new GroupResult { Used = utiles.Any(u => u.Group == G.P) };
         }
         foreach (var g in res.Add ? Array.Empty<int>() : G.Both) {
            var us = utiles.Where(u => u.Group == g).ToList();
            if (!input.PerTile) {
               var parts = res.Imgs.Where(im => im.Img.Target == g).SelectMany(im => res.Plans[im.Id].Parts).ToList();
               res.Groups[g] = AssignParts(input, res, g, parts);
               res.Groups[g].Used = us.Count > 0;
               continue;
            }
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
         if (res.Add) res.SlotChanges = SlotChangesOf(input, res.Free, res.Groups[G.S]);   // (palettes are final here)

         // final 4bpp tiles, deduplicated across palettes too
         var fkey = new[] { new Dictionary<string, (TileRef r, int f)>(), new Dictionary<string, (TileRef r, int f)>() };
         var recycle = new[] { new List<int>(), new List<int>() };
         TileRef PushFinal(int g, byte[] arr, string key, BinRef bin) {
            var finals = res.Groups[g].Finals;
            int n = finals.Count;
            if (recycle[g].Count > 0) { n = recycle[g][0]; recycle[g].RemoveAt(0); finals[n] = new FinalTile { Data = arr, Bin = bin, Recycled = true }; }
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
            var ex = res.Free;
            var unusedOf = new[] { input.AddPrimary ? new HashSet<int>(ex.UnusedPrimaryTiles()) : new HashSet<int>(), new HashSet<int>(ex.Groups[G.S].UnusedTiles) };
            var unused = unusedOf[G.S];
            foreach (var g in G.Both) {
               var tiles = ex.TilesOf(g);
               foreach (var t in tiles) res.Groups[g].Finals.Add(new FinalTile { Data = t, Existing = true });
               var ks = Enumerable.Range(0, tiles.Length).ToList();
               ks = ks.OrderBy(k => unusedOf[g].Contains(k) ? 1 : 0).ThenBy(k => k).ToList();
               foreach (var k in ks) {
                  var c = Canon(tiles[k]);
                  if (!fkey[g].ContainsKey(c.key)) fkey[g][c.key] = (new TileRef(g, k), c.f);
               }
               res.Groups[g].ExTiles = tiles.Length;
            }
            // new tiles fill the tileset from the top: first the tiles no block uses, then at the end
            // (except free tiles the new graphics reuse as they are). The primary is full in FRLG: its new tiles always take free places.
            var reusedOf = new[] { new HashSet<int>(), new HashSet<int>() };
            foreach (var u in utiles) {
               var c = CanonFinal(u);
               if (fkey[G.P].TryGetValue(c.key, out var rp)) { reusedOf[G.P].Add(rp.r.N); continue; }
               if (u.Group == G.S && fkey[G.S].TryGetValue(c.key, out var rs)) reusedOf[G.S].Add(rs.r.N);
            }
            recycle[G.P] = unusedOf[G.P].Where(k => !reusedOf[G.P].Contains(k)).OrderBy(k => k).ToList();
            if (!decisions.Any(d => d.Kind == DecisionKind.KeepUnused)) recycle[G.S] = unused.Where(k => !reusedOf[G.S].Contains(k)).OrderBy(k => k).ToList();
         } else if (res.Groups[G.P].Used) {
            var z = new byte[64];
            PushFinal(G.P, z, Key(z), new BinRef(G.P, 0));   // tile 0 stays empty
         }
         foreach (var im in res.Imgs) foreach (var cell in im.Seq) foreach (var part in cell.Parts) {
            var u = utiles[part.U];
            if (u.Final == null) {
               var c = CanonFinal(u);
               (TileRef r, int f) found;
               // a secondary tile can reuse a primary tile (in add mode only one that was already there: the primary may be copied for this map only)
               if (u.Group == G.S && fkey[G.P].TryGetValue(c.key, out var rp) && (!res.Add || res.Groups[G.P].Finals[rp.r.N].Existing)) found = rp;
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

      /// <summary> Can the graphics of this tileset have that existing block as a background? </summary>
      public static bool CanUseExisting(StudioInput input, BgRef r, int target) {
         if (input.Existing == null) return false;
         if (!input.AddActive) {   // new tileset: only the primary, when it stays as it is
            if (r.Group != G.P || input.Images.Any(i => i.Target == G.P)) return false;
         } else if (r.Group == G.S && target == G.P) return false;   // a secondary block doesn't exist in the other maps
         var blocks = input.Existing.Groups[r.Group].Blocks;
         if (r.Slot < 0 || r.Slot >= blocks.Count || blocks[r.Slot].Empty) return false;
         return input.AddActive || ExBgWords(input.Existing, r).All(w => (w & 0x3FF) < input.Limits.PrimaryTiles && (w >> 12) < input.Limits.PrimaryPals);
      }

      /// <summary> The layer of an existing block that has the drawing: normally the lower one for a background, the upper one for something to put on top. </summary>
      public static int[] ExBgWords(StudioExisting ex, BgRef r) {
         var words = ex.Groups[r.Group].Blocks[r.Slot].Words;
         bool Blank(int first) => Enumerable.Range(first, 4).All(k => ex.Tile(words[k] & 0x3FF) is not byte[] t || t.All(p => p == 0));
         var off = r.Top ? (Blank(4) ? 0 : 4) : (Blank(0) ? 4 : 0);
         return words.Skip(off).Take(4).ToArray();
      }

      // background: a block of an image, or an existing block of the blockset (entries copied as they are)
      private static Entry[] BgOf(StudioInput input, StudioResult res, StudioImage img) {
         var r = img.Bg; if (r == null) return null;
         if (r.Existing) {
            if (!CanUseExisting(input, r, img.Target)) return null;
            return ExBgWords(input.Existing, r).Select(w => new Entry { Raw = w }).ToArray();
         }
         if (!res.ById.TryGetValue(r.ImageId, out var b)) return null;
         var imgTarget = img.Target;
         var bTarget = b.Img.Target;
         if (!(bTarget == G.P || bTarget == imgTarget) || r.Bx >= b.Tw / 2 || r.By >= b.Th / 2) return null;
         return BlockCells(b, r.Bx, r.By).Select(c => EntryOf(c.Parts.FirstOrDefault())).ToArray();
      }

      /// <summary> A block of the picture that will exist in the blockset: not left out, and with something to draw. </summary>
      private static bool IsExported(StudioImage img, Cell[] cells, int bx, int by, bool hasBg) =>
         !img.Skip.Contains((bx, by)) && (cells.Any(c => !c.Empty) || (hasBg && img.Bg?.Top != true));

      /// <summary> Add mode: existing blocks the user chose to replace. The ones used as a background are left out (the new blocks draw with their tiles). </summary>
      private static HashSet<(int g, int b)> ReplacedBlocks(StudioInput input, StudioResult res) {
         var set = new HashSet<(int g, int b)>();
         var ex = input.Existing; var lim = input.Limits;
         foreach (var im in res.Imgs) {
            var img = im.Img; int g = img.Target, bw = im.Tw / 2, bh = im.Th / 2;
            bool hasBg = BgOf(input, res, img) != null;
            void Take(int bx, int by, int slot) {
               if (slot < 0 || slot >= ex.Groups[g].Blocks.Count || ex.Groups[g].Blocks[slot].Empty) return;
               if (IsExported(img, BlockCells(im, bx, by), bx, by, hasBg)) set.Add((g, slot));
            }
            if (input.PlaceMode == PlaceMode.Manual) {
               foreach (var ((bx, by), slot) in img.Manual) if (bx < bw && by < bh && slot < lim.MaxBlocks(g)) Take(bx, by, slot);
            } else if (input.PlaceMode == PlaceMode.Rect && img.Place != null && img.Place.Overwrite && img.Place.Slot % 8 + bw <= 8) {
               for (int by = 0; by < bh; by++) for (int bx = 0; bx < bw; bx++) Take(bx, by, img.Place.Slot + by * 8 + bx);
            }
         }
         foreach (var img in input.Images) if (img.Bg != null && img.Bg.Existing) set.Remove((img.Bg.Group, img.Bg.Slot));
         return set;
      }

      private static BlocksResult BuildBlocks(StudioInput input, StudioResult res) {
         var lim = input.Limits;
         bool add = res.Add, shape = input.ShapeLayout && !add;
         var output = new BlocksResult();
         var keys = new[] { new Dictionary<string, TileRef>(), new Dictionary<string, TileRef>() };
         var E4 = new[] { Entry.Empty, Entry.Empty, Entry.Empty, Entry.Empty };
         var emptyBlock = new BlockContent { Entries = E4.Concat(E4).ToArray(), Words = new int[8], Attr = 0, Empty = true };
         foreach (var g in G.Both) foreach (var im in res.Imgs.Where(i => i.Img.Target == g)) {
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
                  if (!IsExported(im.Img, cells, bx, by, bg != null)) { if (shape) output.Out[g].Add(emptyBlock); continue; }
                  Entry[] P0() => cells.Select(c => EntryOf(c.Parts.Count > 0 ? c.Parts[0] : null)).ToArray();
                  Entry[] P1() => cells.Select(c => EntryOf(c.Parts.Count > 1 ? c.Parts[1] : null)).ToArray();
                  Entry[] bottom, top; uint attr = 0; string conflict = null; bool usesBg = false;
                  if (hasSplit) { bottom = P0(); top = P1(); attr = lim.CoveredAttr; if (mode == BlockMode.Top) conflict = "top"; else if (bg != null && (hasTr || im.Img.Bg.Top)) conflict = "bg"; }
                  else if (bg != null && im.Img.Bg.Top) { bottom = P0(); top = bg; attr = mode == BlockMode.Top ? 0 : lim.CoveredAttr; usesBg = true; }   // something put over the picture
                  else if (bg != null && hasTr) { bottom = bg; top = P0(); attr = mode == BlockMode.Top ? 0 : lim.CoveredAttr; usesBg = true; }
                  else if (mode == BlockMode.Top) { bottom = bg ?? E4; top = P0(); usesBg = bg != null; }
                  else { bottom = P0(); top = E4; }
                  if (top.All(e => e.IsBlank)) attr = 0;   // empty top layer: the type doesn't matter, so duplicates merge
                  var entries = bottom.Concat(top).ToArray();
                  var content = new BlockContent { Entries = entries, Words = entries.Select(e => EncEntry(input, e)).ToArray(), Attr = attr, From = (im.Id, bx, by) };
                  if (conflict != null) im.Conflicts++;
                  if (add) { im.Blocks[by * bw + bx] = new BlockSlot { Content = content, Mode = mode, Attr = attr, Conflict = conflict, UsesBg = usesBg }; continue; }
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
         if (add) foreach (var g in G.Both) output.Places[g] = PlaceBlocks(input, res.Imgs.Where(i => i.Img.Target == g).ToList(), g);
         return output;
      }

      /// <summary> Is this place of the blockset taken? Primary: also if it draws nothing but some map of the ones sharing it places it. </summary>
      public static bool IsOccupied(StudioExisting ex, int g, int s) => g == G.P ? !ex.PrimaryBlockFree(s) : s < ex.Groups[g].Blocks.Count && !ex.Groups[g].Blocks[s].Empty;

      // add mode: which slot of the blockset (primary or secondary) gets each new block
      private static Placement PlaceBlocks(StudioInput input, List<ImgResult> imgs, int g) {
         var ex = input.Existing;
         var exB = ex.Groups[g].Blocks;
         int N = exB.Count, MAX = input.Limits.MaxBlocks(g);
         // primary: free only if it draws nothing and no map of the ones sharing it places it
         bool Occupied(int s) => IsOccupied(ex, g, s);
         var pl = new Placement { N = N, Group = g };
         var keys = new Dictionary<string, int>();
         var rest = new List<(ImgResult im, int i)>();   // block by block: the ones without a place yet
         foreach (var im in imgs) {
            var list = new List<int>();
            for (int i = 0; i < im.Blocks.Length; i++) if (im.Blocks[i] != null) list.Add(i);
            im.Anchor = null;
            if (list.Count == 0) continue;
            if (input.PlaceMode == PlaceMode.Manual) {   // block by block: every slot was chosen by the user, taken ones included
               foreach (var i in list) {
                  if (!im.Img.Manual.TryGetValue((i % im.Bw, i / im.Bw), out var s)) { rest.Add((im, i)); continue; }
                  if (s < 0 || s >= MAX) { pl.Conflicts.Add(new PlaceConflict(im, i, s, "fuori", null)); continue; }
                  var key = im.Blocks[i].Content.Key;
                  if (pl.Taken.TryGetValue(s, out var other)) {
                     if (other.im.Blocks[other.i].Content.Key == key) im.Blocks[i].Ref = new TileRef(g, s);   // two equal blocks can share a place
                     else pl.Conflicts.Add(new PlaceConflict(im, i, s, "altro", other.im));
                     continue;
                  }
                  pl.Taken[s] = (im, i); im.Blocks[i].Ref = new TileRef(g, s); keys.TryAdd(key, s);
               }
               continue;
            }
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
                  pl.Taken[s] = (im, i); b.Ref = new TileRef(g, s);
               }
            } else {
               int miss = 0;
               foreach (var i in list) {
                  var b = im.Blocks[i]; var key = b.Content.Key;
                  if (keys.TryGetValue(key, out var known)) { b.Ref = new TileRef(g, known); continue; }
                  int s = 0;
                  while (s < MAX && (pl.Taken.ContainsKey(s) || Occupied(s))) s++;
                  if (s >= MAX) { miss++; continue; }
                  pl.Taken[s] = (im, i); keys[key] = s; b.Ref = new TileRef(g, s);
               }
               if (miss > 0) pl.Unplaced.Add(new Unplaced(im, miss, "spazio"));
            }
         }
         foreach (var group in rest.GroupBy(x => x.im)) {   // a block equal to one already placed needs no place of its own
            int left = 0;
            foreach (var (im, i) in group) if (keys.TryGetValue(im.Blocks[i].Content.Key, out var s)) im.Blocks[i].Ref = new TileRef(g, s); else left++;
            if (left > 0) pl.Unplaced.Add(new Unplaced(group.Key, left, "mano"));
         }
         pl.Overwrite = pl.Taken.Keys.Count(Occupied);
         pl.Added = pl.Taken.Count - pl.Overwrite;
         return pl;
      }

      // ---------------------------------------------------------------- stats
      /// <summary> Add mode: palettes left outside the existing ones (both tilesets). </summary>
      public static int TotalOver(StudioResult res) => res.Add ? res.Groups[G.S].Extra : G.Both.Sum(g => res.Groups[g].Bins.Count);
      /// <summary> Tileset an "outside" bin (add mode) belongs to. </summary>
      public static int ExtraGroupOf(StudioInput input, StudioResult res, int b) {
         var i = b - input.Limits.TotalPals; var eg = res.Groups[G.S].ExtraGroup;
         return i >= 0 && i < eg.Count ? eg[i] : G.S;
      }
      public static GroupStats Stats(StudioInput input, StudioResult res, int g) {
         var gr = res.Groups[g];
         if (res.Add) {   // per tileset: its new tiles and blocks, the new colours in its palette slots, its "outside" palettes
            var gs = res.Groups[G.S];
            var pl = res.Blocks?.Places[g];
            int a = input.Limits.FirstSlot(g), b = a + input.Limits.MaxPals(g);
            var extra = gs.ExtraGroup.Count(x => x == g);
            var changes = res.SlotChanges.Values.Where(c => c.Slot >= a && c.Slot < b).ToList();
            return new GroupStats {
               Tiles = gr.Finals.Count(f => f != null && !f.Existing), Pals = extra, Colors = Enumerable.Range(a, b - a).Where(s => s < gs.Added.Count).Sum(s => gs.Added[s].Count),
               Blocks = pl?.Added ?? 0, Recycled = gr.Finals.Count(f => f != null && f.Recycled), Overwrite = pl?.Overwrite ?? 0,
               UnplacedBlocks = pl?.Unplaced.Sum(u => u.N) ?? 0, Conflicts = pl?.Conflicts.Count ?? 0, Over = extra,
               ChangedBlocks = changes.SelectMany(c => c.Blocks).Distinct().Count() + changes.Sum(c => c.OtherBlocks),
            };
         }
         var maxP = input.Limits.MaxPals(g);
         return new GroupStats {
            Tiles = gr.Finals.Count - gr.ExTiles, Pals = gr.Bins.Count(b => b.Length > 0), Over = gr.Bins.Skip(maxP).Count(b => b.Length > 0),
            Colors = gr.Bins.Sum(b => b.Length), Blocks = res.Blocks.Out[g].Count,
         };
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

      public static void DrawExWord(StudioExisting ex, int[] d, int W, int tx, int ty, int w, Func<int, int[]> palOf = null) {
         var t = ex.Tile(w & 0x3FF); var pal = palOf != null ? palOf(w >> 12) : ex.Pal(w >> 12);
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
      public static void DrawExBlock(StudioExisting ex, int[] d, int W, int ox, int oy, int[] words, Func<int, int[]> palOf = null) {
         for (int i = 0; i < 8; i++) DrawExWord(ex, d, W, ox + ((i & 1) << 3), oy + ((i & 2) << 2), words[i], palOf);
      }

      public static void DrawBlock(StudioInput input, StudioResult res, int[] d, int W, int ox, int oy, BlockContent blk) {
         for (int i = 0; i < 8; i++) {
            var e = blk.Entries[i];
            int tx = ox + ((i & 1) << 3), ty = oy + ((i & 2) << 2);
            if (e.Raw != null) { DrawExWord(input.Existing, d, W, tx, ty, e.Raw.Value, res.Add ? s => PalAfter(input, res, s) : null); continue; }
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
