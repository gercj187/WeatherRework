# WeatherRework – Entwicklernotizen (intern)

> Technische Notizen zur Entwicklung. Die Mod-Beschreibung steht in README.md.

# Weather Rework

Derail-Valley-Mod (früher CloudRework): einzelne Foto-Wolken statt der Vanilla-Wolkentextur, Unwetter-Himmel und -Licht, stärkerer und schräger Regen, Mondschatten, Easter Eggs.

## Was die Mod macht

- **Vanilla-Wolken aus:** Wolkenschicht und Einzelwolken des Spiels werden durch leere Texturen ersetzt. Wetter, Licht und Regen des Spiels bleiben unverändert.
- **Himmel / Licht wie bei klarem Wetter (`ClearSky.cs`):** Der Wolkenregler verschiebt `WeatherPointY` → DV mischt ein bewölktes Preset (weißer Himmel, dunkleres Licht). Die Mod lässt DV dasselbe Wetter mit Wolken-Achse "klar" nochmal berechnen (`SimulateWeatherToTime` auf einer Kopie, wie `WeatherForecaster`) und übernimmt nach DVs `UpdateScattering`/`UpdateRest` Atmosphäre + Himmelsfarben bzw. Licht + Umgebungslicht aus dieser Referenz. Nebel, Regen, Gewitter bleiben.
- **Wetterquelle:** Bedeckung = `cloudCoverageOverride ?? LerpedSnapshot.cloudCoverage`, Regen = `WeatherDriver.RainValue`, Gewitter = `ThunderValue / thunderMaxValue` (beides `OverridableValue<float>` → wirksamer Wert über `CurrentValue`, inkl. Sandbox-Überschreibung; in der Vorhersage genauso). "Regen braucht Wolken": bei Regen/Gewitter zählt für die Wolkenanzahl mind. Regen×0,85 bzw. Gewitter×0,95 als Bewölkung → die Sandbox-Regler (Wolken, Regen, Gewitter, Wind) wirken direkt.
- **Wettersprünge** (Editor, Laden): ganzer Himmel wird neu entschieden, Wolken blenden weich ein/aus.
- **Foto-Wolken auf einer echten Ebene** (~2,4 km über der Kamera, Sichtkreis 22 km):
  - ziehen alle gemeinsam mit dem **Wind des Spiels** (TOD_Animation: Richtung + Geschwindigkeit, Faktor einstellbar)
  - **Perspektive:** ferne Wolken klein, Wolken über einem groß
  - **entstehen und verschwinden nur am Horizont** – ob eine Rasterzelle eine Wolke trägt, wird einmal entschieden, wenn sie in den Sichtkreis zieht (mit dem Wetter in diesem Moment)
  - **Anzahl:** zufällig min…max bei 0 % Bewölkung (ändert sich fließend über Stunden) + 1 Wolke je x % Bewölkung
  - **Größe:** jede Wolke zufällig zwischen min. und max. (Standard x2.5…x5); die Bewölkung verschiebt nur den Zufall (wenig → eher klein, dicht → eher groß), nie außerhalb min…max
  - **Vorhersage:** neue Wolken bekommen das aktuelle Wetter + die vorhergesagte Änderung (`WeatherForecaster.weatherForecastData`) bis zu dem Zeitpunkt, an dem sie über der Kamera ankommen → Regenfronten/Gewitter ziehen sichtbar heran
  - **Regen/Gewitter (nur Farbe):** Regen → Unterseite grau, Oberseite bleibt weiß; Gewitter → oben grau, unten dunkelgrau. Die Bewölkung selbst färbt nicht, sie bestimmt nur Anzahl (und Größenverteilung)
  - **Blitze:** Lichter von THOR-Blitzen werden erkannt, Wolken im Umkreis (~5 km) leuchten kurz auf, dazu schwaches Wetterleuchten
  - **Sturmzonen:** großräumiges, mitziehendes Rauschfeld – schlechtes Wetter sammelt sich dort, wird zuerst dunkel/dicht und zieht vom Horizont heran
  - **weiche Übergänge:** jede Wolke blendet über ~6 s ein/aus, Farben werden über ~3 s geglättet
  - **kein Sprung um 0 Uhr:** Windverschiebung und Zufall laufen über die fortlaufende Spielzeit
  - **jedes Wolkenbild möglichst nur einmal** gleichzeitig am Himmel
  - **Farben:** morgens blau/rosa/gelb, tagsüber weiß, abends orange/lila, nachts dunkel; Sonnenseite hell, Schattenseite dunkel, Silberrand Richtung Sonne
  - **Nebel:** gleiche Formel und Werte wie der Himmel von DV → Wolken verschwinden im Nebel
  - **Mond:** Wolken werden nach allem gezeichnet, was der Himmel zeichnet → verdecken Mond und Sterne
