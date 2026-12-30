using HavenSoft.HexManiac.Core.Models.TilesetStudio;
using System;
using System.Collections.Generic;
using System.Linq;
using static HavenSoft.HexManiac.Core.Models.TilesetStudio.StudioColor;

// Crispy Tileset Studio: suggestion cards (every trade-off is a choice for the user) and writing to the ROM.
namespace HavenSoft.HexManiac.Core.ViewModels.TilesetStudio {
   public partial class TilesetStudioViewModel {
      #region Suggestions

      public List<SuggestionVM> SuggestionItems { get; private set; } = new();
      public List<NoteVM> SuggestionNotices { get; private set; } = new();
      public bool SuggBusy => suggBusy;
      public string SuggCount { get; private set; } = "";
      public string SuggEmpty { get; private set; }
      public bool HasSuggEmpty => !string.IsNullOrEmpty(SuggEmpty);

      // the tiles the animations write to are never taken for free ones
      private string AnimNote(int g) {
         int a = limits.TileBase(g), n = existing.AnimatedTiles.Count(t => t >= a && t < a + limits.MaxTiles(g));
         return existing.UnreadAnims[g] ? "**Controlla** che quei tile non servano alle **animazioni** (acqua, fiori…): questo tileset ne ha una che non riesco a leggere."
            : n > 0 ? $"I {n} tile delle animazioni (acqua, fiori…) sono esclusi da soli." : "Questo tileset non ha animazioni che scrivono in quei tile.";
      }

      private void Ignore(Suggestion s) { ignored.Add(s.Sig); RenderSuggestions(); }
      private void ShowSheet(string kind, int g) { sheetKind = kind; sheetGroup = g; RightTab = 2; RenderSheet(); }

      private static StudioBitmap Preview(int w, int h, int[] px, int max = 160) {
         var s = Math.Max(1, Math.Min(4, (int)Math.Round((double)max / Math.Max(1, Math.Max(w, h)), MidpointRounding.AwayFromZero)));
         return new StudioBitmap { Width = w, Height = h, Pixels = px, Scale = s, Checker = true };
      }

      // the picture with each 8x8 tile tinted by the palette it uses
      private static StudioBitmap PartsPreview(StudioInput input, StudioResult r, ImgResult im) {
         var px = StudioEngine.RenderResult(r, im);
         foreach (var cell in im.Seq) {
            if (cell.Empty || cell.Parts.Count == 0) continue;
            var bin = cell.Parts[0].Bin;
            var outside = r.Add && bin.B >= input.Limits.TotalPals;
            var col = Argb(outside ? ExtraColor : SlotColor(input, bin.G, bin.B));
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) {
               var i = (cell.Ty * 8 + y) * im.W + cell.Tx * 8 + x;
               var c = px[i];
               px[i] = c == 0 ? A(col, .25)
                  : unchecked((int)0xFF000000) | ((((c >> 16) & 255) + ((col >> 16) & 255)) / 2 << 16) | ((((c >> 8) & 255) + ((col >> 8) & 255)) / 2 << 8) | (((c & 255) + (col & 255)) / 2);
            }
         }
         return Preview(im.W, im.H, px, 170);
      }

      // existing blocks before / after a palette change, side by side
      private (StudioBitmap before, StudioBitmap after) BlocksStrip(StudioInput input, StudioResult r, List<(int g, int b)> blocks) {
         var list = blocks.Take(10).ToList();
         if (list.Count == 0) return (null, null);
         int W = list.Count * 18 - 2;
         var a = new int[W * 16]; var b = new int[W * 16];
         for (int k = 0; k < list.Count; k++) {
            var words = existing.Groups[list[k].g].Blocks[list[k].b].Words;
            StudioEngine.DrawExBlock(existing, a, W, k * 18, 0, words);
            StudioEngine.DrawExBlock(existing, b, W, k * 18, 0, words, s => StudioEngine.PalAfter(input, r, s));
         }
         return (new StudioBitmap { Width = W, Height = 16, Pixels = a, Scale = 2, Checker = true }, new StudioBitmap { Width = W, Height = 16, Pixels = b, Scale = 2, Checker = true });
      }

