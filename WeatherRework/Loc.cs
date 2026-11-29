//FILE:		Loc.cs

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using DV.Localization;
using Newtonsoft.Json.Linq;

namespace WeatherRework
{
	// =========================
	// MEHRSPRACHIGKEIT (wie LongerLoadingDelay / CareerRework)
	// =========================
	// Sprache = Spielsprache (I2 über LocalizationAPI.CC). Alle 26 Spielsprachen sind eingebaut.
	// Eigene Texte: <Mod-Ordner>/lang/<code>.json  →  { "key": "Text", ... }  (UTF-8 ohne BOM)
	// Fehlende Keys fallen auf Englisch zurück.
	public static class Loc
	{
		private static readonly Dictionary<string, Dictionary<string, string>> langs = new(StringComparer.OrdinalIgnoreCase)
		{
			["en"] = new()
			{
					["gui.mp.client"] = "Multiplayer: settings are controlled by the host",
					["gui.mp.client.text"] = "Cloud settings and wind come from the host so the sky looks the same for all players.",
					["gui.countmin"] = "Clear sky: min. clouds",
					["gui.countmax"] = "Clear sky: max. clouds",
					["tip.count"] = "<b>Clouds on a clear sky</b>\nAt 0 % cloud cover a random number of clouds between min and max is in the sky. More cloud cover adds clouds (see cloud density rate).\n\nSetting: {0}–{1} · cloud cover now: {2} % → {3} clouds",
					["gui.skysize"] = "Cloud size (min)",
					["tip.skysize"] = "<b>Cloud size</b>\nEach cloud gets a random size between min and max. Little cloud cover favours smaller, dense cover larger clouds – never outside min and max. Clouds far away look smaller, clouds above you large. Below 35 % cloud cover the clouds only grow up to halfway between min and max.\n\n{0} – {1}: clouds about {2}–{3} m wide",
					["gui.shadows"] = "Cloud shadows",
					["tip.shadows"] = "<b>Cloud shadows</b>\nThe clouds cast soft shadows on the landscape that drift with them. Weaker when the sun is low, off at night.",
					["gui.reset"] = "Reset to defaults",
					["tip.reset"] = "<b>Reset to defaults</b>\nSets all values back to the mod's defaults. The debug log setting is kept.",
					["gui.debug"] = "Debug log",
					["gui.skysizemax"] = "Cloud size (max)",
					["gui.mooncontrast"] = "Moonlight",
					["tip.mooncontrast"] = "<b>Moonlight</b>\nThe game has no moonlight of its own. This creates light from the moon's direction and lowers the ambient light, so the clouds cast moon shadows. Weaker when it rains.\n\nNow: {0} %",
					["gui.ownlog"] = "Own mod log",
					["tip.ownlog"] = "<b>Own mod log</b>\nWrites all messages of this mod to its own file instead of Player.log (new file on every game start).\n\nFile: {0}",
					["gui.eggs"] = "Easter eggs in the sky",
					["tip.eggs"] = "Generates very rare easter eggs in the sky.",
					["gui.eggchance"] = "Chance per game day",
					["tip.eggchance"] = "<b>Chance per game day</b>\nHow likely an easter egg appears during one in-game day. A pass lasts about 1.2 in-game hours.\n\nNow: {0} %",
					["gui.rainboost"] = "Rain strength",
					["tip.rainboost"] = "<b>Rain strength</b>\nMultiplies the game's raindrops (drops per second and maximum number). The game still decides when and how hard it rains – this makes heavy rain really heavy.\n\n• x1: rain as in the game\n\n• Also stronger: drops on windows (up to x6, only at the highest rain quality) and ripples in puddles\n\nNow: x{0} · rain systems found: {1}",
					["gui.rainwind"] = "Wind affects rain",
					["tip.rainwind"] = "<b>Slanted rain in wind</b>\nRain falls at an angle in the wind direction – 45° only at maximum wind (10), less wind = steeper. Same direction as the clouds.\n\nWind now: {1} · angle: {0}°",
					["gui.moddedsky"] = "Use modded sky",
					["tip.moddedsky"] = "<b>Use modded sky</b>\nReplaces the game's clouds with individual photo clouds that drift with the wind and follow the forecast. Rain and thunder darken sky, light and clouds; sun and moon vanish behind storms. Includes cloud shadows, moonlight and easter eggs.\n\n• Off: the game's sky as usual\n• Identical for all players in multiplayer\n• Cloud images loaded: {0}",
					["gui.moddedweather"] = "Use modded weather",
					["tip.moddedweather"] = "<b>Use modded weather</b>\nStronger rain (falling drops, drops on windows, ripples in puddles), rain needs clouds (rain and thunder each up to double the cloud cover) and slanted rain in the wind.\n\n• Off: rain as in the game\n\nNow: rain {0} % · thunder {1} %",
					["gui.density"] = "Cloud density rate",
					["tip.density"] = "<b>Cloud density rate</b>\nHow many clouds the game's cloud cover adds.\n\n• x1.0: one cloud per 1 % cloud cover\n• x2.0: twice as many · x0.5: half as many\n\nNow: x{0} → about {1} extra clouds at 100 % cover",
			},
			["de"] = new()
			{
					["gui.mp.client"] = "Multiplayer: Einstellungen werden vom Host vorgegeben",
					["gui.mp.client.text"] = "Wolken-Einstellungen und Wind kommen vom Host, damit der Himmel für alle Spieler gleich aussieht.",
					["gui.countmin"] = "Klarer Himmel: min. Wolken",
					["gui.countmax"] = "Klarer Himmel: max. Wolken",
					["tip.count"] = "<b>Wolken bei klarem Himmel</b>\nBei 0 % Bewölkung stehen zufällig zwischen Min. und Max. Wolken am Himmel. Mehr Bewölkung bringt mehr Wolken (siehe Wolkendichte-Rate).\n\nEinstellung: {0}–{1} · Bewölkung jetzt: {2} % → {3} Wolken",
					["gui.skysize"] = "Wolkengröße (min.)",
					["tip.skysize"] = "<b>Wolkengröße</b>\nJede Wolke bekommt eine zufällige Größe zwischen Min. und Max. Wenig Bewölkung bevorzugt kleinere, dichte Bewölkung größere Wolken – nie außerhalb von Min. und Max. Wolken in der Ferne wirken kleiner, Wolken über dir groß. Unter 35 % Bewölkung werden die Wolken höchstens so groß wie die Mitte zwischen Min. und Max.\n\n{0} – {1}: Wolken etwa {2}–{3} m breit",
					["gui.shadows"] = "Wolkenschatten",
					["tip.shadows"] = "<b>Wolkenschatten</b>\nDie Wolken werfen weiche Schatten auf die Landschaft, die mit ihnen mitziehen. Bei tief stehender Sonne schwächer, nachts aus.",
					["gui.reset"] = "Auf Standard zurücksetzen",
					["tip.reset"] = "<b>Auf Standard zurücksetzen</b>\nSetzt alle Werte auf die Standardwerte der Mod zurück. Die Debug-Log-Einstellung bleibt erhalten.",
					["gui.debug"] = "Debug-Log",
					["gui.skysizemax"] = "Wolkengröße (max.)",
					["gui.mooncontrast"] = "Mondlicht",
					["tip.mooncontrast"] = "<b>Mondlicht</b>\nDas Spiel hat kein eigenes Mondlicht. Diese Einstellung erzeugt Licht aus Richtung des Mondes und senkt das Umgebungslicht – so werfen die Wolken Mondschatten. Bei Regen schwächer.\n\nJetzt: {0} %",
					["gui.ownlog"] = "Eigenständiges Mod-Log",
					["tip.ownlog"] = "<b>Eigenständiges Mod-Log</b>\nSchreibt alle Meldungen dieser Mod in eine eigene Datei statt in die Player.log (bei jedem Spielstart neu).\n\nDatei: {0}",
					["gui.eggs"] = "Easter Eggs am Himmel",
					["tip.eggs"] = "Generiert sehr seltene Easter Eggs am Himmel.",
					["gui.eggchance"] = "Chance pro Spieltag",
					["tip.eggchance"] = "<b>Chance pro Spieltag</b>\nWie wahrscheinlich an einem Spieltag ein Easter Egg erscheint. Ein Überflug dauert etwa 1,2 Spielstunden.\n\nJetzt: {0} %",
					["gui.rainboost"] = "Regenstärke",
					["tip.rainboost"] = "<b>Regenstärke</b>\nVervielfacht die Regentropfen des Spiels (Tropfen pro Sekunde und Höchstzahl). Wann und wie stark es regnet, bestimmt weiter das Spiel – so wird starker Regen richtig heftig.\n\n• x1: Regen wie im Spiel\n\n• Ebenfalls stärker: Tropfen auf den Scheiben (bis x6, nur bei höchster Regenqualität) und Ringe in Pfützen\n\nJetzt: x{0} · gefundene Regensysteme: {1}",
					["gui.rainwind"] = "Wind beeinflusst Regen",
					["tip.rainwind"] = "<b>Regen schräg im Wind</b>\nDer Regen fällt schräg in Windrichtung – 45° erst bei maximalem Wind (10), weniger Wind = steiler. Gleiche Richtung wie die Wolken.\n\nWind jetzt: {1} · Winkel: {0}°",
					["gui.moddedsky"] = "Modded Himmel verwenden",
					["tip.moddedsky"] = "<b>Modded Himmel verwenden</b>\nErsetzt die Wolken des Spiels durch einzelne Fotowolken, die mit dem Wind ziehen und der Vorhersage folgen. Regen und Gewitter verdunkeln Himmel, Licht und Wolken; Sonne und Mond verschwinden hinter Unwettern. Dazu Wolkenschatten, Mondlicht und Easter Eggs.\n\n• Aus: Himmel des Spiels wie gewohnt\n• Im Multiplayer bei allen gleich\n• Geladene Wolkenbilder: {0}",
					["gui.moddedweather"] = "Modded Wetter verwenden",
					["tip.moddedweather"] = "<b>Modded Wetter verwenden</b>\nStärkerer Regen (fallende Tropfen, Tropfen auf den Scheiben, Ringe in Pfützen), Regen braucht Wolken (Regen und Gewitter verdoppeln jeweils bis zu die Bewölkung) und Regen schräg im Wind.\n\n• Aus: Regen wie im Spiel\n\nJetzt: Regen {0} % · Gewitter {1} %",
					["gui.density"] = "Wolkendichte-Rate",
					["tip.density"] = "<b>Wolkendichte-Rate</b>\nWie viele Wolken die Bewölkung des Spiels dazubringt.\n\n• x1,0: eine Wolke je 1 % Bewölkung\n• x2,0: doppelt so viele · x0,5: halb so viele\n\nJetzt: x{0} → bei 100 % Bewölkung etwa {1} Wolken mehr",
			},
		};

