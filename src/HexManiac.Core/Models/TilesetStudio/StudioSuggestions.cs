using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy Tileset Studio: suggestions (port of computeSuggestions). The tool never decides alone:
// every trade-off becomes a card the user accepts or ignores.
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public record SubsStats(double MaxD, int Px, double Pct, double Avg, List<int> Imgs);

   /// <summary> One way to spread an image over palettes: k palettes, merging colours if needed. </summary>
   public class SplitOpt {
      public int K;
      public bool Lossless;
      public StudioResult Res;
      public double MaxD, Pct;
      public int Px;
      public GroupStats St;
   }

   /// <summary> Overwriting one palette of the secondary so that a part of an image fits there. </summary>
   public class OverCand {
      public int Slot;
      public StudioResult Res;
      public StudioInput Input;
      public int Blocks;        // existing blocks that change colour
      public int Same;          // colours of the part already in that palette
      public int Extra;         // parts still outside the palettes after this choice
      public bool AlreadyOver;
   }

   public class Suggestion {
      public string Kind;   // imgSplit, autoReduced, overflow, blockConflict, recycle, topFill, placeOver, placeBad, noSpace, toPlace, replaced, fit, nearEx, near, save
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
      // imgSplit / noRoom
      public List<SplitOpt> SplitOpts;
      public List<OverCand> OverCands;
      public int Pinned = -1;
      public SplitOpt Fewer;     // noRoom: the same image in one palette less
      public int SlotsNeeded;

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
      // (primary graphics only into primary palettes; secondary graphics into secondary ones, or primary ones as they are)
      private static List<ColorSub> SimulateInto(StudioResult res) {
         var gr = res.Groups[G.S];
         var subs = new List<ColorSub>();
         foreach (var g in G.Both) {
            var members = gr.UnplacedSets.Where((_, i) => (i < gr.UnplacedGroups.Count ? gr.UnplacedGroups[i] : G.S) == g).OrderByDescending(s => s.Colors.Length).ToList();
            if (members.Count == 0) continue;
            var targets = new List<Target>();
            for (int b = 0; b < gr.Fixed.Count; b++) {
               var f = gr.Fixed[b];
               if (!f.Usable) continue;
               if (g == G.P && (f.Group != G.P || f.ReadOnly)) continue;
               var primaryAsIs = g == G.S && f.Group == G.P && !f.ReadOnly;   // secondary graphics in a writable primary palette: only its old colours
               if (primaryAsIs && f.Overwritten) continue;
               HashSet<int> set; int cap;
               if (f.ReadOnly) { set = new HashSet<int>(gr.PalMap[b].Keys); cap = set.Count; }
               else if (primaryAsIs) { set = new HashSet<int>(f.Original); cap = set.Count; }
               else {
                  set = new HashSet<int>(gr.PalMap[b].Keys);
                  var claimed = gr.PalMap[b].Values.Count(i => !f.UsedIdx.Contains(i));
                  cap = f.Overwritten ? 15 : set.Count + Math.Max(0, 15 - f.UsedIdx.Count - claimed);
               }
               targets.Add(new Target { I = b, Set = set, Cap = cap });
            }
            subs.AddRange(DistributeSets(members, targets));
         }
         return subs;
      }

      private static List<ColorSub> NearDupSubs(StudioInput input, StudioResult res, int g, double thr = 3) {
         var counts = new Dictionary<int, int>(); var where = new Dictionary<int, HashSet<int>>();
         foreach (var im in res.Imgs) {
            if (im.Img.Target != g) continue;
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
      // (a primary image can only use primary palettes)
      private static List<ColorSub> NearExistingSubs(StudioResult res, double thr = 3) {
         var gr = res.Groups[G.S];
         var availOf = new[] { new HashSet<int>(), new HashSet<int>() };
         foreach (var f in gr.Fixed) {
            if (!f.Usable) continue;
            var cols = f.ReadOnly ? f.Colors : f.Overwritten ? new List<int>() : f.UsedIdx.Select(i => f.Pal[i]).ToList();
            foreach (var c in cols) { availOf[G.S].Add(c); if (f.Group == G.P) availOf[G.P].Add(c); }
         }
         var subs = new List<ColorSub>();
         foreach (var im in res.Imgs) {
            var avail = availOf[im.Img.Target == G.P ? G.P : G.S]; var av = avail.ToList();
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
         // 0) images with more colours than one palette holds: split them or reduce the colours?
         if (!input.PerTile) {
            foreach (var im in res.Imgs) {
               if (!res.Plans.TryGetValue(im.Id, out var plan) || plan.Decided || plan.Natural <= 1) continue;
               cancel.ThrowIfCancellationRequested();
               var g = im.Img.Target;
               var opts = new List<SplitOpt> { new() { K = plan.Natural, Lossless = true, Res = res, St = StudioEngine.Stats(input, res, g) } };
               var tot = im.Px.Count(c => c != Transparent);
               foreach (var k in plan.Natural > 2 ? new[] { 2, 1 } : new[] { 1 }) {
                  cancel.ThrowIfCancellationRequested();
                  var r2 = RunWith(input, new Decision { Kind = DecisionKind.PalSplit, ImageId = im.Id, N = k });
                  var p2 = r2.Plans[im.Id];
                  opts.Add(new SplitOpt { K = k, Res = r2, MaxD = p2.MaxD, Px = p2.MergedPx, Pct = tot > 0 ? p2.MergedPx * 100.0 / tot : 0, St = StudioEngine.Stats(input, r2, g) });
               }
               output.Add(new Suggestion { Kind = "imgSplit", ImageId = im.Id, Group = g, N = plan.Natural, MaxCols = plan.Colors, SplitOpts = opts });
            }
         }
         // 0b) images reduced to one palette by themselves: show what it cost, and the ways to keep more colours
         if (!input.PerTile) {
            foreach (var im in res.Imgs) {
               if (!res.Plans.TryGetValue(im.Id, out var plan) || !plan.Auto || plan.Merges.Count == 0) continue;
               var g = im.Img.Target;
               var tot = im.Px.Count(c => c != Transparent);
               var opts = new List<SplitOpt>();
               foreach (var k in plan.Natural > 2 ? new[] { 2, plan.Natural } : new[] { Math.Max(2, plan.Natural) }) {
                  cancel.ThrowIfCancellationRequested();
                  var r2 = RunWith(input, new Decision { Kind = DecisionKind.PalSplit, ImageId = im.Id, N = k });
                  var p2 = r2.Plans[im.Id];
                  opts.Add(new SplitOpt { K = k, Lossless = p2.Merges.Count == 0 && r2.ById[im.Id].Overflow.Count == 0, Res = r2, MaxD = p2.MaxD, Px = p2.MergedPx, Pct = tot > 0 ? p2.MergedPx * 100.0 / tot : 0, St = StudioEngine.Stats(input, r2, g) });
               }
               output.Add(new Suggestion { Kind = "autoReduced", ImageId = im.Id, Group = g, N = plan.Merges.Count, MaxCols = plan.Colors, SplitOpts = opts, St = new SubsStats(plan.MaxD, plan.MergedPx, tot > 0 ? plan.MergedPx * 100.0 / tot : 0, 0, new List<int> { im.Id }) });
            }
         }
         // 1) tiles with more than 15 colours
         foreach (var im in res.Imgs) {
            if (im.Overflow.Count == 0 || decided.Contains(im.Id)) continue;
            cancel.ThrowIfCancellationRequested();
            var resSplit = RunWith(input, new Decision { Kind = DecisionKind.Overflow, ImageId = im.Id, Split = true });
            var g = im.Img.Target;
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
               Kind = "blockConflict", ImageId = im.Id, Group = im.Img.Target, N = im.Conflicts,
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
            var order = Enumerable.Range(0, input.PerTile ? gr.Bins.Count : 0).OrderBy(i => gr.Bins[i].Length).ThenBy(i => i).Take(8);   // tile by tile only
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
         var lim = input.Limits;
         var nowOut = StudioEngine.TotalOver(res);
         var groupsUsed = G.Both.Where(g => res.Imgs.Any(i => i.Img.Target == g)).ToList();
         int Colors(StudioResult r) => G.Both.Sum(g => StudioEngine.Stats(input, r, g).Colors);
         var stAll = new GroupStats { Pals = nowOut, Colors = Colors(res), Over = nowOut };
         // a) graphics that don't fit the existing palettes
         if (gr.Extra > 0) {
            cancel.ThrowIfCancellationRequested();
            var subs = SimulateInto(res);
            if (subs.Count > 0) {
               var r2 = RunWith(input, new Decision { Kind = DecisionKind.Sub, Subs = subs });
               var out2 = StudioEngine.TotalOver(r2);
               if (out2 < nowOut) output.Add(new Suggestion { Kind = "fit", Group = G.S, Subs = subs, Before = stAll, After = new GroupStats { Pals = out2, Colors = Colors(r2), Over = out2 }, Res2 = r2, St = Stats(res, subs) });
            }
         }
         // a2) palettes per image: a part that finds no room can take a palette whose colours get replaced
         if (!input.PerTile) {
            var overSlots = input.OverwrittenSlots;
            foreach (var part in res.Parts.Where(p => p.Bin != null && p.Bin.Value.B >= lim.TotalPals).ToList()) {
               var pg = res.ById.TryGetValue(part.ImageId, out var pim) ? pim.Img.Target : G.S;
               if (pg == G.P && !input.Existing.Share.Valid) continue;
               var cands = new List<OverCand>();
               for (int s = lim.FirstSlot(pg); s < lim.FirstSlot(pg) + lim.MaxPals(pg); s++) {
                  if (input.Existing.Pal(s) == null) continue;
                  cancel.ThrowIfCancellationRequested();
                  var baseIn = overSlots.Contains(s) ? input : input.With(input.Decisions.Append(new Decision { Kind = DecisionKind.Overwrite, Slot = s }));
                  var inp2 = baseIn.WithPin(part.ImageId, part.Index, s);
                  var r2 = StudioEngine.Run(inp2);
                  var p2 = r2.Plans.TryGetValue(part.ImageId, out var pl2) ? pl2.Parts.FirstOrDefault(x => x.Index == part.Index) : null;
                  if (p2?.Bin == null || p2.Bin.Value.B != s) continue;
                  var pal = input.Existing.Pal(s);
                  cands.Add(new OverCand {
                     Slot = s, Res = r2, Input = inp2, Blocks = r2.SlotChanges.TryGetValue(s, out var sc) ? sc.AllBlocks : 0,
                     Same = part.Colors.Count(c => pal.Skip(1).Contains(c)), Extra = StudioEngine.TotalOver(r2), AlreadyOver = overSlots.Contains(s),
                  });
               }
               // only choices that really let more graphics in (or put the part where the user wants it)
               var useful = cands.Where(c => c.Extra < nowOut || (c.Slot == part.Pin && c.Extra <= nowOut)).ToList();
               var ranked = useful.OrderBy(c => c.Slot == part.Pin ? 0 : 1).ThenBy(c => c.Extra).ThenBy(c => c.Blocks).ThenBy(c => c.Slot).Take(3).ToList();
               SplitOpt fewer = null;
               var plan = res.Plans[part.ImageId];
               if (plan.Parts.Count > 1) {
                  cancel.ThrowIfCancellationRequested();
                  var k = plan.Parts.Count - 1;
                  var r2 = RunWith(input, new Decision { Kind = DecisionKind.PalSplit, ImageId = part.ImageId, N = k });
                  var p2 = r2.Plans[part.ImageId];
                  var tot = res.ById[part.ImageId].Px.Count(c => c != Transparent);
                  var out2 = StudioEngine.TotalOver(r2);
                  fewer = new SplitOpt { K = k, Res = r2, MaxD = p2.MaxD, Px = p2.MergedPx, Pct = tot > 0 ? p2.MergedPx * 100.0 / tot : 0, St = new GroupStats { Over = out2, Pals = out2 } };
               }
               int a = lim.FirstSlot(pg), b = a + lim.MaxPals(pg);
               var needed = res.Parts.Where(p => p.Bin != null && p.Bin.Value.G == G.S && p.Bin.Value.B >= a && p.Bin.Value.B < b).Select(p => p.Bin.Value.B).Distinct().Count();
               output.Add(new Suggestion { Kind = "noRoom", ImageId = part.ImageId, Group = pg, K = part.Index, N = part.Colors.Length, OverCands = ranked, Pinned = part.Pin, Fewer = fewer, SlotsNeeded = needed });
            }
         }
         // b) new colours almost identical to colours already in the palettes
         cancel.ThrowIfCancellationRequested();
         var ne = NearExistingSubs(res);
         if (ne.Count > 0) {
            var r2 = RunWith(input, new Decision { Kind = DecisionKind.Sub, Subs = ne });
            var a2 = new GroupStats { Pals = StudioEngine.TotalOver(r2), Colors = Colors(r2), Over = StudioEngine.TotalOver(r2) };
            if (a2.Pals < stAll.Pals || a2.Colors < stAll.Colors) output.Add(new Suggestion { Kind = "nearEx", Group = G.S, Subs = ne, Before = stAll, After = a2, Res2 = r2, St = Stats(res, ne) });
         }
         // c) new tiles in the free places of the tileset (tiles no block uses): from the top by default
         foreach (var g in groupsUsed) {
            var st = StudioEngine.Stats(input, res, g);
            var finals = res.Groups[g].Finals;
            if (g == G.S) {
               var exT = input.Existing.TilesS.Length;
               var unused = input.Existing.Groups[G.S].UnusedTiles.Count;
               var over = exT + st.Tiles - st.Recycled - lim.SecondaryTiles;
               var keep = input.Decisions.Any(d => d.Kind == DecisionKind.KeepUnused);
               if (keep && over > 0 && unused > 0) output.Add(new Suggestion { Kind = "recycle", Group = G.S, Need = over, Unused = unused });
               if (!keep && st.Recycled > 0) {
                  var ks = finals.Select((f, k) => f != null && f.Recycled ? k : -1).Where(k => k >= 0).ToList();
                  output.Add(new Suggestion { Kind = "topFill", Group = G.S, N = st.Recycled, First = ks[0], Last = ks[^1], AtEnd = exT + st.Tiles - lim.SecondaryTiles });
               }
            } else if (st.Recycled > 0) {
               var ks = finals.Select((f, k) => f != null && f.Recycled ? k : -1).Where(k => k >= 0).ToList();
               output.Add(new Suggestion { Kind = "topFill", Group = G.P, N = st.Recycled, First = ks[0], Last = ks[^1], Unused = input.Existing.UnusedPrimaryTiles().Count });
            }
         }
         // d) block placement
         foreach (var g in groupsUsed) {
            var pl = res.Blocks.Places[g];
            if (pl == null) continue;
            var asked = new HashSet<int>(pl.Conflicts.Where(c => c.Kind == "esistente").Select(c => c.Slot));
            var replaced = pl.Taken.Keys.Where(s => !asked.Contains(s) && StudioEngine.IsOccupied(input.Existing, g, s)).OrderBy(s => s).ToList();
            if (replaced.Count > 0) output.Add(new Suggestion { Kind = "replaced", ImageId = -1, Group = g, N = replaced.Count, Slots = replaced });
            foreach (var im in res.Imgs.Where(i => i.Img.Target == g)) {
               var cs = pl.Conflicts.Where(c => c.Im.Id == im.Id).ToList();
               var ex = cs.Where(c => c.Kind == "esistente").ToList();
               var oth = cs.Where(c => c.Kind != "esistente").ToList();
               if (ex.Count > 0) output.Add(new Suggestion { Kind = "placeOver", ImageId = im.Id, Group = g, Slots = ex.Select(c => c.Slot).ToList() });
               if (oth.Count > 0) output.Add(new Suggestion { Kind = "placeBad", ImageId = im.Id, Group = g, N = oth.Count, OtherImageId = oth.FirstOrDefault(c => c.Other != null)?.Other.Id ?? -1 });
               var un = pl.Unplaced.FirstOrDefault(u => u.Im.Id == im.Id);
               if (un != null && un.Reason == "mano") output.Add(new Suggestion { Kind = "toPlace", ImageId = im.Id, Group = g, N = un.N, Slots = new List<int> { un.N } });
               else if (un != null) output.Add(new Suggestion { Kind = "noSpace", ImageId = im.Id, Group = g, N = un.N, W = im.Bw, H = im.Bh });
            }
         }
      }
   }
}