- **Wolkenschatten (optional):** Cookie am Sonnenlicht, weiche Flecken an der Schattenposition jeder Wolke, ziehen mit. Lichtraum ohne Skalierung (das TOD-Licht hängt am hochskalierten Himmelsobjekt). Vanilla-Wolkenschatten-Effekte werden mit den Vanilla-Wolken abgeschaltet.
- **Mondschatten (optional):** TOD hängt dasselbe Licht nachts an den Mond → Cookie wirkt auch im Mondlicht, eigene Stärke (Standard 80 %). Beim Sprung Sonne ↔ Mond (Richtungswechsel > 15°) werden die Schatten ausgeblendet und mit der neuen Richtung über ~4 s wieder eingeblendet. Einmaliger Log nachts: Winkel Licht↔Mond/Sonne.
- **Multiplayer (optional):** Host gibt Einstellungen vor und schickt alle 5 s die Windverschiebung; Wetter/Uhrzeit synchronisiert die Multiplayer-Mod.

## Aufbau

| Datei | Aufgabe |
|---|---|
| `Main.cs` | Einstieg, ein Abo auf `WorldStreamingInit.LoadingFinished`, keine Harmony-Patches |
| `CloudController.cs` | am TOD_Sky-Objekt: Vanilla-Wolken aus/an, erzeugt Wolkenfeld + Schatten, Diagnose |
| `CloudField.cs` | Wolkenfeld (Raster, Wind, Horizont, Sturmzonen, Farben, Nebel), `SkyPalette`, `Fog`, `GameClock` |
| `CloudShadows.cs` | Wolkenschatten über Licht-Cookie |
| `WeatherState.cs` | Bedeckung, Wind, Sonnen-/Mondrichtung lesen; einmalige Übersicht über das DV-Wettersystem im Log |
| `Tod.cs` | Reflection-Zugriff auf TOD_Sky |
| `CloudTextures.cs` | Wolkenbilder aus `Textures/Clouds/`, leere Textur |
| `Settings.cs`, `SettingsGui.cs`, `TooltipOverlay.cs` | UMM-Einstellungen mit "?"-Tooltips |
| `Loc.cs`, `LocLanguages.cs` | 26 Spielsprachen |
| `Mp.cs` + Projekt `WeatherRework.Multiplayer` | optionale MP-Anbindung (2. DLL) |

Eigene Wolken: PNG mit Transparenz in `Textures/Clouds/` legen (max. ~1280 px, unkomprimiert geladen).

## Bauen

```
dotnet build -c Release
```

## Log (Player.log) beim ersten Test

```
[WeatherRework] TOD_Sky found (...)
[WeatherRework] Vanilla cloud textures found: N slot(s) ...
[WeatherRework] Wind source: TOD_Animation, sun direction: TOD_Sky.SunDirection
[WeatherRework] Sky clouds: 24 cloud texture(s), shader Sprites/Default, sun light ..., render queue ...
[WeatherRework] DV WeatherDriver members: ...
[WeatherRework] Diagnosis: coverage ..., target clouds ..., visible ..., wind ...° / ..., camera far plane ..., fog on, light ... cookie ...
```

## Texturen / Lizenz

