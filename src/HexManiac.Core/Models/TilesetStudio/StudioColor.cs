using System;
using System.Collections.Generic;
using System.Numerics;

// Crispy Tileset Studio: colour and 8x8 tile helpers (port of the web tool).
// Colours are GBA 15-bit values as stored in the ROM: bits 0-4 red, 5-9 green, 10-14 blue.
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public static class StudioColor {
      public const int Transparent = -1;   // transparent pixel
      public const int Cap = 15;           // visible colours per palette

      public static int To5(int v) => (int)Math.Floor(v * 31 / 255.0 + 0.5);
      public static int RgbToGba(int r, int g, int b) => To5(r) | (To5(g) << 5) | (To5(b) << 10);
      public static (int r, int g, int b) GbaToRgb(int c) {
         int r = c & 31, g = (c >> 5) & 31, b = (c >> 10) & 31;
         return ((r << 3) | (r >> 2), (g << 3) | (g >> 2), (b << 3) | (b >> 2));
      }
      public static int GbaToArgb(int c) {
         var (r, g, b) = GbaToRgb(c);
         return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
      }
      public static string GbaHex(int c) {
         var (r, g, b) = GbaToRgb(c);
         return $"#{r:X2}{g:X2}{b:X2}";
      }

      // OKLab, precomputed for all 32768 colours (thread safe, no lazy writes)
      private static readonly float[] lab = BuildLab();
      private static float[] BuildLab() {
         var result = new float[32768 * 3];
         static double Lin(int v) { var x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
         for (int c = 0; c < 32768; c++) {
            var (r8, g8, b8) = GbaToRgb(c);
            double R = Lin(r8), G = Lin(g8), B = Lin(b8);
            var l = Math.Cbrt(0.4122214708 * R + 0.5363325363 * G + 0.0514459929 * B);
            var m = Math.Cbrt(0.2119034982 * R + 0.6806995451 * G + 0.1073969566 * B);
            var s = Math.Cbrt(0.0883024619 * R + 0.2817188376 * G + 0.6299787005 * B);
            result[c * 3] = (float)((0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s) * 100);
            result[c * 3 + 1] = (float)((1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s) * 100);
            result[c * 3 + 2] = (float)((0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s) * 100);
         }
         return result;
      }
      public static double DE(int a, int b) {
         int i = (a & 0x7FFF) * 3, j = (b & 0x7FFF) * 3;
         double x = lab[i] - lab[j], y = lab[i + 1] - lab[j + 1], z = lab[i + 2] - lab[j + 2];
         return Math.Sqrt(x * x + y * y + z * z);
      }
      public static double Lum(int c) => lab[(c & 0x7FFF) * 3];
      public static (double, double, double) Lab(int c) { var i = (c & 0x7FFF) * 3; return (lab[i], lab[i + 1], lab[i + 2]); }

      public static int CostLevel(double d) => d < 2 ? 0 : d < 5 ? 1 : d < 10 ? 2 : 3;
      public static readonly string[] CostText = { "invisibile", "lieve", "visibile", "forte" };
      public static string CostLabel(double d) => $"{CostText[CostLevel(d)]} · ΔE max {d:0.0}";

      // ---------------------------------------------------------------- 8x8 tiles
      // flip f: bit 0 = horizontal, bit 1 = vertical. FlipIndex[f][i] = source index of output pixel i
      public static readonly int[][] FlipIndex = BuildFlips();
      private static int[][] BuildFlips() {
         var result = new int[4][];
         for (int f = 0; f < 4; f++) {
            result[f] = new int[64];
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) {
               int sx = (f & 1) != 0 ? 7 - x : x, sy = (f & 2) != 0 ? 7 - y : y;
               result[f][y * 8 + x] = sy * 8 + sx;
            }
         }
         return result;
      }
      public static int[] Flip(int[] src, int f) {
         if (f == 0) return src;
         var output = new int[64]; var m = FlipIndex[f];
         for (int i = 0; i < 64; i++) output[i] = src[m[i]];
         return output;
      }
      public static byte[] Flip(byte[] src, int f) {
         if (f == 0) return src;
         var output = new byte[64]; var m = FlipIndex[f];
         for (int i = 0; i < 64; i++) output[i] = src[m[i]];
         return output;
      }

      // canonical form: the smallest of the 4 mirrored versions. src = Flip(canon, f)
      public static string Key(int[] t) { var c = new char[64]; for (int i = 0; i < 64; i++) c[i] = (char)(t[i] + 1); return new string(c); }
      public static string Key(byte[] t) { var c = new char[64]; for (int i = 0; i < 64; i++) c[i] = (char)t[i]; return new string(c); }
      public static (string key, int[] arr, int f) Canon(int[] src) {
         int[] best = src; int bestF = 0; var bestKey = Key(src);
         for (int f = 1; f < 4; f++) {
            var a = Flip(src, f); var k = Key(a);
            if (string.CompareOrdinal(k, bestKey) < 0) { best = a; bestF = f; bestKey = k; }
         }
         return (bestKey, best, bestF);
      }
      public static (string key, byte[] arr, int f) Canon(byte[] src) {
         byte[] best = src; int bestF = 0; var bestKey = Key(src);
         for (int f = 1; f < 4; f++) {
            var a = Flip(src, f); var k = Key(a);
            if (string.CompareOrdinal(k, bestKey) < 0) { best = a; bestF = f; bestKey = k; }
         }
         return (bestKey, best, bestF);
      }

      // colour -> pixel count, in order of first appearance
      public static Dictionary<int, int> CountColors(int[] t) {
         var m = new Dictionary<int, int>();
         foreach (var c in t) if (c != Transparent) m[c] = m.TryGetValue(c, out var n) ? n + 1 : 1;
         return m;
      }

      public static int PopCount(uint x) => BitOperations.PopCount(x);

      // mulberry32, same sequence as the web tool
      public static Func<double> Mulberry32(uint a) => () => {
         a += 0x6D2B79F5;
         uint t = (a ^ (a >> 15)) * (1 | a);
         t = (t + ((t ^ (t >> 7)) * (61 | t))) ^ t;
         return (t ^ (t >> 14)) / 4294967296.0;
      };

      // reduce a tile to at most `max` colours by merging the closest pairs
      public static (int[] px, double maxD) ReduceTile(int[] t, int max = Cap) {
         var counts = CountColors(t);
         var map = new Dictionary<int, int>();
         while (counts.Count > max) {
            var cs = new List<int>(counts.Keys);
            int bi = 0, bj = 1; double bd = double.PositiveInfinity;
            for (int i = 0; i < cs.Count; i++) for (int j = i + 1; j < cs.Count; j++) {
               var d = DE(cs[i], cs[j]);
               if (d < bd) { bd = d; bi = i; bj = j; }
            }
            int keep = cs[bi], drop = cs[bj];
            if (counts[drop] > counts[keep]) (keep, drop) = (drop, keep);
            counts[keep] += counts[drop]; counts.Remove(drop);
            foreach (var k in new List<int>(map.Keys)) if (map[k] == drop) map[k] = keep;
            map[drop] = keep;
         }
         double maxD = 0;
         foreach (var kv in map) maxD = Math.Max(maxD, DE(kv.Key, kv.Value));
         var px = new int[64];
         for (int i = 0; i < 64; i++) px[i] = map.TryGetValue(t[i], out var v) ? v : t[i];
         return (px, maxD);
      }

      // split a tile with too many colours into two layers (bottom / top), grouping similar colours
      public static int[][] SplitTile(int[] t) {
         var counts = CountColors(t);
         var cs = new List<int>(counts.Keys); int n = cs.Count;
         var L = new double[n][];
         for (int i = 0; i < n; i++) { var (a, b, c) = Lab(cs[i]); L[i] = new[] { a, b, c }; }
         static double D2(double[] p, double[] q) => (p[0] - q[0]) * (p[0] - q[0]) + (p[1] - q[1]) * (p[1] - q[1]) + (p[2] - q[2]) * (p[2] - q[2]);
         int ia = 0, ib = 1; double bd = -1;
         for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++) { var d = D2(L[i], L[j]); if (d > bd) { bd = d; ia = i; ib = j; } }
         var cen = new[] { (double[])L[ia].Clone(), (double[])L[ib].Clone() };
         var grp = new int[n];
         for (int it = 0; it < 12; it++) {
            for (int i = 0; i < n; i++) grp[i] = D2(L[i], cen[0]) <= D2(L[i], cen[1]) ? 0 : 1;
            for (int g = 0; g < 2; g++) {
               var s = new double[3]; double w = 0;
               for (int i = 0; i < n; i++) if (grp[i] == g) { var k = counts[cs[i]]; s[0] += L[i][0] * k; s[1] += L[i][1] * k; s[2] += L[i][2] * k; w += k; }
               if (w > 0) cen[g] = new[] { s[0] / w, s[1] / w, s[2] / w };
            }
         }
         int Size(int g) { int k = 0; foreach (var v in grp) if (v == g) k++; return k; }
         foreach (var (from, to) in new[] { (0, 1), (1, 0) }) {
            while (Size(from) > Cap && Size(to) < Cap) {
               int bi = -1; double bv = double.PositiveInfinity;
               for (int i = 0; i < n; i++) if (grp[i] == from) { var v = D2(L[i], cen[to]) - D2(L[i], cen[from]); if (v < bv) { bv = v; bi = i; } }
               grp[bi] = to;
            }
         }
         var pix = new int[2];
         for (int i = 0; i < n; i++) pix[grp[i]] += counts[cs[i]];
         var bottomG = pix[0] >= pix[1] ? 0 : 1;
         var gi = new Dictionary<int, int>();
         for (int i = 0; i < n; i++) gi[cs[i]] = grp[i];
         var bottom = new int[64]; var top = new int[64];
         Array.Fill(bottom, Transparent); Array.Fill(top, Transparent);
         for (int i = 0; i < 64; i++) {
            var c = t[i]; if (c == Transparent) continue;
            if (gi[c] == bottomG) bottom[i] = c; else top[i] = c;
         }
         return new[] { bottom, top };
      }
   }
}
