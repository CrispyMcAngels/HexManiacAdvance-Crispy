using HavenSoft.HexManiac.Core.ViewModels.DataFormats;
using HavenSoft.HexManiac.Core.ViewModels.TilesetStudio;
using System;
using System.Windows.Input;

// Crispy: movement permissions layer (like AdvanceMap's "Movement permissions" tab).
// Every map cell is 16 bits: block = bits 0-9, movement = bits 10-15 (collision = bits 0-1, elevation = bits 2-5 of that value).
namespace HavenSoft.HexManiac.Core.ViewModels.Map {
   public static class MovementPermissions {
      public const int Count = 0x40;

      // colour of each elevation (5-bit RGB), shared by the map overlay and the palette chips
      private static readonly (int r, int g, int b)[] levelColors = {
         (26, 26, 26), // 0 transition
         (4, 12, 31),  // 1 water
         (0, 22, 22),  // 2
         (6, 26, 6),   // 3 normal ground
         (28, 26, 2),  // 4
         (31, 16, 2),  // 5
         (31, 8, 20),  // 6
         (18, 8, 31),  // 7
         (8, 20, 31),  // 8
         (16, 31, 16), // 9
         (31, 24, 16), // 10
         (22, 14, 8),  // 11
         (12, 12, 22), // 12
         (26, 18, 31), // 13
         (20, 28, 8),  // 14
         (20, 4, 31),  // 15 multi-level (bridges)
      };
      private static readonly (int r, int g, int b) blockedColor = (31, 2, 2);

      public static int Elevation(int value) => (value >> 2) & 0xF;
      public static int Collision(int value) => value & 3;
      public static bool IsBlocked(int value) => Collision(value) != 0;
      public static string Hex(int value) => value.ToString("X2");

      public const int DefaultOpacity = 22;
      /// <summary> How strong the colour of the cells is over the map: 0 = only the numbers, 100 = the blocks can't be seen. </summary>
      public static int Opacity { get; set; } = DefaultOpacity;
      /// <summary> Write the hex value on every cell. </summary>
      public static bool ShowNumbers { get; set; } = true;

      public static (int r, int g, int b) ColorOf(int value) => IsBlocked(value) ? blockedColor : levelColors[Elevation(value)];

      /// <summary> #RRGGBB of a value, for the palette chips. </summary>
      public static string HexColor(int value) {
         var (r, g, b) = ColorOf(value);
         return $"#{r * 255 / 31:X2}{g * 255 / 31:X2}{b * 255 / 31:X2}";
      }

      public static string LevelName(int elevation) => elevation switch {
         0 => "livello 0 · transizione",
         1 => "livello 1 · acqua (Surf)",
         3 => "livello 3 · terreno normale",
         15 => "livello 15 · multilivello (ponti)",
         _ => $"livello {elevation}",
      };

      /// <summary> One line for tooltips and the hover text. </summary>
      public static string Describe(int value) {
         if (value < 0 || value >= Count) return "";
         var e = Elevation(value); var c = Collision(value);
         if (value == 1) return "01 · bloccato (muro, ostacolo)";
         if (c == 0) return $"{Hex(value)} · {LevelName(e)}, passabile";
         return $"{Hex(value)} · {LevelName(e)}, bloccato" + (c > 1 ? $" (collisione {c}: si comporta come bloccato, raro)" : "");
      }

      /// <summary> Longer explanation of a value, for the palette tooltip. </summary>
      public static string Explain(int value) {
         var e = Elevation(value);
         var text = Describe(value);
         if (IsBlocked(value)) return text + "\nIl giocatore non può entrare in questa cella.";
         return text + "\n" + e switch {
            0 => "Collega i livelli: dal livello 0 si va su qualsiasi livello e viceversa (scale, bordi delle sporgenze).",
            1 => "Livello dell'acqua: ci si muove solo facendo Surf (il blocco deve avere un comportamento d'acqua).",
            15 => "Il giocatore mantiene il livello che aveva: si usa per i ponti, che si passano sia sopra che sotto.",
            _ => $"Il giocatore passa solo tra celle dello stesso livello ({e}), o verso celle di livello 0 e 15.",
         };
      }