Die Wolkenbilder stammen aus dem „Resource Boy – Cloud Textures“-Paket: Nutzung in eigenen Werken erlaubt, Weitergabe der
Bilder **als eigenständige Dateien** laut Lizenz nicht. Vor einer öffentlichen Veröffentlichung klären oder eigene Bilder verwenden.

Code: MIT, © 2026 CJ187

## Stand 29.11.2026 (Nachmittag)
- **Regen/Gewitter → Wolkenanzahl:** Bewölkung für die Anzahl × (1 + max(Regen, Gewitter)) → bei maximalem Regen doppelte Bewölkung (Option "Regen braucht Wolken").
- **Trübung nach Regen statt Bewölkung (`ClearSky.cs`):** zwei Referenzen (Wolken-Achse klar 0,12 / bedeckt 0,92), gemischt nach max(Regen, Gewitter×1,1), geglättet (~4 s). Himmel blasser/dunstiger, Licht trüber (inkl. DV-Dimmen über die Bedeckung der Mischung).
- **Vorhersage beim Spawn:** jede neue Wolke bekommt das vorhergesagte Wetter für ihren Ankunftszeitpunkt (Abstand gegen den Wind / Driftgeschwindigkeit, bei Standardwind ~1 h). Unwetterfront: am Horizont spawnen Wolken Sekunde für Sekunde dunkler, bis zum Unwetterwert; zum Ende hin wieder heller. Wolken am Himmel ändern ihre Farbe nicht mehr (nur nach Wettersprung/Neuentscheidung, weich ~4 s).
- **Kein Umdrehen über dem Kopf:** "Oben"-Richtung jeder Wolke wird mitgeführt; Zug nach senkrecht am Horizont ~40°/s, hoch am Himmel ~1,5°/s.
- **Nachtkontrast:** nachts `Night.LightIntensity` × (1 + 1,2·k), `Night.AmbientMultiplier` × (1 − 0,45·k), k = Nachtkontrast × (1 − 0,7·Trübung) – damit Mondschatten sichtbar werden.
- Log: "Forecast loaded" zeigt Zeitbereich, max. Regen/Gewitter der Vorhersage; Regen-Objekt-Suche ohne "Train…"-Treffer.
- **Eigenständiges Mod-Log** (lokal, Debug-Bereich): alle Meldungen nach `Mods/WeatherRework/WeatherRework.log` (pro Spielstart neu, mit Uhrzeit) statt Player.log.
- **Unsichtbares Umstellen:** Wolkenbilder werden schon im Hauptmenü vorgeladen (1 Bild pro Frame); die Mod hängt sich an, sobald Himmel + Wettersystem existieren (noch im Ladebildschirm), und baut den Himmel nach dem Laden sofort mit dem echten Wetter neu auf. Teure Regen-Objekt-Suche nur mit Debug-Log.
- **Gewitter verdunkelt zusätzlich:** Sturm-Verdunkelung = Regen×0,35 + Gewitter×0,45 (geglättet), wirkt auf Licht (×(1−d)), Ambient-Farbe (×(1−0,5d)), AmbientMultiplier (×(1−0,7d)), SkyIntensity und Atmosphären-Helligkeit (×(1−0,6d)). Max. Regen + Gewitter → Licht ~20 %.
- **Mondschatten:** Stärke-Regler entfernt (immer volle Deckung); Nachtkontrast 0…250 % (Standard 100 %): Mondlicht ×(1+0,8k), Umgebung ×1/(1+0,45k).
- **Größe < 35 % Bewölkung:** Höchstgröße = Mitte zwischen min und max.
- **Alle 100 Wolkenbilder** (Resource Boy, auf die Wolke zugeschnitten, max. 1280 px, `cloud_001…100.png`). Die Bilder sind in RGB komplett weiß, die Form steckt nur im Alpha → beim Laden `Texture2D.Compress(true)` = DXT5 (Alpha praktisch verlustfrei, Ø-Fehler 0,17/255) → ~125 MB Grafikspeicher statt ~500 MB unkomprimiert. Vorladen im Hauptmenü, 1 Bild pro Frame.
- **Easter Eggs (`EasterEggs.cs`):** Bilder aus `Textures/EasterEggs/*.png|*.jpg` ziehen sehr selten wie der Mond über den Himmel (weiter weg als alle Wolken → von Wolken/Nebel verdeckt; von der Sonne getönt, nicht von Regen/Gewitter; nachts min. 45 % Helligkeit). Zeitplan aus der Spielzeit: 2-h-Fenster, Chance pro Spieltag (Standard 10 %), Überflug 1,2 Spielstunden vom Horizont über einen Scheitel (22–58°) zum Horizont, Größe 5–9°. Deterministisch per Hash → im MP bei allen gleich (gleiche Bilder vorausgesetzt). Debug-Knopf "Jetzt testen" (nur lokal, nur mit Debug-Log). Mitgeliefert: selbst gezeichneter Komet (`comet.png`).
- **Unwetter-Himmel:** Atmosphären-Helligkeit ×(1−0,85·d), Himmelsfarben ×(1−0,55·d); Sonnen-/Mondscheibe und Mond-Halo ×clamp01(1 − 0,6·Trübung − 0,6·d) → bei vollem Unwetter unsichtbar (Originalwerte werden beim Abschalten zurückgeschrieben).
- **Wolkenanzahl:** Bewölkung × (1 + Regen) × (1 + Gewitter) → max. Regen ×2, max. Gewitter ×2, beides ×4.
- **Eigenes Log** jetzt neben Player.log (`Application.persistentDataPath`), voriges als `WeatherRework-prev.log`.
- **Easter Eggs:** Flugrichtung = rechte Bildseite (Ausrichtung an der Bahn-Tangente, bei Flug nach links gespiegelt, einmal pro Überflug festgelegt); Ränder beim Laden auf 4 % ausgeblendet; hoch am Himmel kein Nebel-Durchscheinen (Sterne verdeckt); Chance Standard 1 %/Spieltag. Render-Queue bis 3999 (bleibt über Sternen anderer Mods).
- **Regenstärke (`RainBoost.cs`):** multipliziert in `DV.Rain.RainParticles.particleSystems[i].emissionRate` (Grundwert, aus dem das Spiel jedes Frame `rate = emissionRate × RainValue × Qualität` rechnet) und `main.maxParticles` mit x1…x5 (Standard x2,5); sucht auch inaktive RainParticles. Scheiben-Tropfen/Pfützen-Ringe: `RainRipples.rainAmount` (globaler Shader-Wert `_rainAmount`) wird in LateUpdate auf Regen × Faktor gesetzt.
- **Umbenannt in WeatherRework** (Id, DLLs, Namespace, Log `WeatherRework.log`). Einstellungen liegen damit in einem neuen Mod-Ordner.
- **Windstärke wird jetzt wirklich gelesen** (`TOD_Animation.WindSpeed` ist ein `OverridableValue<float>`; vorher immer Ersatzwert 6) → Wolken ziehen so schnell wie der Wind im Spiel.
- **Regen schräg im Wind (`RainBoost.ApplyWind`):** addiert nach dem Spiel-Update auf `velocityOverLifetime.x/z` der Regen-Partikel Wind = Fallgeschwindigkeit (einmal aus den Partikeln gemessen) × tan(Winkel), Winkel bis 45° bei "Wind für 45°" (Standard 15, Spielwert). Richtung = Zugrichtung der Wolken.
- **Regenstärke** x1…x10, Standard x5. Scheiben-Tropfen reagieren nicht auf `_rainAmount` (offen).
- **Easter Eggs:** Bahn beginnt/endet 6° unter dem Horizont, kein Ein-/Ausblenden und kein Nebel mehr (sonst durchsichtig vor den Sternen); die Landschaft verdeckt Auf- und Untergang.
- **Scheibentropfen:** `DV.Rain.Window` zeichnet `dropletsBuffer.count × rainAmount × dropletCountMultiplier` Tropfen (Multiplikator 1 nur bei höchster Regenqualität); der Puffer ist bei 100 % Regen voll. Daher `WindowSettings.maxDropletCountPerSquareMeter` × min(Regenstärke, 6), Puffer bestehender Scheiben per Reflexion neu angelegt (`dropletsBuffer`, `SetStuff` je Kernel, `ResetDropletsPosition`), `respawnRateMin/MaxRain` × min(Regenstärke, 3). Beim Abschalten zurückgesetzt.
- **Wind 0…10** (Spielwert, Standard 1): Wolken ziehen mit (3 + 4 × Wind) m/s × Windeinfluss; Regen 45° erst bei Wind 10 (Regler "Wind für 45°" entfällt).
- **Mondlicht:** DV setzt das Licht nachts auf 0 → Nachtkontrast setzt `Night.LightIntensity` auf mind. 0,15 × Kontrast (sonst keine Mondschatten möglich).
- **Sonne hinter Unwetter:** sichtbar ist `WeatherPresetManager.sunGlare` (TOD-Sonnenscheibe hat MeshBrightness 0) → `_Brightness` nach DV × Sichtbarkeit, Renderer aus unter 1 %; Sonnenstrahlen (`sunShafts.sunShaftIntensity.value`) ebenso.

