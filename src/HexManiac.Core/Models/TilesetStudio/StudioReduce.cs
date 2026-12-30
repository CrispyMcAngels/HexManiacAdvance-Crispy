using System;
using System.Collections.Generic;
using System.Linq;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy Tileset Studio: reduces the colours of a whole picture to what one palette holds.
// The colours that stay are always colours of the picture (no invented in-between shades), so outlines and flat areas keep their exact colour.
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public static class StudioReduce {
      private static readonly Dictionary<ulong, Dictionary<int, int>> cache = new();

      /// <summary> colour -> colour that replaces it, for the colours that go away. weight: pixels of each colour. </summary>
      public static Dictionary<int, int> Map(Dictionary<int, long> weight, int max) {
         max = Math.Max(1, max);
         if (weight.Count <= max) return new();
         ulong h = 0xCBF29CE484222325;
         void Mix(long v) { h = (h ^ (ulong)v) * 0x100000001B3; }
         Mix(max);
         var cols = weight.Keys.OrderBy(c => c).ToArray();
         foreach (var c in cols) { Mix(c); Mix(weight[c]); }
         lock (cache) if (cache.TryGetValue(h, out var known)) return known;
         // square root of the pixels: big areas count more, but a small detail (a window, a door handle) keeps a voice
         var w = cols.Select(c => Math.Sqrt(weight[c])).ToArray();
         int[] some = cols; var sw = w;
         if (cols.Length > 256) {   // a photo: groups of close shades first, so the search below stays fast
            var to = ByDistance(cols, w, 256);
            var groups = Enumerable.Range(0, cols.Length).GroupBy(i => to[i]).ToList();
            some = groups.Select(g => cols[g.Key]).ToArray(); sw = groups.Select(g => g.Sum(i => w[i])).ToArray();
         }
         var left = Improve(some, sw, ByWeight(some, sw, max)).Distinct().Select(i => some[i]).ToList();
         var map = new Dictionary<int, int>();
         foreach (var c in cols) { var best = left.OrderBy(x => DE(c, x)).First(); if (best != c) map[c] = best; }
         lock (cache) { if (cache.Count > 64) cache.Clear(); cache[h] = map; }
         return map;
      }

      // merges the two closest colours until `max` are left; the more used one stays
      private static int[] ByDistance(int[] cols, double[] w0, int max) {
         int n = cols.Length;
         var to = Enumerable.Range(0, n).ToArray();
         var w = (double[])w0.Clone();
         var alive = Enumerable.Repeat(true, n).ToArray();
         var nn = new int[n]; var nd = new double[n];
         void Nearest(int i) {
            nd[i] = double.PositiveInfinity; nn[i] = -1;
            for (int j = 0; j < n; j++) if (j != i && alive[j]) { var d = DE(cols[i], cols[j]); if (d < nd[i]) { nd[i] = d; nn[i] = j; } }
         }
         for (int i = 0; i < n; i++) Nearest(i);
         for (int left = n; left > max; left--) {
            int bi = -1;
            for (int i = 0; i < n; i++) if (alive[i] && (bi < 0 || nd[i] < nd[bi])) bi = i;
            int keep = bi, drop = nn[bi];
            if (w[drop] > w[keep]) (keep, drop) = (drop, keep);
            w[keep] += w[drop]; alive[drop] = false;
            for (int i = 0; i < n; i++) if (to[i] == drop) to[i] = keep;
            for (int i = 0; i < n; i++) if (alive[i] && nn[i] == drop) Nearest(i);
         }
         return to;
      }

      // merges the pair that costs least counting the pixels too (colours used by few pixels go first)
      private static int[] ByWeight(int[] cols, double[] w0, int max) {
         int n = cols.Length;
         var to = Enumerable.Range(0, n).ToArray();
         var w = (double[])w0.Clone();
         var reps = to.ToList();
         while (reps.Count > max) {
            int bi = 0, bj = 1; double best = double.PositiveInfinity;
            for (int i = 0; i < reps.Count; i++) for (int j = i + 1; j < reps.Count; j++) {
               var d = DE(cols[reps[i]], cols[reps[j]]); double wi = w[reps[i]], wj = w[reps[j]];
               var cost = d * d * wi * wj / (wi + wj);
               if (cost < best) { best = cost; bi = i; bj = j; }
            }
            int keep = reps[bi], drop = reps[bj];
            if (w[drop] > w[keep]) (keep, drop) = (drop, keep);
            w[keep] += w[drop];
            for (int i = 0; i < n; i++) if (to[i] == drop) to[i] = keep;
            reps.Remove(drop);
         }
         return to;
      }

      // swaps a colour that stays with one that goes, as long as the picture gets closer to the original; then every colour goes to the closest one left
      private static int[] Improve(int[] cols, double[] w, int[] to) {
         int n = cols.Length;
         var dist = new double[n, n];
         for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++) { var d = DE(cols[i], cols[j]); dist[i, j] = dist[j, i] = d * d; }
         var reps = to.Distinct().ToArray();
         var first = new int[n]; var d1 = new double[n]; var d2 = new double[n];   // closest colour left (index in reps), its distance, distance of the second one
         void Closest() {
            for (int i = 0; i < n; i++) {
               d1[i] = d2[i] = double.PositiveInfinity;
               for (int r = 0; r < reps.Length; r++) { var d = dist[i, reps[r]]; if (d < d1[i]) { d2[i] = d1[i]; d1[i] = d; first[i] = r; } else if (d < d2[i]) d2[i] = d; }
            }
         }
         Closest();
         for (int round = 0; round < 60; round++) {
            var now = 0.0; for (int i = 0; i < n; i++) now += w[i] * d1[i];
            int br = -1, bc = -1; var best = now * (1 - 1e-9);
            for (int c = 0; c < n; c++) {
               if (Array.IndexOf(reps, c) >= 0) continue;
               for (int r = 0; r < reps.Length; r++) {
                  double t = 0;
                  for (int i = 0; i < n && t < best; i++) t += w[i] * Math.Min(first[i] == r ? d2[i] : d1[i], dist[i, c]);
                  if (t < best) { best = t; br = r; bc = c; }
               }
            }
            if (br < 0) break;
            reps[br] = bc; Closest();
         }
         return first.Select(r => reps[r]).ToArray();
      }
   }
}