      private void RenderSuggestions() {
         var notices = new List<NoteVM>();
         var items = new List<SuggestionVM>();
         var res = result;
         var input = Input();
         var list = suggestions.Where(s => !ignored.Contains(s.Sig)).ToList();
         if (res != null && !res.Add) {
            foreach (var g in G.Both) {
               if (!images.Any(i => i.Target == g)) continue;
               var st = StudioEngine.Stats(input, res, g);
               if (st.Pals > limits.MaxPals(g)) notices.Add(new NoteVM { Kind = "bad", Text = $"{G.Name(g)}: servono {st.Pals} palette ma ne hai {limits.MaxPals(g)}. Applica i consigli qui sotto oppure sposta/riduci qualche immagine." });
               if (st.Tiles > limits.UsableTiles(g)) notices.Add(new NoteVM { Kind = "bad", Text = $"{G.Name(g)}: {st.Tiles} tile su {limits.UsableTiles(g)} disponibili." });
            }
         }
         SuggEmpty = null;
         if (res == null) SuggEmpty = "Aggiungi qualche immagine: qui compariranno i problemi da decidere e i modi per risparmiare spazio.";
         else if (!suggBusy && list.Count == 0) SuggEmpty = suggestions.Count > 0 ? "Hai ignorato tutti i consigli." : res.Add ? "Tutto a posto: la nuova grafica entra nei tileset esistenti." : "Nessun consiglio: con queste immagini non trovo modi per risparmiare palette senza rovinare troppo i colori.";

         foreach (var s in list) {
            var sug = s;
            var ignore = new ActionVM { Label = "Ignora", Command = new StudioCommand(() => Ignore(sug)) };
            var name = ImgName(s.ImageId);
            var img = images.FirstOrDefault(i => i.Id == s.ImageId);
            switch (s.Kind) {
               case "blockConflict": {
                  var why = string.Join(" e ", new[] { s.Top > 0 ? $"{s.Top} sono segnati \"sopra il giocatore\"" : null, s.Bg > 0 ? $"{s.Bg} hanno parti trasparenti da riempire con lo sfondo" : null }.Where(x => x != null));
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"{name}: {s.N} blocchi servirebbero 3 layer",
                     Paragraphs = { $"Questi blocchi contengono tile divisi in 2 layer (più di 15 colori), che occupano già sotto e sopra. Di questi, {why}. Un blocco ha solo 2 layer, quindi per ora li ho tenuti **sotto il giocatore, senza sfondo**." },
                     Options = {
                        new OptionVM { Title = "Riduci i colori di quei tile", Stats = "Il tile torna su un solo layer: libera il secondo per lo sfondo o per stare sopra il giocatore. Perdi un po' di colori.",
                           Choose = new StudioCommand(() => { decisions.RemoveAll(d => d.Kind == DecisionKind.Overflow && d.ImageId == sug.ImageId); ApplyDecision(new Decision { Kind = DecisionKind.Overflow, ImageId = sug.ImageId, Split = false, Label = $"{name}: tile >15 colori ridotti (per avere sfondo / sopra il giocatore)" }); }) },
                        new OptionVM { Title = "Va bene così", Stats = "Tieni la qualità piena: quei blocchi restano sotto il giocatore e senza sfondo (le parti trasparenti mostrano il colore di fondo).", Choose = new StudioCommand(() => Ignore(sug)) },
                     },
                     Actions = { new ActionVM { Label = "Mostra nei blocchi", Command = new StudioCommand(() => { selected = sug.ImageId; view = "blocks"; RenderAll(); }) } },
                  });
                  break;
               }
               case "recycle":
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"Tile finiti: ne mancano {s.Need}",
                     Paragraphs = { $"Hai scelto di mettere i tile nuovi in coda, ma in coda non c'è più posto. Ci sono però **{s.Unused}** tile che nessun blocco del secondario usa: posso mettere lì i tile nuovi, partendo dall'alto." + (s.Unused < s.Need ? $" **Non bastano del tutto**: ne mancherebbero ancora {s.Need - s.Unused} (riduci la grafica o libera tile)." : "") },
                     Actions = {
                        new ActionVM { Label = "Usa i posti liberi", Primary = true, Command = new StudioCommand(() => { decisions.RemoveAll(d => d.Kind == DecisionKind.KeepUnused); Recompute(); }) },
                        new ActionVM { Label = "Mostrameli", Command = new StudioCommand(() => ShowSheet("tiles", G.S)) },
                        ignore,
                     },
                  });
                  break;
               case "topFill" when s.Group == G.P: {
                  var range = s.First == s.Last ? Hex3(s.First) : $"{Hex3(s.First)}–{Hex3(s.Last)}";
                  items.Add(new SuggestionVM {
                     Title = $"{s.N} tile nuovi nei posti liberi del primario",
                     Paragraphs = {
                        $"Il primario è pieno: i tile nuovi vanno nei **{s.Unused}** tile che nessun blocco di nessuna mappa usa ({range}). Nella scheda \"Generato → Primario → Tile\" i tile nuovi hanno il bordo blu.",
                        AnimNote(G.P),
                     },
                     Actions = {
                        new ActionVM { Label = "Mostrameli", Command = new StudioCommand(() => ShowSheet("tiles", G.P)) },
                        new ActionVM { Label = "Va bene così", Command = new StudioCommand(() => Ignore(sug)) },
                     },
                  });
                  break;
               }
               case "topFill": {
                  var range = s.First == s.Last ? Hex3(limits.TileBase(G.S) + s.First) : $"{Hex3(limits.TileBase(G.S) + s.First)}–{Hex3(limits.TileBase(G.S) + s.Last)}";
                  items.Add(new SuggestionVM {
                     Title = $"{s.N} tile nuovi nei posti liberi del tileset",
                     Paragraphs = {
                        $"Il tileset si riempie dall'alto: i tile nuovi prendono il posto dei tile che nessun blocco del secondario usa ({range}), poi vanno in coda. Nella scheda \"Generato → Tile\" i tile nuovi hanno il bordo blu.",
                        AnimNote(G.S) + (s.AtEnd > 0 ? $" Se li metti in coda, **{s.AtEnd} tile non ci stanno**." : " Se preferisci, li metto in coda e i tile liberi restano com'erano."),
                     },
                     Actions = {
                        new ActionVM { Label = "Mostrameli", Command = new StudioCommand(() => ShowSheet("tiles", G.S)) },
                        new ActionVM { Label = "Mettili in coda", Command = new StudioCommand(() => ApplyDecision(new Decision { Kind = DecisionKind.KeepUnused, Label = "Tile nuovi in coda (i tile non usati restano com'erano)" })) },
                        new ActionVM { Label = "Va bene così", Command = new StudioCommand(() => Ignore(sug)) },
                     },
                  });
                  break;
               }
               case "placeOver":
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"{name}: {s.Slots.Count} blocchi finirebbero sopra blocchi esistenti",
                     Paragraphs = { $"Nella posizione che hai scelto, i blocchi {string.Join(", ", s.Slots.Take(6).Select(n => Hex3(limits.BlockBase(s.Group) + n)))}{(s.Slots.Count > 6 ? "…" : "")} " +
                        (s.Group == G.P ? $"sono già usati (disegnano qualcosa o sono messi in qualche mappa). Sono blocchi del **primario**: se li sovrascrivi, cambiano in tutte le {Users(G.P)} mappe che lo usano." : "hanno già qualcosa. Se li sovrascrivi, nelle mappe che li usano compariranno i blocchi nuovi.") },
                     Actions = {
                        new ActionVM { Label = "Sovrascrivi quei blocchi", Command = new StudioCommand(() => { if (img?.Place != null) { img.Place.Overwrite = true; Recompute(); } }) },
                        new ActionVM { Label = "Trova un posto libero", Command = new StudioCommand(() => { if (img != null) { img.Place = null; Recompute(); } }) },
                        new ActionVM { Label = "Mostra", Command = new StudioCommand(() => { placeObj = sug.ImageId; ShowSheet("blocks", sug.Group); }) },
                     },
                  });
                  break;
               case "placeBad":
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"{name}: {s.N} blocchi non si possono mettere lì",
                     Paragraphs = { s.OtherImageId >= 0 ? $"Si sovrappone a **{ImgName(s.OtherImageId)}**. Sposta uno dei due oggetti." : $"Esce dal blockset (dopo il blocco {Hex3(limits.BlockBase(s.Group) + limits.MaxBlocks(s.Group) - 1)}). Spostalo più in alto." },
                     Actions = { new ActionVM { Label = "Posto automatico", Command = new StudioCommand(() => { if (img != null) { img.Place = null; Recompute(); } }) } },
                  });
                  break;
               case "noSpace":
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"{name}: non trova posto ({s.N} blocchi)",
                     Paragraphs = { placeMode == PlaceMode.Rect
                        ? $"Nel blockset non c'è un rettangolo libero di **{s.W}×{s.H}** blocchi. Puoi riempire i posti liberi sparsi (perde la forma nel blockset) oppure scegliere tu dove metterlo, sovrascrivendo blocchi esistenti."
                        : $"Non ci sono abbastanza blocchi liberi nel {(s.Group == G.P ? "primario (liberi = vuoti e non messi in nessuna mappa)" : "secondario")}. Libera qualche blocco, oppure piazza i blocchi a mano sopra quelli che non ti servono." },
                     Actions = {
                        placeMode == PlaceMode.Rect ? new ActionVM { Label = "Riempi i posti liberi", Command = new StudioCommand(() => SetPlaceMode(PlaceMode.Fill)) }
                                       : new ActionVM { Label = "Torna al rettangolo", Command = new StudioCommand(() => SetPlaceMode(PlaceMode.Rect)) },
                        new ActionVM { Label = "Scelgo io dove", Command = new StudioCommand(() => {
                           placeObj = sug.ImageId; sheetKind = "blocks"; sheetGroup = sug.Group; RightTab = 2;
                           if (placeMode != PlaceMode.Rect) SetPlaceMode(PlaceMode.Rect); else RenderSheet();
                           RaiseMessage("Clicca nel blockset (scheda Generato) la casella di partenza dell'oggetto.");
                        }) },
                        new ActionVM { Label = "Blocco per blocco", Command = new StudioCommand(() => { placeObj = sug.ImageId; ShowSheet("blocks", sug.Group); SetPlaceMode(PlaceMode.Manual); }) },
                     },
                  });
                  break;
               case "toPlace":
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"{name}: {s.N} {(s.N == 1 ? "blocco" : "blocchi")} ancora da piazzare",
                     Paragraphs = { "Stai scegliendo tu il posto di ogni blocco. Prendili dal riquadro nella scheda \"Generato\" e clicca dove metterli, anche sopra blocchi esistenti." },
                     Actions = {
                        new ActionVM { Label = "Continua a piazzarli", Primary = true, Command = new StudioCommand(() => { placeObj = sug.ImageId; ShowSheet("blocks", sug.Group); }) },
                        new ActionVM { Label = "Metti il resto nei posti liberi", Command = new StudioCommand(() => { placeObj = sug.ImageId; sheetGroup = sug.Group; PlaceRest(); }) },
                        new ActionVM { Label = "Non importare il resto", Command = new StudioCommand(() => {
                           if (result == null || !result.ById.TryGetValue(sug.ImageId, out var tim)) return;
                           PushPlace();
                           for (int i = 0; i < tim.Blocks.Length; i++) if (tim.Blocks[i] != null && tim.Blocks[i].Ref == null) tim.Img.Skip.Add((i % tim.Bw, i / tim.Bw));
                           Recompute();
                        }) },
                     },
                  });
                  break;
               case "replaced": {
                  var ex0 = existing.Groups[s.Group].Blocks;
                  var usedIn = s.Slots.Select(n => existing.BlockUsage(s.Group, n)).Where(u => u.cells > 0).ToList();
                  var special = s.Slots.Count(n => n < ex0.Count && (ex0[n].Attr & limits.BehaviorBits) != 0);
                  var thirds = s.Slots.Count(n => existing.IsThirdLayer(s.Group, n) && (n == 0 || !s.Slots.Contains(n - 1)));
                  var shown = s.Slots.Where(n => n < ex0.Count).Take(10).ToList();
                  var strips = new List<PreviewVM>();
                  if (shown.Count > 0 && res.Blocks.Places[s.Group] is Placement rp) {
                     int W = shown.Count * 18 - 2; var a = new int[W * 16]; var b = new int[W * 16];
                     for (int k = 0; k < shown.Count; k++) {
                        StudioEngine.DrawExBlock(existing, a, W, k * 18, 0, ex0[shown[k]].Words);
                        if (rp.Taken.TryGetValue(shown[k], out var nt)) StudioEngine.DrawBlock(input, res, b, W, k * 18, 0, nt.im.Blocks[nt.i].Content);
                     }
                     strips.Add(new PreviewVM { Caption = "blocchi sostituiti · prima" + (s.Slots.Count > 10 ? $" (primi 10 di {s.Slots.Count})" : ""), A = new StudioBitmap { Width = W, Height = 16, Pixels = a, Scale = 2, Checker = true } });
                     strips.Add(new PreviewVM { Caption = "dopo", A = new StudioBitmap { Width = W, Height = 16, Pixels = b, Scale = 2, Checker = true } });
                  }
                  items.Add(new SuggestionVM {
                     Title = $"{s.N} {(s.N == 1 ? "blocco esistente viene sostituito" : "blocchi esistenti vengono sostituiti")} ({G.Name(s.Group).ToLowerInvariant()})",
                     Paragraphs = new[] {
                        usedIn.Count == 0 ? "**Nessuna mappa li usa**: non si vedrà nessun cambiamento nelle mappe."
                           : $"**{usedIn.Count}** {(usedIn.Count == 1 ? "è già messo" : "sono già messi")} nelle mappe, in **{usedIn.Sum(u => u.cells)}** caselle: lì comparirà la grafica nuova" + (Users(s.Group) > 1 ? $" (nelle {Users(s.Group)} mappe che usano questo tileset, a meno che tu non scelga di fare una copia)." : "."),
                        special == 0 ? "" : keepBehavior ? $"**{special}** hanno un comportamento (erba, acqua, porta…): resta quello di prima. Se non lo vuoi, togli \"Tieni il comportamento\" nella scheda Generato."
                           : $"**{special}** avevano un comportamento (erba, acqua, porta…): diventano blocchi normali.",
                        thirds == 0 ? "" : $"⚠ **{thirds}** {(thirds == 1 ? "è il terzo layer del blocco triplo che lo precede" : "sono il terzo layer dei blocchi tripli che li precedono")}: la nuova grafica si vedrà anche sopra {(thirds == 1 ? "quello" : "quelli")}.",
                     }.Where(p => p.Length > 0).ToList(),
                     Previews = strips,
                     Actions = { new ActionVM { Label = "Mostra", Command = new StudioCommand(() => ShowSheet("blocks", sug.Group)) }, new ActionVM { Label = "Va bene così", Command = new StudioCommand(() => Ignore(sug)) } },
                  });
                  break;
               }
               case "autoReduced": {
                  if (res == null || !res.ById.TryGetValue(s.ImageId, out var aim)) break;
                  var opts = new List<OptionVM>();
                  foreach (var o in s.SplitOpts) {
                     if (!o.Res.ById.TryGetValue(s.ImageId, out var oim)) continue;
                     var k = o.K;
                     var budget = o.Res.Add ? (o.St.Over > 0 ? $"{o.St.Over} palette non entrano in quelle esistenti" : $"{o.St.Colors} colori nuovi nelle palette esistenti") : $"{G.Name(s.Group)}: {o.St.Pals} palette in tutto";
                     opts.Add(new OptionVM {
                        Title = o.Lossless ? $"Tieni tutti i {s.MaxCols} colori ({k} palette)" : $"Dividi in {k} palette",
                        Stats = $"Ogni tile 8×8 usa una delle {k} palette." + (o.Lossless ? "" : o.Res.ById[s.ImageId].Overflow.Count > 0 && o.Px == 0 ? " Alcuni tile hanno da soli più di 15 colori: ti chiedo cosa farne." : " Unisce solo i colori più simili.") + "\n" + budget,
                        Cost = o.Lossless ? "qualità intatta" : o.Px == 0 ? null : $"{CostLabel(o.MaxD)} · {o.Px} pixel ({o.Pct:0.0}%)", CostLevel = o.Lossless ? 0 : CostLevel(o.MaxD),
                        Preview = PartsPreview(input, o.Res, oim), PreviewCaption = "colori = palette di ogni tile",
                        Choose = new StudioCommand(() => ApplyDecision(new Decision { Kind = DecisionKind.PalSplit, ImageId = sug.ImageId, N = k, Label = $"{name}: divisa in {k} palette" + (o.Lossless ? "" : " (con colori uniti)") })),
                     });
                  }
                  items.Add(new SuggestionVM {
                     Kind = CostLevel(s.St.MaxD) >= 2 ? "need" : "", Title = $"{name}: ridotta da sola da {s.MaxCols} a {s.MaxCols - s.N} colori",
                     Paragraphs = { $"Una palette tiene 15 colori più la trasparenza. Ho unito **{s.N}** colori a quelli più simili dell'immagine: gli altri sono rimasti identici. Se il risultato non ti piace, puoi tenere più colori usando più palette." },
                     Cost = CostLabel(s.St.MaxD), CostLevel = CostLevel(s.St.MaxD), CostExtra = $"{s.St.Px} pixel cambiati ({s.St.Pct:0.0}%)",
                     Previews = { new PreviewVM { Caption = "prima / dopo", A = Preview(aim.W, aim.H, StudioEngine.PxToArgb(aim.Base)), B = Preview(aim.W, aim.H, StudioEngine.RenderResult(res, aim)) } },
                     Options = opts,
                     Actions = { new ActionVM { Label = "Va bene così", Primary = true, Command = new StudioCommand(() => Ignore(sug)) }, new ActionVM { Label = "Confronta in grande", Command = new StudioCommand(() => { selected = sug.ImageId; view = "compare"; RenderAll(); }) } },
                  });
                  break;
               }
               case "imgSplit": {
                  var grp = G.Name(s.Group);
                  var opts = new List<OptionVM>();
                  foreach (var o in s.SplitOpts) {
                     if (!o.Res.ById.TryGetValue(s.ImageId, out var oim) || !o.Res.Plans.TryGetValue(s.ImageId, out var oplan)) continue;
                     var k = o.K;
                     var where = string.Join(" · ", oplan.Parts.Select(p => {
                        var b = p.Bin;
                        var slot = b == null ? "?" : o.Res.Add && b.Value.B >= limits.TotalPals ? "fuori" : "pal " + StudioEngine.SlotLabel(input, b.Value.G, b.Value.B);
                        return $"{p.Letter}: {p.Colors.Length} colori → {slot}";
                     }));
                     var budget = o.Res.Add ? (o.St.Over > 0 ? $"\n{o.St.Over} palette non entrano in quelle esistenti" : $"\n{o.St.Colors} colori nuovi nelle palette esistenti") : $"\n{grp}: {o.St.Pals} palette in tutto";
                     opts.Add(new OptionVM {
                        Title = k == 1 ? "Riduci a 15 colori (1 palette)" : $"Dividi in {k} palette",
                        Stats = (k == 1 ? "Unisce i colori più simili finché l'immagine entra in una palette sola." : $"Ogni tile 8×8 usa una palette sola: una parte dei tile va in una palette, il resto nell'altra.{(o.Lossless ? "" : " Per starci, unisce anche i colori più simili.")}\n{where}") + budget,
                        Cost = o.Lossless ? "qualità intatta" : $"{CostLabel(o.MaxD)} · {o.Px} pixel ({o.Pct:0.0}%)", CostLevel = o.Lossless ? 0 : CostLevel(o.MaxD),
                        Preview = k == 1 ? Preview(oim.W, oim.H, StudioEngine.RenderResult(o.Res, oim), 170) : PartsPreview(input, o.Res, oim),
                        PreviewCaption = k == 1 ? "risultato" : "colori = palette di ogni tile",
                        Choose = new StudioCommand(() => ApplyDecision(new Decision {
                           Kind = DecisionKind.PalSplit, ImageId = sug.ImageId, N = k,
                           Label = k == 1 ? $"{name}: ridotta a 15 colori (1 palette)" : $"{name}: divisa in {k} palette" + (o.Lossless ? "" : " (con colori uniti)"),
                        })),
                     });
                  }
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"{name}: {s.MaxCols} colori, non sta in una palette",
                     Paragraphs = { $"Una palette ha 15 colori più la trasparenza. Senza cambiare nessun colore, **{name}** ha bisogno di **{s.N} palette**: la palette viene divisa e ogni tile 8×8 usa una delle parti. Oppure riduci i colori e resta in una palette sola. Per ora l'anteprima la divide in {s.N}." },
                     Options = opts,
                     Actions = { new ActionVM { Label = "Mostra nella mappa palette", Command = new StudioCommand(() => { selected = sug.ImageId; view = "map"; RenderAll(); }) }, ignore },
                  });
                  break;
               }
               case "noRoom": {
                  var plan = res != null && res.Plans.TryGetValue(s.ImageId, out var pl0) ? pl0 : null;
                  var part = plan?.Parts.FirstOrDefault(p => p.Index == s.K);
                  if (part == null) break;
                  var pn = StudioEngine.PartName(res, part);
                  var users = Users(s.Group);
                  var opts = new List<OptionVM>();
                  foreach (var c in s.OverCands) {
                     var cand = c;
                     var sc = c.Res.SlotChanges.TryGetValue(c.Slot, out var scv) ? scv : null;
                     var blocks = sc?.Blocks ?? new List<(int g, int b)>();
                     var (before, after) = BlocksStrip(c.Input, c.Res, blocks);
                     var stats = c.Blocks == 0 ? "**Nessun blocco esistente cambia colore.**"
                        : $"**{c.Blocks} blocchi esistenti cambiano colore**" + (sc != null && sc.OtherBlocks > 0 ? $" ({sc.Blocks.Count} di questa mappa, {sc.OtherBlocks} di altri {sc.OtherTilesets} tileset secondari)" : "") +
                          (users > 1 ? $" (anche nelle altre {users - 1} mappe che usano questo tileset, a meno che tu non scelga di fare una copia)" : "") + ".";
                     if (c.Same > 0) stats += $" {c.Same} colori sono già uguali e restano al loro posto.";
                     if (c.Extra > 0) stats += $"\nResta ancora fuori: {c.Extra} palette.";
                     opts.Add(new OptionVM {
                        Title = $"Sovrascrivi la palette {c.Slot}" + (c.AlreadyOver ? " (già sovrascrivibile)" : ""), Stats = stats,
                        Preview = before, PreviewB = after, PreviewCaption = before != null ? $"blocchi esistenti · prima / dopo{(blocks.Count > 10 ? $" (primi 10 di {blocks.Count})" : "")}" : null,
                        Choose = new StudioCommand(() => {
                           var target = images.FirstOrDefault(i => i.Id == sug.ImageId);
                           if (!cand.AlreadyOver) ApplyDecision(new Decision { Kind = DecisionKind.Overwrite, Slot = cand.Slot }, recompute: false);
                           if (target != null) target.PartSlot[sug.K] = cand.Slot;
                           Recompute();
                        }),
                     });
                  }
                  if (s.Fewer != null && s.Fewer.Res.ById.TryGetValue(s.ImageId, out var fim)) {
                     var f = s.Fewer; var k = f.K;
                     opts.Add(new OptionVM {
                        Title = k == 1 ? $"Riduci {name} a 15 colori (1 palette)" : $"Dividi {name} in {k} palette invece di {plan.Parts.Count}",
                        Stats = "Unisce i colori più simili dell'immagine, così occupa una palette in meno." + (f.St.Over > 0 ? $"\nResta ancora fuori: {f.St.Over} palette." : "\n**Entra tutto.**"),
                        Cost = $"{CostLabel(f.MaxD)} · {f.Px} pixel ({f.Pct:0.0}%)", CostLevel = CostLevel(f.MaxD),
                        Preview = k == 1 ? Preview(fim.W, fim.H, StudioEngine.RenderResult(f.Res, fim), 170) : PartsPreview(input, f.Res, fim), PreviewCaption = k == 1 ? "risultato" : "colori = palette di ogni tile",
                        Choose = new StudioCommand(() => ApplyDecision(new Decision { Kind = DecisionKind.PalSplit, ImageId = sug.ImageId, N = k, Label = k == 1 ? $"{name}: ridotta a 15 colori (1 palette)" : $"{name}: divisa in {k} palette (con colori uniti)" })),
                     });
                  }
                  var overCount = s.OverCands.Count;
                  var pa = limits.FirstSlot(s.Group); var pz = pa + limits.MaxPals(s.Group) - 1;
                  var why = s.Pinned >= 0 ? $"Nella palette {s.Pinned} che hai scelto non ci sono abbastanza posti liberi per i suoi **{s.N} colori**."
                     : overCount > 0 ? $"Nelle palette {pa}–{pz}{(s.Group == G.P ? " del primario" : "")} non ci sono **{s.N} posti liberi** senza cambiare colori che usano i blocchi esistenti" + (s.Group == G.P ? " (di tutte le mappe che usano il primario)." : ".")
                     : $"Le palette {pa}–{pz} sono già tutte prese dalla nuova grafica ({s.SlotsNeeded} palette per {images.Count(i => i.Target == s.Group)} immagini): sovrascriverne una non aiuta.";
                  var how = overCount > 0 ? "Puoi sovrascrivere una palette: i colori uguali restano dove sono, gli altri prendono prima il posto dei colori usati da meno blocchi. Sotto vedi i blocchi che cambierebbero."
                     : "Puoi ridurre i colori di un'immagine (una palette in meno), adattare i colori a quelli già presenti, oppure passare a \"Tile per tile\" (scheda Palette), che mescola le immagini nelle palette.";
                  var acts = new List<ActionVM> { new() { Label = "Mostra le palette", Command = new StudioCommand(() => RightTab = 1) } };
                  if (overCount == 0 && !perTile) acts.Add(new ActionVM { Label = "Passa a Tile per tile", Command = new StudioCommand(() => PalPerTile = true) });
                  if (s.Pinned >= 0) acts.Add(new ActionVM { Label = "Torna automatica", Command = new StudioCommand(() => { var t = images.FirstOrDefault(i => i.Id == sug.ImageId); if (t != null && t.PartSlot.Remove(sug.K)) Recompute(); }) });
                  acts.Add(ignore);
                  items.Add(new SuggestionVM { Kind = "need", Title = $"{pn}: non entra nelle palette ({s.N} colori)", Paragraphs = { why + " " + how }, Options = opts, Actions = acts });
                  break;
               }
               case "overflow": {
                  var w = s.Worst;
                  var red = ReduceTile(w.Orig).px;
                  var grp = G.Name(s.Group);
                  int dt = s.Split.Tiles - s.Reduce.Tiles, dp = s.Split.Pals - s.Reduce.Pals;
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"{name}: {s.N} tile 8×8 superano i 15 colori",
                     Paragraphs = { $"Un tile può usare una sola palette, quindi al massimo 15 colori. Qui ne arrivano fino a **{s.MaxCols}**. Scegli come gestirli (nell'anteprima sono già ridotti in modo provvisorio)." },
                     Previews = { new PreviewVM { Caption = "tile peggiore · originale / ridotto", A = new StudioBitmap { Width = 8, Height = 8, Pixels = StudioEngine.PxToArgb(w.Orig), Scale = 8, Checker = true }, B = new StudioBitmap { Width = 8, Height = 8, Pixels = StudioEngine.PxToArgb(red), Scale = 8, Checker = true } } },
                     Options = {
                        new OptionVM { Title = "Riduci i colori", Stats = $"Unisce i colori più simili dentro il tile.\n{grp}: {s.Reduce.Tiles} tile · {s.Reduce.Pals} palette", Cost = CostLabel(s.ReduceErr), CostLevel = CostLevel(s.ReduceErr),
                           Choose = new StudioCommand(() => ApplyDecision(new Decision { Kind = DecisionKind.Overflow, ImageId = sug.ImageId, Split = false, Label = $"{name}: tile >15 colori ridotti" })) },
                        new OptionVM { Title = "Dividi in 2 layer", Stats = $"Metà dei colori va sul layer sotto, metà su quello sopra, ognuno con la sua palette.\n{grp}: {s.Split.Tiles} tile (**{(dt >= 0 ? "+" : "")}{dt}**) · {s.Split.Pals} palette (**{(dp >= 0 ? "+" : "")}{dp}**)\nQuei blocchi useranno entrambi i layer sotto il giocatore.",
                           Cost = s.SplitErr > 0 ? CostLabel(s.SplitErr) : "qualità intatta", CostLevel = s.SplitErr > 0 ? CostLevel(s.SplitErr) : 0,
                           Choose = new StudioCommand(() => ApplyDecision(new Decision { Kind = DecisionKind.Overflow, ImageId = sug.ImageId, Split = true, Label = $"{name}: tile >15 colori divisi in 2 layer" })) },
                     },
                     Actions = { new ActionVM { Label = "Mostra nella mappa", Command = new StudioCommand(() => { selected = sug.ImageId; view = "map"; RenderAll(); }) }, ignore },
                  });
                  break;
               }
               default: {
                  if (s.Subs == null || s.St == null) break;
                  var gname = G.Name(s.Group).ToLowerInvariant();
                  var pairs = s.Subs.GroupBy(x => (x.From, x.To)).Select(x => x.First()).OrderByDescending(x => DE(x.From, x.To)).ToList();
                  var pairVMs = pairs.Take(14).Select(x => new PairVM { From = GbaHex(x.From), To = GbaHex(x.To), Tip = $"ΔE {DE(x.From, x.To):0.0}" }).ToList();
                  if (pairs.Count > 14) pairVMs.Add(new PairVM { Text = $"+{pairs.Count - 14}" });
                  var names = string.Join(", ", s.St.Imgs.Select(ImgName));
                  var previews = new List<PreviewVM>();
                  foreach (var id in s.St.Imgs.Take(3)) {
                     if (res == null || s.Res2 == null || !res.ById.TryGetValue(id, out var a) || !s.Res2.ById.TryGetValue(id, out var b)) continue;
                     previews.Add(new PreviewVM { Caption = ImgName(id) + " · prima / dopo", A = Preview(a.W, a.H, StudioEngine.RenderResult(res, a)), B = Preview(b.W, b.H, StudioEngine.RenderResult(s.Res2, b)) });
                  }
                  var nc = pairs.Count == 1 ? "colore" : "colori";
                  string title, text, kind, label;
                  if (s.Kind == "fit") {
                     kind = "save"; title = "Fai entrare la grafica nelle palette esistenti";
                     var fitTargets = s.St.Imgs.Select(id => input.Images.FirstOrDefault(im => im.Id == id)?.Target ?? G.S).Distinct().ToList();
                     var palRange = fitTargets.Count == 2 ? $"0–{limits.TotalPals - 1}" : fitTargets[0] == G.P ? $"0–{limits.PrimaryPals - 1} del primario" : $"{limits.PrimaryPals}–{limits.TotalPals - 1}";
                     text = $"**{names}** ha colori che non trovano posto nelle palette {(input.AddMode ? palRange : $"{limits.PrimaryPals}–{limits.TotalPals - 1}")}. Adattando **{pairs.Count}** {nc} a quelli più vicini già presenti, " + (s.After.Pals > 0 ? $"le palette in più scendono da {s.Before.Pals} a **{s.After.Pals}**." : "**entra tutto**.");
                     label = $"Palette esistenti: adattati {pairs.Count} colori di {names}";
                  } else if (s.Kind == "nearEx") {
                     kind = ""; title = "Colori quasi uguali a quelli già nelle palette";
                     text = $"**{pairs.Count}** colori nuovi sono praticamente uguali a colori già presenti nelle palette esistenti. Usando quelli risparmi **{s.Before.Colors - s.After.Colors}** posti liberi" + (s.After.Pals < s.Before.Pals ? " e una parte della grafica rientra nelle palette." : ".");
                     label = $"Usati {pairs.Count} colori già presenti nelle palette";
                  } else if (s.Kind == "save") {
                     kind = "save"; title = $"Risparmia 1 palette nel {gname}";
                     text = $"Se adatti **{pairs.Count}** {nc} di **{names}** a colori già presenti nelle altre palette, la palette {StudioEngine.SlotLabel(input, s.Group, s.K)} si svuota: da {s.Before.Pals} a **{s.After.Pals}** palette.";
                     label = $"−1 palette ({G.Name(s.Group)}): adattati {pairs.Count} {nc} di {names}";
                  } else {
                     kind = ""; title = $"Colori quasi identici nel {gname}";
                     text = $"Ci sono **{pairs.Count}** colori praticamente uguali ad altri (differenza a occhio nulla). Unendoli liberi **{s.Before.Colors - s.After.Colors}** posti colore" + (s.After.Pals < s.Before.Pals ? " e **una palette intera**." : ".");
                     label = $"{G.Name(s.Group)}: uniti {pairs.Count} colori quasi identici";
                  }
                  items.Add(new SuggestionVM {
                     Kind = kind, Title = title, Paragraphs = { text }, Pairs = pairVMs,
                     Cost = CostLabel(s.St.MaxD), CostLevel = CostLevel(s.St.MaxD), CostExtra = $"{s.St.Px} pixel cambiati ({s.St.Pct:0.0}%)",
                     Previews = previews,
                     Actions = { new ActionVM { Label = "Applica", Primary = true, Command = new StudioCommand(() => ApplyDecision(new Decision { Kind = DecisionKind.Sub, Subs = sug.Subs, Label = label })) }, ignore },
                  });
                  break;
               }
            }
         }
         SuggestionItems = items;
         SuggestionNotices = notices;
         SuggCount = list.Count > 0 ? list.Count.ToString() : "";
         NotifyPropertiesChanged(nameof(SuggestionItems), nameof(SuggestionNotices), nameof(SuggBusy), nameof(SuggCount), nameof(SuggEmpty), nameof(HasSuggEmpty));
      }

      #endregion

      #region Apply

      private void Apply() {
         if (result == null || images.Count == 0) { RaiseError("Carica prima qualche immagine."); return; }
         var layout = blockMap.GetLayout();
         if (layout == null) { RaiseError("Non trovo il layout della mappa."); return; }
         StudioExisting fresh;
         try { fresh = StudioExisting.Read(viewPort.Model, layout, limits); } catch (Exception e) { RaiseError("Non riesco a rileggere il tileset: " + e.Message); return; }
         if (existing == null || fresh.Fingerprint != existing.Fingerprint) {
            existing = fresh;
            Recompute();
            RaiseError("Il tileset nella ROM è cambiato da quando l'ho letto: ho ricalcolato tutto. Controlla l'anteprima e premi di nuovo il pulsante.");
            return;
         }
         var input = Input();
         var probs = StudioWriter.Problems(input, result);
         if (probs.Count > 0) { RaiseError("Prima sistema: " + string.Join(" · ", probs)); return; }
         StudioApplyResult r;
         try {
            r = StudioWriter.Apply(viewPort.Model, viewPort.ChangeHistory, fs, layout, bank, mapNum, input, result);
         } catch (Exception e) {
            RaiseError("Errore durante la scrittura: " + e.Message);
            return;
         }
         if (!r.Done) { if (!string.IsNullOrEmpty(r.Message)) RaiseMessage(r.Message); return; }
         lastApplied = (images.ToList(), decisions.ToList(), bgCands.ToList(), new HashSet<int>(transColorChosen));
         lastOwnBg = new(ownBg);
         images.Clear(); decisions.Clear(); bgCands.Clear(); ignored.Clear();
         pixUndo.Clear(); pixRedo.Clear(); placeUndo.Clear(); ownBg.Clear(); held = null;
         selected = -1;
         blockMap.RefreshAfterTilesetStudio();
         LoadExisting();
         Recompute();
         RaiseMessage(r.Message);
      }

      private HashSet<int> lastOwnBg = new();
      private void RestoreLastImages() {
         if (lastApplied == null) return;
         var (imgs, decs, bg, trans) = lastApplied.Value;
         lastApplied = null;
         images.AddRange(imgs); decisions.AddRange(decs); bgCands.AddRange(bg);
         foreach (var t in trans) transColorChosen.Add(t);
         ownBg.UnionWith(lastOwnBg);
         selected = images.FirstOrDefault()?.Id ?? -1;
         Recompute();
         RaiseMessage("Immagini dell'ultimo import riprese, con le stesse decisioni. Se l'import è ancora nella ROM, prima annullalo con Ctrl+Z.");
      }

      private void AfterHistoryChange() {
         blockMap.RefreshAfterTilesetStudio();
         LoadExisting();
         Recompute();
      }

      #endregion
   }
}