## Einstellungen (aufgeräumt, 29.11.2026)
- **Modded Himmel verwenden** (Hauptschalter): Klarer Himmel min. Wolken 5 (0–10), max. 15 (0–20), Wolkendichte-Rate x0,5/x1,0/x1,5/x2,0 (Standard x2,0 = früher 0,5 % je Wolke), Wolkengröße min./max. angezeigt 1–5 (= intern 2,5–8), Easter Eggs an + Chance 5 % (1–10 %), Wolkenschatten an, Mondlicht 150 % (100–250 %).
- **Modded Wetter verwenden** (Hauptschalter): Regenstärke x5 (x1–x10), Wind beeinflusst Regen an. "Regen braucht Wolken" ist fester Teil davon.
- Fest (nicht mehr einstellbar): Vanilla-Wolken aus, Himmel/Licht nach Regen, Windeinfluss x1, keine Wind-Umkehr, Unwetterfarben 100 %, Morgen-/Abendfarben 100 %, Blitzleuchten 100 %, Schattenstärke 100 %, Mondschatten an. Im Code als nicht gespeicherte Eigenschaften in `Settings.cs`.
- Debug-Log und eigenes Log unten rechts (lokal, nicht synchronisiert).
- **Easter Eggs:** 6 selbst gezeichnete Objekte (`comet.png`, `comet_gold.png`, `comet_teal.png`, `comet_green_round.png`, `comet_leonard.png`, `meteor_fire.png`, erzeugt mit `scripts/make_comets.py`), Kopf jeweils rechts = Flugrichtung. Tooltip nur noch ein Satz.
- **Eigenständiges Log** nur sichtbar und aktiv, wenn Debug-Log an ist; rechtsbündig.
- **Fix Nachthimmel 3–5 Uhr:** Die Klar-Wetter-Referenz hat in dieser Zeit fehlerhafte Nachtfarben (türkis/weißer Horizont). Unter Sonnenhöhe +5° wird jetzt bis −6° auf die Werte übergeblendet, die DV selbst setzt (`ClearSky.SetMix`); Mondlicht zusätzlich nach Mondhöhe ausgeblendet. Debug-Log: stündlich "Sky HH:00 – …".
- **Fix Nachtleuchten (Mondseite, stark bei Dunst/Nebel):** Mondlicht wird nicht mehr vervielfacht (war bis 1,26), sondern fest 0,06 × Mondlicht-Einstellung × Mondhöhe; nachts Atmosphäre Mie ×0,2, Fogginess ×0,2, Brightness ×0,75 (mit Vanilla-Wolken verdeckte die Wolkenschicht diesen Schein).
- Nachts weiter reduziert: Mie ×0,08, Fogginess ×0,08, Brightness ×0,65, Nachthimmelfarbe ×0,7. Stündliche Debug-Zeile jetzt nach allen Änderungen.
