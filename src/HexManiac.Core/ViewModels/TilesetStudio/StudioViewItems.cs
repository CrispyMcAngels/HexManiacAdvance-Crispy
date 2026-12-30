using System;
using System.Collections.Generic;
using System.Windows.Input;

// Crispy Tileset Studio: small view-model items for the WPF view.
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public class StudioCommand : ICommand {
      private readonly Action<object> execute;
      private readonly Func<object, bool> canExecute;
      public StudioCommand(Action execute, Func<bool> canExecute = null) : this(_ => execute(), canExecute == null ? null : _ => canExecute()) { }
      public StudioCommand(Action<object> execute, Func<object, bool> canExecute = null) => (this.execute, this.canExecute) = (execute, canExecute);
      public event EventHandler CanExecuteChanged;
      public bool CanExecute(object parameter) => canExecute?.Invoke(parameter) ?? true;
      public void Execute(object parameter) => execute(parameter);
      public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
   }

   public enum OverlayKind { Fill, Stroke, Dash, Text, TriangleTopLeft, TriangleBottomRight }

   /// <summary> Shape drawn over a bitmap. Coordinates are bitmap pixels, font size is screen pixels. </summary>
   public class StudioOverlay {
      public OverlayKind Kind;
      public double X, Y, W, H;
      public int Color;            // ARGB
      public double Thickness = 1;
      public string Text;
      public double FontSize = 11;
      public bool Bold, Center = true, Shadow = true;
   }

   /// <summary> ARGB picture (0 = transparent) shown with nearest-neighbour scaling, plus overlays. </summary>
   public class StudioBitmap {
      public int Width { get; init; }
      public int Height { get; init; }
      public int[] Pixels { get; init; }
      public int Scale { get; init; } = 1;
      public int Background { get; init; }    // ARGB painted under the picture, 0 = none
      public bool Checker { get; init; }      // checkerboard under transparent pixels
      public List<StudioOverlay> Overlays { get; init; } = new();
      public static StudioBitmap Fit(int w, int h, int[] px, int maxW, int maxH, bool checker = true) {
         var s = Math.Max(1, Math.Min(maxW / Math.Max(1, w), maxH / Math.Max(1, h)));
         return new StudioBitmap { Width = w, Height = h, Pixels = px, Scale = s, Checker = checker };
      }
   }

   public class ChipVM {
      public string Text { get; init; }
      public string Dot { get; init; }        // colour hex or null
      public string Kind { get; init; } = ""; // "", "ok", "warn", "bad"
      public string Tip { get; init; }
   }

   public class ImageCardVM {
      public int Id { get; init; }
      public bool IsAll { get; init; }
      public string Name { get; init; }
      public string Meta { get; init; }
      public string Meta2 { get; init; }
      public string PadNote { get; init; }
      public StudioBitmap Thumb { get; init; }
      public bool IsSelected { get; init; }
      public bool ShowTarget { get; init; }
      public bool IsPrimary { get; init; }
      public bool IsSecondary => !IsPrimary;
      public string TargetNote { get; init; }
      public List<string> TransOptions { get; } = new() { "Trasp.: alpha", "Trasp.: colore", "Nessuna", "Scegli colore…" };
      public string TransColor { get; init; }
      public List<ChipVM> Chips { get; init; } = new();
      public string PalNote { get; init; }
      public string PalNoteKind { get; init; } = "";
      public List<PartVM> Parts { get; init; } = new();
      public bool HasParts => Parts.Count > 0;
      public List<NamedOption> ColorOptions { get; init; } = new();
      public bool HasColorOptions => ColorOptions.Count > 1;
      public Action<int> ColorChanged { get; init; }
      private NamedOption selectedColor;
      public NamedOption SelectedColor {
         get => selectedColor;
         set { if (value == null || value == selectedColor) return; selectedColor = value; ColorChanged?.Invoke(value.Id); }
      }
      public void InitColor(int id) => selectedColor = ColorOptions.Find(o => o.Id == id);
      public ICommand Select { get; init; }
      public ICommand SetPrimary { get; init; }
      public ICommand SetSecondary { get; init; }
      public ICommand Remove { get; init; }
      public Action<int> TransChanged { get; init; }
      private int transIndex;
      public int TransIndex {
         get => transIndex;
         set { if (transIndex == value) return; transIndex = value; TransChanged?.Invoke(value); }
      }
      public void InitTransIndex(int value) => transIndex = value;
   }

   /// <summary> One palette's worth of an image, and the slot it goes to. </summary>
   public class PartVM {
      public string Label { get; init; }
      public string Dot { get; init; }
      public string Kind { get; init; } = "";
      public string Note { get; init; }
      public List<NamedOption> Options { get; init; } = new();
      public Action<int> Changed { get; init; }
      private NamedOption selected;
      public NamedOption Selected {
         get => selected;
         set { if (value == null || value == selected) return; selected = value; Changed?.Invoke(value.Id); }
      }
      public void InitSelected(NamedOption option) => selected = option;
   }

   public class DecisionVM {
      public string Label { get; init; }
      public ICommand Revoke { get; init; }
   }

   public class BudgetRowVM {
      public string Label { get; init; }
      public double ExWidth { get; init; }    // pixels of the 150 px bar
      public double NewWidth { get; init; }
      public string Text { get; init; }
      public string Kind { get; init; } = ""; // "", "warn", "bad"
      public List<string> PalCells { get; init; }
      public bool HasBar => PalCells == null;
   }

   public class NoteVM {
      public string Text { get; init; }
      public string Kind { get; init; } = ""; // "", "warn", "bad", "faint"
   }

   public class BudgetGroupVM {
      public string Title { get; init; }
      public string Status { get; init; }
      public string StatusKind { get; init; } = "";
      public List<BudgetRowVM> Rows { get; init; } = new();
      public List<NoteVM> Notes { get; init; } = new();
   }

   public class SwatchVM {
      public string Hex { get; init; }
      public string Kind { get; init; } = ""; // "", "tr", "free", "new", "unused", "replaced"
      public string Tip { get; init; }
   }

   /// <summary> Pixel editor: a colour to paint with. </summary>
   public class ColorChipVM {
      public string Hex { get; init; }
      public string Tip { get; init; }
      public bool Selected { get; init; }
      public ICommand Pick { get; init; }
   }

   public class SwatchGroupVM {
      public string Title { get; init; }
      public List<ColorChipVM> Chips { get; init; } = new();
   }

   public class PaletteRowVM {
      public string Label { get; init; }
      public string Dot { get; init; }
      public bool Over { get; init; }
      public bool InUse { get; init; }
      public List<SwatchVM> Swatches { get; init; } = new();
      public string Info { get; init; }
      public string InfoKind { get; init; } = "";
      public string HighlightKey { get; init; }
      public string ActionLabel { get; init; }
      public string ActionTip { get; init; }
      public ICommand Action { get; init; }
      public bool HasAction => Action != null;
      public bool Overwritten { get; init; }
   }

   public class PaletteSectionVM {
      public string Title { get; init; }
      public string Kind { get; init; } = "";
      public List<PaletteRowVM> Rows { get; init; } = new();
   }

   public class PairVM {
      public string From { get; init; }
      public string To { get; init; }
      public string Tip { get; init; }
      public string Text { get; init; }   // "+N" chip when set
   }

   public class PreviewVM {
      public string Caption { get; init; }
      public StudioBitmap A { get; init; }
      public StudioBitmap B { get; init; }
   }

   public class ActionVM {
      public string Label { get; init; }
      public ICommand Command { get; init; }
      public bool Primary { get; init; }
   }

   public class OptionVM {
      public string Title { get; init; }
      public string Stats { get; init; }      // light markup: **bold**
      public string Cost { get; init; }
      public int CostLevel { get; init; } = -1;
      public ICommand Choose { get; init; }
      public StudioBitmap Preview { get; init; }
      public StudioBitmap PreviewB { get; init; }
      public string PreviewCaption { get; init; }
      public bool HasPreview => Preview != null;
   }

   public class SuggestionVM {
      public string Kind { get; init; } = ""; // "need", "save", ""
      public string Title { get; init; }
      public List<string> Paragraphs { get; init; } = new();   // light markup: **bold**
      public List<PairVM> Pairs { get; init; } = new();
      public string Cost { get; init; }
      public int CostLevel { get; init; } = -1;
      public string CostExtra { get; init; }
      public List<PreviewVM> Previews { get; init; } = new();
      public List<OptionVM> Options { get; init; } = new();
      public List<ActionVM> Actions { get; init; } = new();
      public bool HasCost => Cost != null;
   }

   public class LegendVM {
      public string Text { get; init; }
      public string Dot { get; init; }
      public string Kind { get; init; } = "";
   }

   public class NamedOption {
      public int Id { get; init; }
      public string Name { get; init; }
      public override string ToString() => Name;
   }
}