		static Loc()
		{
			LocLanguages.AddTo(langs);
		}

		// Spielsprache → Schlüssel unserer Tabellen
		// Varianten: zh-CN / zh-TW, pt (Portugal) / pt-BR, Norwegisch nb/nn/no → "no"
		private static string ResolveCulture(CultureInfo cc)
		{
			string name = cc.Name ?? "";
			string two = cc.TwoLetterISOLanguageName ?? "en";

			switch (two)
			{
				case "zh":
					return name.Contains("TW") || name.Contains("HK") || name.Contains("MO") || name.Contains("Hant") ? "zh-TW" : "zh-CN";
				case "pt":
					return name.Contains("BR") ? "pt-BR" : "pt";
				case "nb":
				case "nn":
				case "no":
					return "no";
			}

			if (langs.ContainsKey(name))
				return name;

			return two;
		}

		public static void LoadExternal(string modPath)
		{
			try
			{
				string dir = Path.Combine(modPath, "lang");
				if (!Directory.Exists(dir))
					return;

				foreach (string file in Directory.GetFiles(dir, "*.json"))
				{
					string code = Path.GetFileNameWithoutExtension(file);
					string json = File.ReadAllText(file, new UTF8Encoding(false)).TrimStart('\uFEFF');

					if (!langs.TryGetValue(code, out var dict))
					{
						dict = new Dictionary<string, string>();
						langs[code] = dict;
					}

					foreach (var prop in JObject.Parse(json).Properties())
						dict[prop.Name] = prop.Value.ToString();

					Main.Log("Language file loaded: " + code);
				}
			}
			catch (Exception e)
			{
				UnityEngine.Debug.LogWarning("[WeatherRework] Could not load language files: " + e.Message);
			}
		}

		// Spielsprache nur einmal pro GUI-Frame ermitteln (I2 ist nicht ganz billig)
		private static int cachedFrame = -1;
		private static string cachedCode = "en";

		public static string CurrentCode
		{
			get
			{
				int frame = UnityEngine.Time.frameCount;
				if (frame == cachedFrame)
					return cachedCode;
				cachedFrame = frame;

				try
				{
					var cc = LocalizationAPI.CC;
					cachedCode = cc != null ? ResolveCulture(cc) : "en";
				}
				catch
				{
					cachedCode = "en";		// I2 noch nicht bereit
				}

				return cachedCode;
			}
		}

		public static string T(string key)
		{
			if (langs.TryGetValue(CurrentCode, out var dict) && dict.TryGetValue(key, out var text))
				return text;

			if (langs["en"].TryGetValue(key, out var en))
				return en;

			return key;
		}

		public static string T(string key, params object[] args)
		{
			try
			{
				return string.Format(T(key), args);
			}
			catch (FormatException)
			{
				return T(key);
			}
		}
	}
}