      // 3x5 pixel font for 0-9 A-F (each row = 3 bits, high bit = left)
      private static readonly int[][] font = {
         new[] { 7, 5, 5, 5, 7 }, new[] { 2, 6, 2, 2, 7 }, new[] { 7, 1, 7, 4, 7 }, new[] { 7, 1, 7, 1, 7 },
         new[] { 5, 5, 7, 1, 1 }, new[] { 7, 4, 7, 1, 7 }, new[] { 7, 4, 7, 5, 7 }, new[] { 7, 1, 1, 1, 1 },
         new[] { 7, 5, 7, 5, 7 }, new[] { 7, 5, 7, 1, 7 }, new[] { 7, 5, 7, 5, 5 }, new[] { 6, 5, 6, 5, 6 },
         new[] { 7, 4, 4, 4, 7 }, new[] { 6, 5, 5, 5, 6 }, new[] { 7, 4, 6, 4, 7 }, new[] { 7, 4, 6, 4, 4 },
      };

      /// <summary> Tints a 16x16 map cell with the colour of its movement value and writes the value in hex. </summary>
      public static void DrawOverlay(short[] pixels, int width, int x, int y, int value) {
         if (value < 0 || value >= Count || x < 0 || y < 0) return;
         var height = pixels.Length / width;
         if (x + 16 > width || y + 16 > height) return;
         var (cr, cg, cb) = ColorOf(value);
         bool blocked = IsBlocked(value);
         int tint = Opacity.LimitToRange(0, 100), stripe = Math.Min(100, tint * 2 + 10);
         for (int yy = 0; yy < 16; yy++) {
            for (int xx = 0; xx < 16; xx++) {
               var p = (y + yy) * width + x + xx;
               var c = pixels[p];
               int r = (c >> 10) & 0x1F, g = (c >> 5) & 0x1F, b = c & 0x1F;
               // light tint, so the block stays visible; blocked cells get diagonal stripes so they read even without colours
               int a = blocked && ((xx + yy) & 7) == 0 ? stripe : tint;
               r = (r * (100 - a) + cr * a + 50) / 100; g = (g * (100 - a) + cg * a + 50) / 100; b = (b * (100 - a) + cb * a + 50) / 100;
               pixels[p] = UncompressedPaletteColor.Pack(r, g, b);
            }
         }
         // thin dark grid line on the top and left edges, so single cells are easy to count
         for (int i = 0; i < 16; i++) {
            pixels[y * width + x + i] = CanvasDarken(pixels[y * width + x + i]);
            if (i > 0) pixels[(y + i) * width + x] = CanvasDarken(pixels[(y + i) * width + x]);
         }
         if (!ShowNumbers) return;
         // the value, white with a black outline, centred
         var lit = new bool[9 * 7];
         var digits = new[] { value >> 4, value & 0xF };
         for (int d = 0; d < 2; d++) for (int row = 0; row < 5; row++) for (int col = 0; col < 3; col++)
            if ((font[digits[d]][row] & (4 >> col)) != 0) lit[(row + 1) * 9 + 1 + d * 4 + col] = true;
         short black = UncompressedPaletteColor.Pack(0, 0, 0), white = UncompressedPaletteColor.Pack(31, 31, 31);
         int ox = x + 4, oy = y + 5;   // 9x7 box (digits + outline), digits centred on the cell
         for (int py = 0; py < 7; py++) for (int px = 0; px < 9; px++) {
            if (lit[py * 9 + px]) continue;
            bool near = false;
            for (int dy = -1; dy <= 1 && !near; dy++) for (int dx = -1; dx <= 1; dx++) {
               int nx = px + dx, ny = py + dy;
               if (nx >= 0 && ny >= 0 && nx < 9 && ny < 7 && lit[ny * 9 + nx]) { near = true; break; }
            }
            if (near) pixels[(oy + py) * width + ox + px] = black;
         }
         for (int py = 0; py < 7; py++) for (int px = 0; px < 9; px++) if (lit[py * 9 + px]) pixels[(oy + py) * width + ox + px] = white;
      }

      private static short CanvasDarken(short c) => Images.CanvasPixelViewModel.Darken(c, 3);
   }

   /// <summary> One value in the movement permissions palette. </summary>
   public class MovementChipViewModel : ViewModelCore {
      public int Value { get; init; }
      public string Text => MovementPermissions.Hex(Value);
      public string Color => MovementPermissions.HexColor(Value);
      public bool Rare => MovementPermissions.Collision(Value) > 1;
      private bool isSelected;
      public bool IsSelected { get => isSelected; set => Set(ref isSelected, value); }
      private int cells;
      public int Cells { get => cells; set => Set(ref cells, value, old => NotifyPropertyChanged(nameof(Tooltip))); }
      public string Tooltip => MovementPermissions.Explain(Value) + "\n" + (cells == 0 ? "Nessuna cella di questa mappa lo usa." : $"Usato in {cells} celle di questa mappa.");
      public ICommand Select { get; init; }
   }
}
