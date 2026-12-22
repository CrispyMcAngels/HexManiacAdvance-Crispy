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

      private void Ignore(Suggestion s) { ignored.Add(s.Sig); RenderSuggestions(); }
      private void ShowSheet(string kind, int g) { sheetKind = kind; sheetGroup = g; RightTab = 2; RenderSheet(); }

      private static StudioBitmap Preview(int w, int h, int[] px) {
         var s = Math.Max(1, Math.Min(4, 160 / Math.Max(1, Math.Max(w, h))));
         return new StudioBitmap { Width = w, Height = h, Pixels = px, Scale = s, Checker = true };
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
               if (st.Tiles > limits.MaxTiles(g)) notices.Add(new NoteVM { Kind = "bad", Text = $"{G.Name(g)}: {st.Tiles} tile su {limits.MaxTiles(g)} disponibili." });
            }
         }
         SuggEmpty = null;
         if (res == null) SuggEmpty = "Aggiungi qualche immagine: qui compariranno i problemi da decidere e i modi per risparmiare spazio.";
         else if (!suggBusy && list.Count == 0) SuggEmpty = suggestions.Count > 0 ? "Hai ignorato tutti i consigli." : res.Add ? "Tutto a posto: la nuova grafica entra nel secondario esistente." : "Nessun consiglio: con queste immagini non trovo modi per risparmiare palette senza rovinare troppo i colori.";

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
               case "topFill": {
                  var range = s.First == s.Last ? Hex3(limits.TileBase(G.S) + s.First) : $"{Hex3(limits.TileBase(G.S) + s.First)}–{Hex3(limits.TileBase(G.S) + s.Last)}";
                  items.Add(new SuggestionVM {
                     Title = $"{s.N} tile nuovi nei posti liberi del tileset",
                     Paragraphs = {
                        $"Il tileset si riempie dall'alto: i tile nuovi prendono il posto dei tile che nessun blocco del secondario usa ({range}), poi vanno in coda. Nella scheda \"Generato → Tile\" i tile nuovi hanno il bordo blu.",
                        "**Controlla** che quei tile non servano alle **animazioni del tileset** (acqua, fiori…), che copiano i fotogrammi in alcuni tile." + (s.AtEnd > 0 ? $" Se li metti in coda, **{s.AtEnd} tile non ci stanno**." : " Se preferisci, li metto in coda e i tile liberi restano com'erano."),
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
                     Paragraphs = { $"Nella posizione che hai scelto, i blocchi {string.Join(", ", s.Slots.Take(6).Select(n => Hex3(limits.BlockBase(G.S) + n)))}{(s.Slots.Count > 6 ? "…" : "")} hanno già qualcosa. Se li sovrascrivi, nelle mappe che li usano compariranno i blocchi nuovi." },
                     Actions = {
                        new ActionVM { Label = "Sovrascrivi quei blocchi", Command = new StudioCommand(() => { if (img?.Place != null) { img.Place.Overwrite = true; Recompute(); } }) },
                        new ActionVM { Label = "Trova un posto libero", Command = new StudioCommand(() => { if (img != null) { img.Place = null; Recompute(); } }) },
                        new ActionVM { Label = "Mostra", Command = new StudioCommand(() => { placeObj = sug.ImageId; ShowSheet("blocks", G.S); }) },
                     },
                  });
                  break;
               case "placeBad":
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"{name}: {s.N} blocchi non si possono mettere lì",
                     Paragraphs = { s.OtherImageId >= 0 ? $"Si sovrappone a **{ImgName(s.OtherImageId)}**. Sposta uno dei due oggetti." : $"Esce dal blockset (dopo il blocco {Hex3(limits.BlockBase(G.S) + limits.SecondaryBlocks - 1)}). Spostalo più in alto." },
                     Actions = { new ActionVM { Label = "Posto automatico", Command = new StudioCommand(() => { if (img != null) { img.Place = null; Recompute(); } }) } },
                  });
                  break;
               case "noSpace":
                  items.Add(new SuggestionVM {
                     Kind = "need", Title = $"{name}: non trova posto ({s.N} blocchi)",
                     Paragraphs = { !fillPlacement
                        ? $"Nel blockset non c'è un rettangolo libero di **{s.W}×{s.H}** blocchi. Puoi riempire i posti liberi sparsi (perde la forma nel blockset) oppure scegliere tu dove metterlo, sovrascrivendo blocchi esistenti."
                        : "Non ci sono abbastanza blocchi liberi nel secondario. Libera qualche blocco, oppure scegli dove sovrascrivere in modalità rettangolo." },
                     Actions = {
                        !fillPlacement ? new ActionVM { Label = "Riempi i posti liberi", Command = new StudioCommand(() => { fillPlacement = true; Recompute(); }) }
                                       : new ActionVM { Label = "Torna al rettangolo", Command = new StudioCommand(() => { fillPlacement = false; Recompute(); }) },
                        new ActionVM { Label = "Scelgo io dove", Command = new StudioCommand(() => {
                           placeObj = sug.ImageId; sheetKind = "blocks"; sheetGroup = G.S; RightTab = 2;
                           if (fillPlacement) { fillPlacement = false; Recompute(); } else RenderSheet();
                           RaiseMessage("Clicca nel blockset (scheda Generato) la casella di partenza dell'oggetto.");
                        }) },
                     },
                  });
                  break;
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
                     text = $"**{names}** ha colori che non trovano posto nelle palette {limits.PrimaryPals}–{limits.TotalPals - 1}. Adattando **{pairs.Count}** {nc} a quelli più vicini già presenti, " + (s.After.Pals > 0 ? $"le palette in più scendono da {s.Before.Pals} a **{s.After.Pals}**." : "**entra tutto**.");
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
         images.Clear(); decisions.Clear(); bgCands.Clear(); ignored.Clear();
         selected = -1;
         blockMap.RefreshAfterTilesetStudio();
         LoadExisting();
         Recompute();
         RaiseMessage(r.Message);
      }

      private void RestoreLastImages() {
         if (lastApplied == null) return;
         var (imgs, decs, bg, trans) = lastApplied.Value;
         lastApplied = null;
         images.AddRange(imgs); decisions.AddRange(decs); bgCands.AddRange(bg);
         foreach (var t in trans) transColorChosen.Add(t);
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
