//FILE:		SettingsGui.cs

using System.Globalization;
using UnityEngine;
using UnityModManagerNet;

namespace WeatherRework
{
	// =========================
	// EINSTELLUNGEN (UMM)
	// =========================
	// Tooltips wie in LongerLoadingDelay/CareerRework: gelbes "?" direkt hinter der Bezeichnung, keine dauerhaften
	// Hinweistexte, Tooltip als eigenes Fenster über dem Mod Manager (TooltipOverlay).
	// MP-Client: nur Hinweis, alle Werte kommen vom Host.
	internal static class SettingsGui
	{
		public static void Draw(UnityModManager.ModEntry modEntry)
		{
			CaptureArea();

			if (Mp.IsClient)
			{
				GUILayout.BeginVertical("box");
				GUILayout.Label("<b>" + Loc.T("gui.mp.client") + "</b>", Banner);
				GUILayout.Label(Loc.T("gui.mp.client.text"));
				GUILayout.EndVertical();
				DrawDebugToggle();
				DrawTooltip();
				return;
			}

			var s = Main.LocalSettings;
			bool changedBefore = GUI.changed;
			GUI.changed = false;

			var field = CloudController.Current != null ? CloudController.Current.Field : null;
			float cov = field != null ? field.LastCoverage : -1f;

			// =========================
			// HIMMEL
			// =========================
			GUILayout.BeginVertical("box");
			s.moddedSky = Toggle(s.moddedSky, " <b>" + Loc.T("gui.moddedsky") + "</b>", Loc.T("tip.moddedsky", CloudTextures.LoadedSkySprites));
			if (s.moddedSky)
			{
				GUILayout.Space(4);
				string countTip = Loc.T("tip.count", s.cloudsMin, s.cloudsMax,
					cov >= 0f ? Mathf.RoundToInt(cov * 100f).ToString() : "–",
					field != null ? field.TargetCount.ToString() : "–");
				s.cloudsMin = IntSlider(Loc.T("gui.countmin"), s.cloudsMin, 0, WeatherReworkSettings.ClearMinLimit, 1, s.cloudsMin.ToString(), countTip);
				s.cloudsMax = IntSlider(Loc.T("gui.countmax"), s.cloudsMax, 0, WeatherReworkSettings.ClearMaxLimit, 1, s.cloudsMax.ToString(), countTip);
				if (s.cloudsMax < s.cloudsMin)
					s.cloudsMax = s.cloudsMin;

				// Wolkendichte-Rate: nur x0,5 / x1,0 / x1,5 / x2,0
				float rate = FloatSlider(Loc.T("gui.density"), s.densityRate, 0.5f, 2f, 0.5f, "x" + F1(s.densityRate),
					Loc.T("tip.density", F1(s.densityRate), Mathf.RoundToInt(100f * s.densityRate)));
				s.densityRate = Mathf.Clamp(Mathf.Round(rate * 2f) / 2f, 0.5f, 2f);

				// Größe: intern 2,5…8, angezeigt 1…5
				float dMin = WeatherReworkSettings.SizeToDisplay(s.sizeMin), dMax = WeatherReworkSettings.SizeToDisplay(s.sizeMax);
				string sizeTip = Loc.T("tip.skysize", F1(dMin), F1(dMax), Mathf.RoundToInt(400f * s.sizeMin), Mathf.RoundToInt(1000f * s.sizeMax));
				dMin = FloatSlider(Loc.T("gui.skysize"), dMin, 1f, 5f, 0.1f, F1(dMin), sizeTip);
				dMax = FloatSlider(Loc.T("gui.skysizemax"), dMax, 1f, 5f, 0.1f, F1(dMax), sizeTip);
				s.sizeMin = WeatherReworkSettings.SizeFromDisplay(dMin);
				s.sizeMax = Mathf.Max(s.sizeMin, WeatherReworkSettings.SizeFromDisplay(dMax));

				// Easter Eggs
				int eggCount = EasterEggs.Current != null ? EasterEggs.Current.Count : 0;
				s.eggsOn = Toggle(s.eggsOn, " " + Loc.T("gui.eggs"), Loc.T("tip.eggs", eggCount));
				if (s.eggsOn)
					s.eggChance = FloatSlider(Loc.T("gui.eggchance"), s.eggChance, WeatherReworkSettings.EggChanceMin, WeatherReworkSettings.EggChanceMax, 0.01f,
						Mathf.RoundToInt(s.eggChance * 100f) + " %", Loc.T("tip.eggchance", Mathf.RoundToInt(s.eggChance * 100f)));

				// Schatten + Mondlicht
				s.cloudShadows = Toggle(s.cloudShadows, " " + Loc.T("gui.shadows"), Loc.T("tip.shadows"));
				s.moonlight = FloatSlider(Loc.T("gui.mooncontrast"), s.moonlight, WeatherReworkSettings.MoonlightMin, WeatherReworkSettings.MoonlightMax, 0.05f,
					Mathf.RoundToInt(s.moonlight * 100f) + " %", Loc.T("tip.mooncontrast", Mathf.RoundToInt(s.moonlight * 100f)));
			}
			GUILayout.EndVertical();
			GUILayout.Space(6);

			// =========================
			// WETTER
			// =========================
			GUILayout.BeginVertical("box");
			s.moddedWeather = Toggle(s.moddedWeather, " <b>" + Loc.T("gui.moddedweather") + "</b>", Loc.T("tip.moddedweather",
				field != null ? Mathf.RoundToInt(field.LastRain * 100f).ToString() : "–",
				field != null ? Mathf.RoundToInt(field.LastThunder * 100f).ToString() : "–"));
			if (s.moddedWeather)
			{
				GUILayout.Space(4);
				s.rainStrength = FloatSlider(Loc.T("gui.rainboost"), s.rainStrength, 1f, WeatherReworkSettings.RainBoostMax, 0.5f, "x" + F1(s.rainStrength),
					Loc.T("tip.rainboost", F1(s.rainStrength), RainBoost.Found));
				WeatherState.Wind(out _, out float rainWindNow);
				s.windAffectsRain = Toggle(s.windAffectsRain, " " + Loc.T("gui.rainwind"), Loc.T("tip.rainwind", Mathf.RoundToInt(RainBoost.TiltDeg), F1(rainWindNow)));
			}
			GUILayout.EndVertical();
			GUILayout.Space(6);
			GUILayout.BeginHorizontal();
			if (GUILayout.Button(Loc.T("gui.reset"), GUILayout.ExpandWidth(false)))
			{
				bool dbg = s.debugLog, own = s.ownLogFile;
				var d = new WeatherReworkSettings();
				foreach (var f in typeof(WeatherReworkSettings).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
					f.SetValue(s, f.GetValue(d));
				s.debugLog = dbg;
				s.ownLogFile = own;
				GUI.changed = true;
			}
			Tip(Loc.T("tip.reset"));
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();

			if (GUI.changed)
				Main.SettingsChanged();

			DrawDebugToggle();
			DrawTooltip();

			GUI.changed |= changedBefore;
		}

		private static string F1(float v) => v.ToString("0.0", CultureInfo.InvariantCulture);

		private static string F2(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

		// Unten rechts: Debug-Log; nur wenn es an ist, darunter (ebenfalls rechtsbündig) das eigenständige Log
		private static void DrawDebugToggle()
		{
			GUILayout.BeginHorizontal();
			GUILayout.FlexibleSpace();
			Main.LocalSettings.debugLog = GUILayout.Toggle(Main.LocalSettings.debugLog, " " + Loc.T("gui.debug"), GUILayout.ExpandWidth(false));
			GUILayout.EndHorizontal();
			if (!Main.LocalSettings.debugLog)
				return;
			GUILayout.BeginHorizontal();
			GUILayout.FlexibleSpace();
			Main.LocalSettings.ownLogFile = GUILayout.Toggle(Main.LocalSettings.ownLogFile, " " + Loc.T("gui.ownlog"), GUILayout.ExpandWidth(false));
			Tip(Loc.T("tip.ownlog", Main.LogFilePath));
			GUILayout.EndHorizontal();
		}

		// =========================
		// GUI-HELFER (wie LongerLoadingDelay)
		// =========================
		private static GUIStyle? tipIconStyle, bannerStyle;

		private static GUIStyle Banner => bannerStyle ??= new GUIStyle(GUI.skin.label)
		{
			richText = true,
			wordWrap = true,
			normal = { textColor = new Color(1f, 0.8f, 0.3f) }
		};

		// "?" mit Tooltip
		private static void Tip(string tip)
		{
			if (string.IsNullOrEmpty(tip))
				return;

			tipIconStyle ??= new GUIStyle(GUI.skin.label)
			{
				fontStyle = FontStyle.Bold,
				normal = { textColor = new Color(1f, 0.8f, 0.3f) }
			};

			bool enabledBefore = GUI.enabled;
			GUI.enabled = true;
			GUILayout.Label(new GUIContent(" ?", tip), tipIconStyle, GUILayout.ExpandWidth(false));
			GUI.enabled = enabledBefore;
		}

		private static bool Toggle(bool value, string label, string tip)
		{
			GUILayout.BeginHorizontal();
			value = GUILayout.Toggle(value, label, GUILayout.ExpandWidth(false));
			Tip(tip);
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();
			return value;
		}

		private static int IntSlider(string label, int value, int min, int max, int step, string valueText, string tip = "")
		{
			GUILayout.BeginHorizontal();
			// "?" direkt hinter der Bezeichnung, nicht hinter dem Slider
			GUILayout.BeginHorizontal(GUILayout.Width(380));
			GUILayout.Label(label, GUILayout.ExpandWidth(false));
			Tip(tip);
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();
			float raw = GUILayout.HorizontalSlider(value, min, max, GUILayout.Width(220));
			GUILayout.Label(" " + valueText, GUILayout.ExpandWidth(false));
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();

			int stepped = Mathf.RoundToInt(raw / step) * step;
			return Mathf.Clamp(stepped, min, max);
		}

		private static float FloatSlider(string label, float value, float min, float max, float step, string valueText, string tip = "")
		{
			GUILayout.BeginHorizontal();
			// "?" direkt hinter der Bezeichnung, nicht hinter dem Slider
			GUILayout.BeginHorizontal(GUILayout.Width(380));
			GUILayout.Label(label, GUILayout.ExpandWidth(false));
			Tip(tip);
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();
			float raw = GUILayout.HorizontalSlider(value, min, max, GUILayout.Width(220));
			GUILayout.Label(" " + valueText, GUILayout.ExpandWidth(false));
			GUILayout.FlexibleSpace();
			GUILayout.EndHorizontal();

			if (Mathf.Abs(raw - value) < 0.00001f)
				return value;		// nicht bewegt → keine Rundungsänderung
			float stepped = Mathf.Round(raw / step) * step;
			return Mathf.Clamp(stepped, min, max);
		}

		// =========================
		// TOOLTIP (Regeln siehe TooltipOverlay)
		// =========================
		private static Rect areaScreen;
		private static System.Reflection.FieldInfo? ummWindowRect;
		private static System.Reflection.PropertyInfo? ummInstance;
		private static bool ummWindowRectSearched;

		/// <summary>Erster Aufruf in Draw: Breite/Lage des Settings-Bereichs merken.</summary>
		private static void CaptureArea()
		{
			Rect r = GUILayoutUtility.GetRect(0f, 0f, GUILayout.ExpandWidth(true));
			if (Event.current.type != EventType.Repaint)
				return;
			Vector2 tl = GUIUtility.GUIToScreenPoint(new Vector2(r.x, r.y));
			areaScreen = new Rect(tl.x, tl.y, r.width, 0f);
		}

		/// <summary>Fensterrechteck des Mod Managers (gleicher Koordinatenraum), sonst ganzer Bildschirm.</summary>
		private static Rect UmmWindow()
		{
			try
			{
				// nur einmal suchen (kein AccessTools-Log-Spam)
				if (!ummWindowRectSearched)
				{
					ummWindowRectSearched = true;
					const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
						| System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
					var t = typeof(UnityModManager.UI);
					ummWindowRect = t.GetField("mWindowRect", all) ?? t.GetField("windowRect", all);
					ummInstance = t.GetProperty("Instance", all);
				}
				var ui = ummInstance?.GetValue(null, null);
				if (ummWindowRect != null && ui != null && ummWindowRect.GetValue(ui) is Rect w && w.width > 10f && w.height > 10f)
					return w;
			}
			catch { }
			float sy = Mathf.Abs(GUI.matrix.m11) > 0.0001f ? GUI.matrix.m11 : 1f;
			float sx = Mathf.Abs(GUI.matrix.m00) > 0.0001f ? GUI.matrix.m00 : 1f;
			return new Rect(0f, 0f, Screen.width / sx, Screen.height / sy);
		}

		// Letzter Aufruf in Draw: Tooltip ans Overlay geben und leeren (sonst zeigt UMM ihn zusätzlich)
		private static void DrawTooltip()
		{
			string tip = GUI.tooltip;
			if (Event.current.type != EventType.Repaint)
				return;
			GUI.tooltip = string.Empty;
			if (string.IsNullOrEmpty(tip))
				return;

			Vector2 mouse = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
			Rect win = UmmWindow();
			float xMin = Mathf.Max(areaScreen.xMin, win.xMin), xMax = Mathf.Min(areaScreen.xMax, win.xMax);
			if (areaScreen.width <= 10f || xMax - xMin < 200f) { xMin = win.xMin; xMax = win.xMax; }
			var area = new Rect(xMin, win.yMin, xMax - xMin, win.height);
			TooltipOverlay.Show(tip, mouse, area, GUI.matrix, GUI.skin);
		}
	}
}
