using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy Tileset Studio: suggestions (port of computeSuggestions). The tool never decides alone:
// every trade-off becomes a card the user accepts or ignores.
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public record SubsStats(double MaxD, int Px, double Pct, double Avg, List<int> Imgs);

   public class Suggestion {
      public string Kind;   // overflow, blockConflict, recycle, topFill, placeOver, placeBad, noSpace, fit, nearEx, near, save
      public int Group;
      public int ImageId;
      public int K;
      public List<ColorSub> Subs;
      public GroupStats Before, After;
      public StudioResult Res2;
      public SubsStats St;
      // overflow
      public int N, MaxCols;
      public GroupStats Reduce, Split;
      public double ReduceErr, SplitErr;
      public Cell Worst;
      // blockConflict
      public int Top, Bg;
      // recycle / topFill
      public int Need, Unused, First, Last, AtEnd;
      // placement
      public List<int> Slots;
      public int W, H;
      public int OtherImageId = -1;

      public string Sig => Kind + ":" + Group + ":" + ImageId + ":" + string.Join(".", Slots ?? new List<int>()) + ":" +
         string.Join("|", (Subs ?? new List<ColorSub>()).Select(x => x.ImageId + "." + x.From + "." + x.To).OrderBy(x => x, StringComparer.Ordinal));
   }

   public static class StudioSuggestions {
      public static SubsStats Stats(StudioResult res, List<ColorSub> subs) {
         double maxD = 0, wsum = 0; int px = 0, tot = 0;
         var byImg = new Dictionary<int, Dictionary<int, int>>();
         var imgs = new List<int>();
         foreach (var s in subs) {
            if (!byImg.TryGetValue(s.ImageId, out var m)) { byImg[s.ImageId] = m = new(); imgs.Add(s.ImageId); }
            m[s.From] = s.To; maxD = Math.Max(maxD, DE(s.From, s.To));
         }
         foreach (var (id, m) in byImg) {
            if (!res.ById.TryGetValue(id, out var im)) continue;
            foreach (var c in im.Px) {
               if (c == Transparent) continue;
               tot++;
               if (m.TryGetValue(c, out var t)) { px++; wsum += DE(c, t); }
            }
         }
         return new SubsStats(maxD, px, tot > 0 ? px * 100.0 / tot : 0, px > 0 ? wsum / px : 0, imgs);
      }

      private class Target { public int I; public HashSet<int> Set; public int Cap; }

      // distribute colour sets into bins (cap = max colours); colours that don't fit map to the closest one
      private static List<ColorSub> DistributeSets(List<ColorSet> members, List<Target> others) {
         var votes = new Dictionary<(int id, int from), Dictionary<int, long>>();
         foreach (var s in members) {
            var w = new Dictionary<int, long>();
            var per = new List<(UTile u, Dictionary<int, int> uc)>();
            foreach (var u in s.Us) {
               var uc = CountColors(u.Px); per.Add((u, uc));
               foreach (var (c, n) in uc) w[c] = (w.TryGetValue(c, out var v) ? v : 0) + (long)n * u.Occ;
            }
            (Target o, List<int> add, List<(int from, int to)> map, double cost, double maxD)? best = null;
            foreach (var o in others) {
               var missing = s.Colors.Where(c => !o.Set.Contains(c)).ToList();
               var free = Math.Max(o.Cap - o.Set.Count, 0);
               List<int> add; var map = new List<(int, int)>(); double cost = 0, maxD = 0;
               if (missing.Count <= free) add = missing;
               else {
                  if (o.Set.Count == 0 && free == 0) continue;
                  (double, int) Nearest(int c, IEnumerable<int> pal) { double bd = double.PositiveInfinity; int bt = c; foreach (var x in pal) { var d = DE(c, x); if (d < bd) { bd = d; bt = x; } } return (bd, bt); }
                  var ranked = missing.Select(c => (c, score: Nearest(c, o.Set).Item1 * (w.TryGetValue(c, out var wc) ? wc : 1))).OrderByDescending(r => r.score).ToList();
                  add = ranked.Take(free).Select(r => r.c).ToList();
                  var pal = new HashSet<int>(o.Set); foreach (var c in add) pal.Add(c);
                  if (pal.Count == 0) continue;
                  foreach (var r in ranked.Skip(free)) {
                     var (bd, bt) = Nearest(r.c, pal);
                     map.Add((r.c, bt)); cost += bd * (w.TryGetValue(r.c, out var wc) ? wc : 1); maxD = Math.Max(maxD, bd);
                  }
               }
               if (best == null || cost < best.Value.cost || (cost == best.Value.cost && maxD < best.Value.maxD)) best = (o, add, map, cost, maxD);
            }
            if (best == null) continue;
            foreach (var c in best.Value.add) best.Value.o.Set.Add(c);
            foreach (var (from, to) in best.Value.map) foreach (var (u, uc) in per) {
               if (!uc.TryGetValue(from, out var n) || n == 0) continue;
               foreach (var (id, occ) in u.Imgs) {
                  if (!votes.TryGetValue((id, from), out var v)) votes[(id, from)] = v = new();
                  v[to] = (v.TryGetValue(to, out var x) ? x : 0) + (long)n * occ;
               }
            }
         }
         var subs = new List<ColorSub>();
         foreach (var (key, v) in votes) {
            int bt = 0; long bw = -1;
            foreach (var (to, wt) in v) if (wt > bw) { bw = wt; bt = to; }
            subs.Add(new ColorSub(key.id, key.from, bt));
         }
         return subs;
      }

      // try to empty palette k of group g by moving its tiles into the others, adapting the missing colours
      private static List<ColorSub> SimulateEliminate(StudioResult res, int g, int k) {
         var gr = res.Groups[g];
         if (gr.Bins.Count < 2) return null;
         var others = gr.Bins.Select((b, i) => new Target { I = i, Set = new HashSet<int>(b), Cap = Cap }).Where(o => o.I != k).ToList();
         var members = gr.Sets.Where((s, i) => gr.Assign[i] == k).OrderByDescending(s => s.Colors.Length).ToList();
         return DistributeSets(members, others);
      }

      // add mode: fit the tiles left outside into the existing palettes, adapting colours that find no room
      private static List<ColorSub> SimulateInto(StudioResult res) {
         var gr = res.Groups[G.S];
         var targets = new List<Target>();
         for (int b = 0; b < gr.Fixed.Count; b++) {
            var f = gr.Fixed[b];
            if (!f.Usable) continue;
            var set = new HashSet<int>(gr.PalMap[b].Keys);
            var claimed = f.ReadOnly ? 0 : gr.PalMap[b].Values.Count(i => !f.UsedIdx.Contains(i));
            targets.Add(new Target { I = b, Set = set, Cap = set.Count + (f.ReadOnly ? 0 : Math.Max(0, 15 - f.UsedIdx.Count - claimed)) });
         }
         return DistributeSets(gr.UnplacedSets.OrderByDescending(s => s.Colors.Length).ToList(), targets);
      }

      private static List<ColorSub> NearDupSubs(StudioInput input, StudioResult res, int g, double thr = 3) {
         var counts = new Dictionary<int, int>(); var where = new Dictionary<int, HashSet<int>>();
         foreach (var im in res.Imgs) {
            if ((res.Add ? G.S : im.Img.Target) != g) continue;
            foreach (var c in im.Px) {
               if (c == Transparent) continue;
               counts[c] = counts.TryGetValue(c, out var n) ? n + 1 : 1;
               if (!where.TryGetValue(c, out var set)) where[c] = set = new();
               set.Add(im.Id);
            }
         }
         var cols = counts.Keys.ToList();
         if (cols.Count > 1200) return new();
         var pairs = new List<(int a, int b, double d)>();
         for (int i = 0; i < cols.Count; i++) for (int j = i + 1; j < cols.Count; j++) { var d = DE(cols[i], cols[j]); if (d < thr) pairs.Add((cols[i], cols[j], d)); }
         pairs.Sort((x, y) => x.d.CompareTo(y.d));
         var par = cols.ToDictionary(c => c, c => c);
         var cw = new Dictionary<int, int>(counts);
         var mem = cols.ToDictionary(c => c, c => new List<int> { c });
         int Find(int c) { while (par[c] != c) c = par[c]; return c; }
         foreach (var (a, b, _) in pairs) {
            int ra = Find(a), rb = Find(b);
            if (ra == rb) continue;
            var (keep, drop) = cw[ra] >= cw[rb] ? (ra, rb) : (rb, ra);
            if (mem[drop].Any(c => DE(c, keep) >= thr)) continue;   // no colour may move further than the threshold
            par[drop] = keep; cw[keep] += cw[drop]; mem[keep].AddRange(mem[drop]);
         }
         var subs = new List<ColorSub>();
         foreach (var c in cols) { var r = Find(c); if (r != c) foreach (var id in where[c]) subs.Add(new ColorSub(id, c, r)); }
         return subs;
      }

      // new colours almost equal (dE < 3) to colours already in the palettes: using them costs no free index
      private static List<ColorSub> NearExistingSubs(StudioResult res, double thr = 3) {
         var gr = res.Groups[G.S];
         var avail = new HashSet<int>();
         foreach (var f in gr.Fixed) {
            if (!f.Usable) continue;
            if (f.ReadOnly) foreach (var c in f.Colors) avail.Add(c);
            else foreach (var i in f.UsedIdx) avail.Add(f.Pal[i]);
         }
         var av = avail.ToList(); var subs = new List<ColorSub>();
         foreach (var im in res.Imgs) {
            var seen = new HashSet<int>();
            foreach (var c in im.Px) {
               if (c == Transparent || avail.Contains(c) || !seen.Add(c)) continue;
               double bd = double.PositiveInfinity; int bt = 0;
               foreach (var x in av) { var d = DE(c, x); if (d < bd) { bd = d; bt = x; } }
               if (bd < thr) subs.Add(new ColorSub(im.Id, c, bt));
            }
         }
         return subs;
      }

      private static StudioResult RunWith(StudioInput input, Decision extra) => StudioEngine.Run(input.With(input.Decisions.Append(extra)));

      public static List<Suggestion> Compute(StudioInput input, StudioResult res, CancellationToken cancel) {
         var output = new List<Suggestion>();
         var lim = input.Limits;
         var decided = new HashSet<int>(input.Decisions.Where(d => d.Kind == DecisionKind.Overflow).Select(d => d.ImageId));
         // 1) tiles with more than 15 colours
         foreach (var im in res.Imgs) {
            if (im.Overflow.Count == 0 || decided.Contains(im.Id)) continue;
            cancel.ThrowIfCancellationRequested();
            var resSplit = RunWith(input, new Decision { Kind = DecisionKind.Overflow, ImageId = im.Id, Split = true });
            var g = res.Add ? G.S : im.Img.Target;
            var worst = im.Overflow.Aggregate((w, c) => c.Err > w.Err ? c : w);
            var splitErr = resSplit.ById[im.Id].Overflow.Select(c => c.Err).DefaultIfEmpty(0).Max();
            output.Add(new Suggestion {
               Kind = "overflow", ImageId = im.Id, Group = g, N = im.Overflow.Count, MaxCols = im.Overflow.Max(c => c.Ncol),
               Reduce = StudioEngine.Stats(input, res, g), ReduceErr = worst.Err, Split = StudioEngine.Stats(input, resSplit, g), SplitErr = splitErr, Worst = worst,
            });
         }
         // 1b) blocks that would need 3 layers (split tiles + background or "over the player")
         foreach (var im in res.Imgs) {
            if (im.Conflicts == 0) continue;
            output.Add(new Suggestion {
               Kind = "blockConflict", ImageId = im.Id, Group = res.Add ? G.S : im.Img.Target, N = im.Conflicts,
               Top = im.Blocks.Count(b => b != null && b.Conflict == "top"), Bg = im.Blocks.Count(b => b != null && b.Conflict == "bg"),
            });
         }
         if (res.Add) { AddSuggestions(input, res, output, cancel); return output; }
         // 2) almost identical colours  3) save one palette
         foreach (var g in G.Both) {
            var gr = res.Groups[g];
            if (gr.Bins.Count == 0) continue;
            var before = StudioEngine.Stats(input, res, g);
            cancel.ThrowIfCancellationRequested();
            var nd = NearDupSubs(input, res, g);
            if (nd.Count > 0) {
               var r2 = RunWith(input, new Decision { Kind = DecisionKind.Sub, Subs = nd });
               var after = StudioEngine.Stats(input, r2, g);
               var tight = before.Pals > lim.MaxPals(g) || before.Colors > lim.MaxPals(g) * Cap - 8;
               if (after.Pals < before.Pals || (tight && after.Colors < before.Colors))
                  output.Add(new Suggestion { Kind = "near", Group = g, Subs = nd, Before = before, After = after, Res2 = r2, St = Stats(res, nd) });
            }
            var cands = new List<Suggestion>();
            var order = Enumerable.Range(0, gr.Bins.Count).OrderBy(i => gr.Bins[i].Length).ThenBy(i => i).Take(8);
            foreach (var k in order) {
               cancel.ThrowIfCancellationRequested();
               var subs = SimulateEliminate(res, g, k);
               if (subs == null || subs.Count == 0) continue;
               var r2 = RunWith(input, new Decision { Kind = DecisionKind.Sub, Subs = subs });
               var after = StudioEngine.Stats(input, r2, g);
               var otherG = g == G.P ? G.S : G.P;
               if (after.Pals < before.Pals && StudioEngine.Stats(input, r2, otherG).Pals <= StudioEngine.Stats(input, res, otherG).Pals)
                  cands.Add(new Suggestion { Kind = "save", Group = g, K = k, Subs = subs, Before = before, After = after, Res2 = r2, St = Stats(res, subs) });
            }
            var seen = new HashSet<string>();
            foreach (var c in cands.OrderBy(c => c.St.Avg * c.St.Px)) {
               if (!seen.Add(c.Sig)) continue;
               output.Add(c);
               if (seen.Count >= 2) break;
            }
         }
         return output;
      }

      private static void AddSuggestions(StudioInput input, StudioResult res, List<Suggestion> output, CancellationToken cancel) {
         var gr = res.Groups[G.S];
         var st = StudioEngine.Stats(input, res, G.S);
         // a) graphics that don't fit the existing palettes
         if (gr.Extra > 0) {
            cancel.ThrowIfCancellationRequested();
            var subs = SimulateInto(res);
            if (subs.Count > 0) {
               var r2 = RunWith(input, new Decision { Kind = DecisionKind.Sub, Subs = subs });
               var a2 = StudioEngine.Stats(input, r2, G.S);
               if (a2.Pals < st.Pals) output.Add(new Suggestion { Kind = "fit", Group = G.S, Subs = subs, Before = st, After = a2, Res2 = r2, St = Stats(res, subs) });
            }
         }
         // b) new colours almost identical to colours already in the palettes
         cancel.ThrowIfCancellationRequested();
         var ne = NearExistingSubs(res);
         if (ne.Count > 0) {
            var r2 = RunWith(input, new Decision { Kind = DecisionKind.Sub, Subs = ne });
            var a2 = StudioEngine.Stats(input, r2, G.S);
            if (a2.Pals < st.Pals || a2.Colors < st.Colors) output.Add(new Suggestion { Kind = "nearEx", Group = G.S, Subs = ne, Before = st, After = a2, Res2 = r2, St = Stats(res, ne) });
         }
         // c) new tiles in the free places of the tileset (tiles no block uses): from the top by default
         var exT = input.Existing.TilesS.Length;
         var unused = input.Existing.Groups[G.S].UnusedTiles.Count;
         var over = exT + st.Tiles - st.Recycled - input.Limits.SecondaryTiles;
         var keep = input.Decisions.Any(d => d.Kind == DecisionKind.KeepUnused);
         if (keep && over > 0 && unused > 0) output.Add(new Suggestion { Kind = "recycle", Group = G.S, Need = over, Unused = unused });
         if (!keep && st.Recycled > 0) {
            var ks = gr.Finals.Select((f, k) => f != null && f.Recycled ? k : -1).Where(k => k >= 0).ToList();
            output.Add(new Suggestion { Kind = "topFill", Group = G.S, N = st.Recycled, First = ks[0], Last = ks[^1], AtEnd = exT + st.Tiles - input.Limits.SecondaryTiles });
         }
         // d) block placement
         var pl = res.Blocks.Place;
         foreach (var im in res.Imgs) {
            var cs = pl.Conflicts.Where(c => c.Im.Id == im.Id).ToList();
            var ex = cs.Where(c => c.Kind == "esistente").ToList();
            var oth = cs.Where(c => c.Kind != "esistente").ToList();
            if (ex.Count > 0) output.Add(new Suggestion { Kind = "placeOver", ImageId = im.Id, Group = G.S, Slots = ex.Select(c => c.Slot).ToList() });
            if (oth.Count > 0) output.Add(new Suggestion { Kind = "placeBad", ImageId = im.Id, Group = G.S, N = oth.Count, OtherImageId = oth.FirstOrDefault(c => c.Other != null)?.Other.Id ?? -1 });
            var un = pl.Unplaced.FirstOrDefault(u => u.Im.Id == im.Id);
            if (un != null) output.Add(new Suggestion { Kind = "noSpace", ImageId = im.Id, Group = G.S, N = un.N, W = im.Bw, H = im.Bh });
         }
      }
   }
}
