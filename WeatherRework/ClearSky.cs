//FILE:		ClearSky.cs

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace WeatherRework
{
	// =========================
	// HIMMEL / LICHT WIE BEI KLAREM WETTER
	// =========================
	// Der Wolkenregler (Sandbox) bzw. das Wetter verschiebt WeatherPointY (Wolken-Achse der Wetterkarte) → DV mischt ein
	// bewölktes Preset: weißlicher Himmel, dunstigere Atmosphäre, schwächeres Licht. Die Vanilla-Wolken sind aber aus –
	// die Bewölkung zeigen nur noch die Fotowolken.
	//
	// Darum: DV berechnet hier (alle 0,5 s) dasselbe Wetter NOCHMAL – gleiche Uhrzeit, gleiche Nebel-Achse, gleiche
	// Höhenzone, nur die Wolken-Achse auf "klar" (WeatherDriver.SimulateWeatherToTime auf einer Kopie des Zustands,
	// genau wie WeatherForecaster). Aus dieser Referenz werden nach DVs eigener Aktualisierung übernommen:
	//   Himmel → Atmosphäre (Rayleigh, Mie, Helligkeit, Richtwirkung, Dunst) + Himmelsfarben, TOD-Bedeckung = 0
	//   Licht  → Lichtstärke (inkl. DVs Dimmen bei Wolken), Umgebungslicht
	// Nebel, Regen, Gewitter, Wind bleiben unverändert (eigene Regler/Achsen).
	//
	// Trübes Licht kommt jetzt vom REGEN/GEWITTER statt von der Bewölkung: zweite Referenz mit Wolken-Achse "bedeckt",
	// gemischt nach max(Regen, Gewitter) – je regnerischer, desto weißlicher der Himmel und trüber das Licht.
	//
	// Nachts optional mehr Kontrast (Mondlicht stärker, Umgebungslicht schwächer), damit Mondschatten sichtbar werden.
	internal static class ClearSky
	{
		private const float ClearPointY = 0.12f;		// Wolken-Achse "klar"
		private const float OvercastPointY = 0.92f;		// Wolken-Achse "bedeckt" (für Regen/Gewitter)

		private struct Values
		{
			public float Directionality, Mie, Rayleigh, Brightness, Fogginess;
			public float LightIntensity, AmbientMult, SkyIntensity, EquatorIntensity, GroundIntensity, CloudCoverage;
			public Color SkyDay, SkyNight, Ambient;

			public static Values Lerp(Values a, Values b, float t) => new Values
			{
				Directionality = Mathf.Lerp(a.Directionality, b.Directionality, t),
				Mie = Mathf.Lerp(a.Mie, b.Mie, t),
				Rayleigh = Mathf.Lerp(a.Rayleigh, b.Rayleigh, t),
				Brightness = Mathf.Lerp(a.Brightness, b.Brightness, t),
				Fogginess = Mathf.Lerp(a.Fogginess, b.Fogginess, t),
				LightIntensity = Mathf.Lerp(a.LightIntensity, b.LightIntensity, t),
				AmbientMult = Mathf.Lerp(a.AmbientMult, b.AmbientMult, t),
				SkyIntensity = Mathf.Lerp(a.SkyIntensity, b.SkyIntensity, t),
				EquatorIntensity = Mathf.Lerp(a.EquatorIntensity, b.EquatorIntensity, t),
				GroundIntensity = Mathf.Lerp(a.GroundIntensity, b.GroundIntensity, t),
				CloudCoverage = Mathf.Lerp(a.CloudCoverage, b.CloudCoverage, t),
				SkyDay = Color.Lerp(a.SkyDay, b.SkyDay, t),
				SkyNight = Color.Lerp(a.SkyNight, b.SkyNight, t),
				Ambient = Color.Lerp(a.Ambient, b.Ambient, t),
			};
		}

		private static Values clearV, overcastV;
		private static object? snapClear, snapOvercast;
		private static float gloom = -1f;		// 0…1 geglättet: max(Regen, Gewitter)
		internal static float Gloom => Mathf.Max(0f, gloom);

		// Zusätzliche Verdunkelung durch Regen UND Gewitter (addiert sich): max. Regen + max. Gewitter → Licht ~20 %
		private static float storm = -1f;
		internal static float StormDark => Mathf.Max(0f, storm);
		private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

		private static bool searched, available;
		private static MethodInfo? cloneMethod, simulateMethod, lerpMethod, engageMethod, zoneMethod;
		private static MemberInfo? stateMember, noiseYMember, lowMember, highMember;

		private static object? reference;		// zuletzt berechneter Referenz-Snapshot
		private static float nextUpdate;
		internal static bool HasReference => reference != null;

		// --- Werte der Referenz ---
		internal static float Directionality, Mie, Rayleigh, Brightness, Fogginess;
		internal static float LightIntensity, AmbientMult, SkyIntensity, EquatorIntensity, GroundIntensity, CloudCoverage;
		internal static Color SkyDay, SkyNight, Ambient;

		private static void Search()
		{
			if (searched)
				return;
			searched = true;
			try
			{
				var driverType = typeof(DV.WeatherSystem.WeatherDriver);
				stateMember = (MemberInfo?)driverType.GetProperty("CurrentChungusState", Any) ?? driverType.GetField("s_", Any);
				simulateMethod = driverType.GetMethod("SimulateWeatherToTime", Any);
				zoneMethod = driverType.GetMethod("GetLocalFogZoneFactor", Any, null, Type.EmptyTypes, null);

				var stateType = stateMember is PropertyInfo pi ? pi.PropertyType : (stateMember as FieldInfo)?.FieldType;
				if (stateType != null)
				{
					cloneMethod = stateType.GetMethod("Clone", Any, null, Type.EmptyTypes, null);
					noiseYMember = (MemberInfo?)stateType.GetField("noisePointY", Any) ?? stateType.GetProperty("noisePointY", Any);
					lowMember = (MemberInfo?)stateType.GetField("currentLow", Any) ?? stateType.GetProperty("currentLow", Any);
					highMember = (MemberInfo?)stateType.GetField("currentHigh", Any) ?? stateType.GetProperty("currentHigh", Any);

					var noiseType = noiseYMember is FieldInfo nf ? nf.FieldType : (noiseYMember as PropertyInfo)?.PropertyType;
					if (noiseType != null)
						foreach (var m in noiseType.GetMethods(Any))
							if (m.Name == "EngageOverride" && m.GetParameters().Length == 1)
								engageMethod = m;
				}

				foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
				{
					try
					{
						var t = asm.GetType("DV.WeatherSystem.WeatherSnapshotLerp", false) ?? asm.GetType("WeatherSnapshotLerp", false);
						if (t != null)
						{
							foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
								if (m.Name == "Lerp" && m.GetParameters().Length == 4)
									lerpMethod = m;
							break;
						}
					}
					catch { }
				}

				available = stateMember != null && simulateMethod != null && cloneMethod != null && noiseYMember != null
					&& engageMethod != null && lowMember != null && highMember != null;
			}
			catch (Exception e)
			{
				Main.Warn("Clear sky reference: reflection failed: " + e.Message);
			}
			Main.Info($"Clear sky reference: {(available ? "ok" : "not available")} (lerp {(lerpMethod != null ? "ok" : "missing")})");
		}

		/// <summary>Referenz alle 0,5 s neu berechnen (nur solange eine der beiden Optionen an ist).</summary>
		internal static void Update()
		{
			var s = Main.Settings;
			if (!Main.ModEnabled || !s.hideVanilla || (!s.neutralSky && !s.neutralLight))
				return;
			if (Time.unscaledTime < nextUpdate)
				return;
			nextUpdate = Time.unscaledTime + 0.5f;

			Search();
			if (!available)
				return;

			try
			{
				var driver = DV.WeatherSystem.WeatherDriver.Instance;
				if (driver == null)
					return;

				if (!Simulate(driver, ClearPointY, ref snapClear, out clearV))
					return;
				if (!Simulate(driver, OvercastPointY, ref snapOvercast, out overcastV))
					overcastV = clearV;

				// Trübung nach Regen/Gewitter (Gewitter etwas stärker), weich nachgeführt
				var w = WeatherState.Current;
				float target = Mathf.Clamp01(Mathf.Max(w.Rain, w.Thunder * 1.1f));
				gloom = gloom < 0f ? target : Mathf.MoveTowards(gloom, target, 0.5f * 0.25f);		// ~4 s für 0→1
				float stormTarget = Mathf.Clamp01(w.Rain * 0.35f + w.Thunder * 0.45f);
				storm = storm < 0f ? stormTarget : Mathf.MoveTowards(storm, stormTarget, 0.5f * 0.2f);

				var v = Values.Lerp(clearV, overcastV, Mathf.SmoothStep(0f, 1f, gloom));
				Directionality = v.Directionality; Mie = v.Mie; Rayleigh = v.Rayleigh; Brightness = v.Brightness; Fogginess = v.Fogginess;
				LightIntensity = v.LightIntensity; AmbientMult = v.AmbientMult; SkyIntensity = v.SkyIntensity;
				EquatorIntensity = v.EquatorIntensity; GroundIntensity = v.GroundIntensity; CloudCoverage = v.CloudCoverage;
				SkyDay = v.SkyDay; SkyNight = v.SkyNight; Ambient = v.Ambient;
				reference = snapClear;
			}
			catch (Exception e)
			{
				available = false;
				Main.Warn("Clear sky reference disabled after error: " + (e.InnerException?.Message ?? e.Message));
			}
		}

		// Dasselbe Wetter mit fester Wolken-Achse berechnen (Kopie des Zustands, wie WeatherForecaster)
		private static bool Simulate(DV.WeatherSystem.WeatherDriver driver, float pointY, ref object? mixed, out Values v)
		{
			v = default;
			object? current = Get(stateMember!, driver);
			if (current == null)
				return false;

			object? copy = cloneMethod!.Invoke(current, null);
			if (copy == null)
				return false;
			Set(lowMember!, copy, null);
			Set(highMember!, copy, null);
			object? noiseY = Get(noiseYMember!, copy);
			if (noiseY == null)
				return false;
			engageMethod!.Invoke(noiseY, new object[] { pointY });
			if (noiseYMember is FieldInfo && noiseY.GetType().IsValueType)
				Set(noiseYMember, copy, noiseY);

			var args = new object[] { driver.ManagedDateTime, copy };
			simulateMethod!.Invoke(driver, args);
			copy = args[1];		// ref-Parameter

			object? low = Get(lowMember!, copy);
			object? high = Get(highMember!, copy);
			if (low == null)
				return false;

			float zone = zoneMethod != null ? Convert.ToSingle(zoneMethod.Invoke(driver, null)) : 0f;
			object snap = low;
			if (high != null && lerpMethod != null)
			{
				mixed ??= Activator.CreateInstance(low.GetType());
				lerpMethod.Invoke(null, new object[] { low, high, zone, mixed! });
				snap = mixed!;
			}
			else
			{
				mixed = low;
			}

			v.Directionality = F(snap, "directionality");
			v.Mie = F(snap, "mie");
			v.Rayleigh = F(snap, "rayleigh");
			v.Brightness = F(snap, "brightness");
			v.Fogginess = F(snap, "fogginess");
			v.LightIntensity = F(snap, "lightIntensity");
			v.AmbientMult = F(snap, "ambientMult");
			v.SkyIntensity = F(snap, "skyIntensity");
			v.EquatorIntensity = F(snap, "equatorIntensity");
			v.GroundIntensity = F(snap, "groundIntensity");
			v.CloudCoverage = F(snap, "cloudCoverage");
			v.SkyDay = C(snap, "skyColorDay");
			v.SkyNight = C(snap, "skyColorNight");
			v.Ambient = C(snap, "ambientColor");
			return true;
		}

		// =========================
		// ANWENDEN (aus den Event-Handlern nach DV)
		// =========================
		// Nachts die Werte des Spiels behalten: Die Klar-Wetter-Vorlage hat zwischen ~3 und 5 Uhr fehlerhafte Nachtfarben
		// (türkis/weißer Horizont, im normalen Spiel nie sichtbar). Ab Sonnenhöhe +5° abwärts wird bis −6° auf die Werte
		// übergeblendet, die DV in diesem Event selbst gesetzt hat (unser Handler läuft direkt danach).
		private static float nightBlend;

		private static float NightBlend(Component sky)
		{
			Vector3 sun = WeatherState.SunDirection(sky, null);
			if (sun == Vector3.up)
				return 0f;
			return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.08f, -0.10f, sun.y));
		}

		// Debug: einmal pro Spielstunde Klar-Referenz gegen die Werte des Spiels
		private static int lastLoggedHour = -1;

		private static void LogHourly(Component sky)
		{
			int h = (int)GameClock.HourOfDay;
			if (h == lastLoggedHour)
				return;
			lastLoggedHour = h;
			try
			{
				var mSky = M(sky.GetType(), "MoonSkyColor");
				object? dvNight = mSky != null ? Get(mSky, sky) : null;
				Vector3 sun = WeatherState.SunDirection(sky, null);
				var nightP = Tod.MemberAccess.Find(sky.GetType(), "Night")?.Get(sky);
				var atm = Tod.MemberAccess.Find(sky.GetType(), "Atmosphere")?.Get(sky);
				string Fv(object? o, string n) { try { var m = o != null ? M(o.GetType(), n) : null; return m != null && Get(m, o!) is float f ? f.ToString("F2") : "–"; } catch { return "–"; } }
				Main.Log($"Sky {h:00}:00 – sun y {sun.y:F2}, night blend {nightBlend:F2}, ref night {SkyNight}, game night {dvNight}, ref brightness {Brightness:F2}, gloom {Gloom:F2}, "
					+ $"night light {Fv(nightP, "LightIntensity")}, mie {Fv(atm, "MieMultiplier")}, fogginess {Fv(atm, "Fogginess")}, brightness {Fv(atm, "Brightness")}");
			}
			catch { }
		}

		private static void SetMix(object o, string n, object value)
		{
			if (nightBlend > 0.001f)
			{
				try
				{
					var m = M(o.GetType(), n);
					object? cur = m != null ? Get(m, o) : null;
					if (cur is float cf && value is float vf) value = Mathf.Lerp(vf, cf, nightBlend);
					else if (cur is Color cc && value is Color vc) value = Color.Lerp(vc, cc, nightBlend);
				}
				catch { }
			}
			SetMember(o, n, value);
		}

		internal static void ApplyScattering(Component sky)
		{
			if (!HasReference || !Main.Settings.neutralSky)
				return;
			nightBlend = NightBlend(sky);
			var atm = Tod.MemberAccess.Find(sky.GetType(), "Atmosphere")?.Get(sky);
			if (atm == null)
				return;
			SetMix(atm, "Directionality", Directionality);
			SetMix(atm, "MieMultiplier", Mie);
			SetMix(atm, "RayleighMultiplier", Rayleigh);
			SetMix(atm, "Brightness", Brightness * (1f - 0.85f * StormDark));		// Unwetter: Himmel deutlich dunkler
			SetMix(atm, "Fogginess", Fogginess);

			// Nachts streut die Atmosphäre das Mondlicht als hellen Schein in den Horizont (mit Vanilla-Wolken verdeckt
			// die Wolkenschicht das). Ohne Vanilla-Wolken: Streuung (Mie), Dunst und Helligkeit nachts zurücknehmen.
			Vector3 sun = WeatherState.SunDirection(sky, null);
			if (sun != Vector3.up)
			{
				float night = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.02f, -0.12f, sun.y));
				if (night > 0.001f)
				{
					MulMember(atm, "MieMultiplier", Mathf.Lerp(1f, 0.08f, night));
					MulMember(atm, "Fogginess", Mathf.Lerp(1f, 0.08f, night));
					MulMember(atm, "Brightness", Mathf.Lerp(1f, 0.65f, night));
				}
			}
		}

		internal static void ApplyOther(Component sky)
		{
			if (!HasReference)
				return;
			var s = Main.Settings;
			nightBlend = NightBlend(sky);
			if (s.neutralSky)
			{
				float skyDark = 1f - 0.55f * StormDark;
				SetMix(sky, "SunSkyColor", SkyDay * skyDark);
				SetMix(sky, "MoonSkyColor", SkyNight * skyDark);
				Vector3 sunN = WeatherState.SunDirection(sky, null);
				if (sunN != Vector3.up)
				{
					float deep = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.02f, -0.12f, sunN.y));
					if (deep > 0.001f)
						MulColor(sky, "MoonSkyColor", Mathf.Lerp(1f, 0.7f, deep));
				}
			}
			ApplyCelestial(sky, s);
			if (s.neutralLight)
			{
				// wie WeatherPresetManager.UpdateRest, nur mit den Werten der klaren Referenz
				var mgr = DV.WeatherSystem.WeatherDriver.Instance?.manager;
				bool dim = mgr == null || mgr.dimLightByClouds;
				float dimFactor = dim && mgr != null ? Mathf.InverseLerp(mgr.cloudCoverageDimmingEnd, mgr.cloudCoverageDimmingStart, CloudCoverage) : 1f;
				float sd = StormDark;
				float light = LightIntensity * dimFactor * (1f - sd);
				SetMix(sky, "AmbientColor", Ambient * (1f - 0.5f * sd));
				foreach (var part in new[] { "Day", "Night" })
				{
					var p = Tod.MemberAccess.Find(sky.GetType(), part)?.Get(sky);
					if (p == null)
						continue;
					SetMix(p, "LightIntensity", light);
					SetMix(p, "AmbientMultiplier", AmbientMult * (1f - 0.7f * sd));
					SetMix(p, "SkyIntensity", SkyIntensity * (1f - 0.6f * sd));
					SetMix(p, "EquatorIntensity", EquatorIntensity);
					SetMix(p, "GroundIntensity", GroundIntensity);
				}
			}

			// Nachts: Mondlicht etwas stärker, Umgebungslicht etwas schwächer → Mondschatten werden sichtbar.
			// Nur Night-Parameter (tagsüber nutzt TOD Day). DV schreibt die Werte bei jedem Event neu → kein Aufschaukeln.
			if (s.shadows && s.moonShadows && s.moonContrast > 0.001f)
			{
				var night = Tod.MemberAccess.Find(sky.GetType(), "Night")?.Get(sky);
				if (night != null)
				{
					// DV setzt das Mondlicht auf 0 → ohne Grundwert gibt es nichts, was Wolken abschatten könnten.
					// Daher: Mondlicht mindestens 0,15 × Kontrast (100 % → 0,15; 250 % → 0,375), Umgebungslicht etwas weniger.
					// tiefer Mond → weniger Mondlicht (vermeidet hellen Schein am Horizont beim Mondauf-/-untergang)
					Vector3 sunD = WeatherState.SunDirection(sky, null);
					float moonUp = Mathf.Clamp01(WeatherState.MoonDirection(sky, sunD).y * 4f);
					float c = s.moonContrast * (1f - 0.7f * Gloom) * moonUp;		// bei Regen kaum Mondlicht
					// Mondlicht NICHT vervielfachen: TOD streut das Licht in Atmosphäre und Dunst → heller Schein am
					// Horizont auf der Mondseite (vor allem bei Dunst/Nebel). Daher ein fester, schwacher Wert:
					// 100 % → 0,06 · 150 % → 0,09 · 250 % → 0,15 (das Spiel setzt teils 0, teils über 0,5)
					var mLi = M(night.GetType(), "LightIntensity");
					if (mLi != null)
						Set(mLi, night, 0.06f * c);
					MulMember(night, "AmbientMultiplier", 1f / (1f + 0.45f * c));	// 250 % → ×0,47
				}
			}

			if (Main.DebugOn)
				LogHourly(sky);		// nach allen Änderungen → zeigt die Werte, die wirklich gelten
		}

		// Sonne/Mond hinter dem Unwetter: Scheibe und Halo werden mit Regen/Gewitter schwächer, bei vollem Unwetter
		// unsichtbar. Originalwerte werden einmal gemerkt und beim Abschalten zurückgeschrieben.
		private static object? sunParams, moonParams;
		private static float sunMeshOrig = -1f, moonMeshOrig = -1f, moonHaloOrig = -1f;
		internal static float CelestialVisibility { get; private set; } = 1f;

		private static void ApplyCelestial(Component sky, WeatherReworkSettings s)
		{
			float vis = 1f;
			if (s.neutralSky)
				vis = Mathf.Clamp01(1f - (0.6f * Gloom + 0.6f * StormDark));
			CelestialVisibility = vis;
			try
			{
				if (sunParams == null)
				{
					sunParams = Tod.MemberAccess.Find(sky.GetType(), "Sun")?.Get(sky);
					moonParams = Tod.MemberAccess.Find(sky.GetType(), "Moon")?.Get(sky);
					sunMeshOrig = ReadF(sunParams, "MeshBrightness");
					moonMeshOrig = ReadF(moonParams, "MeshBrightness");
					moonHaloOrig = ReadF(moonParams, "HaloBrightness");
					Main.Log($"Sun/moon params: sun {sunMeshOrig:F2}, moon {moonMeshOrig:F2}, halo {moonHaloOrig:F2}");
				}
				if (sunParams != null && sunMeshOrig >= 0f) SetMember(sunParams, "MeshBrightness", sunMeshOrig * vis);
				ApplySunGlare(vis);
				if (moonParams != null && moonMeshOrig >= 0f) SetMember(moonParams, "MeshBrightness", moonMeshOrig * vis);
				if (moonParams != null && moonHaloOrig >= 0f) SetMember(moonParams, "HaloBrightness", moonHaloOrig * vis);
			}
			catch { }
		}

		// Die sichtbare Sonne in DV ist der Sonnen-Glanz des WeatherPresetManager (TOD-Sonnenscheibe ist aus, MeshBrightness 0).
		// DV setzt in UpdateRest bei jedem Event: sunGlare.material._Brightness = 1 − Nebel, und die Sonnenstrahlen
		// (Post-Processing) aus dem Wetter. Unser Handler läuft direkt danach → Wert des Spiels × Sichtbarkeit.
		private static readonly int idBrightness = Shader.PropertyToID("_Brightness");
		private static object? shaftParam;
		private static PropertyInfo? shaftValue;
		private static bool shaftSearched;

		private static void ApplySunGlare(float vis)
		{
			var mgr = DV.WeatherSystem.WeatherDriver.Instance?.manager;
			if (mgr == null)
				return;
			var glare = mgr.sunGlare;
			if (glare != null && glare.sharedMaterial != null && glare.sharedMaterial.HasProperty(idBrightness))
			{
				var mat = glare.material;		// dieselbe Instanz, die DV beschreibt
				mat.SetFloat(idBrightness, mat.GetFloat(idBrightness) * vis);
				glare.enabled = vis > 0.01f;
			}

			if (!shaftSearched)
			{
				shaftSearched = true;
				var shafts = mgr.GetType().GetField("sunShafts", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(mgr);
				if (shafts != null)
				{
					shaftParam = shafts.GetType().GetField("sunShaftIntensity", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(shafts);
					shaftValue = shaftParam?.GetType().GetProperty("value") ;
				}
				Main.Log($"Sun glare: {(glare != null ? glare.name : "none")}, sun shafts: {(shaftValue != null ? "ok" : "not found")}");
			}
			if (shaftParam != null && shaftValue != null && shaftValue.GetValue(shaftParam) is float sv)
				shaftValue.SetValue(shaftParam, sv * vis);
		}

		internal static void RestoreCelestial()
		{
			try
			{
				var glare = DV.WeatherSystem.WeatherDriver.Instance?.manager?.sunGlare;
				if (glare != null) glare.enabled = true;
			}
			catch { }
			try
			{
				if (sunParams != null && sunMeshOrig >= 0f) SetMember(sunParams, "MeshBrightness", sunMeshOrig);
				if (moonParams != null && moonMeshOrig >= 0f) SetMember(moonParams, "MeshBrightness", moonMeshOrig);
				if (moonParams != null && moonHaloOrig >= 0f) SetMember(moonParams, "HaloBrightness", moonHaloOrig);
			}
			catch { }
			sunParams = moonParams = null;
			sunMeshOrig = moonMeshOrig = moonHaloOrig = -1f;
		}

		private static float ReadF(object? o, string n)
		{
			if (o == null) return -1f;
			var m = M(o.GetType(), n);
			return m != null && Get(m, o) is float f ? f : -1f;
		}

		private static void MulColor(object o, string n, float factor)
		{
			try
			{
				var m = M(o.GetType(), n);
				if (m != null && Get(m, o) is Color c)
					Set(m, o, new Color(c.r * factor, c.g * factor, c.b * factor, c.a));
			}
			catch { }
		}

		private static void MulMember(object o, string n, float factor)
		{
			try
			{
				var m = M(o.GetType(), n);
				if (m != null && Get(m, o) is float f)
					Set(m, o, f * factor);
			}
			catch { }
		}

		// =========================
		// REFLECTION-HELFER (Member werden zwischengespeichert)
		// =========================
		private static readonly Dictionary<(Type, string), MemberInfo?> cache = new();

		private static MemberInfo? M(Type t, string n)
		{
			if (cache.TryGetValue((t, n), out var m))
				return m;
			m = (MemberInfo?)t.GetField(n, Any) ?? t.GetProperty(n, Any);
			cache[(t, n)] = m;
			return m;
		}

		private static object? Get(MemberInfo m, object o) => m is FieldInfo f ? f.GetValue(o) : (m as PropertyInfo)?.GetValue(o, null);

		private static void Set(MemberInfo m, object o, object? v)
		{
			if (m is FieldInfo f) f.SetValue(o, v);
			else if (m is PropertyInfo p && p.CanWrite) p.SetValue(o, v, null);
		}

		private static float F(object o, string n)
		{
			var m = M(o.GetType(), n);
			var v = m != null ? Get(m, o) : null;
			return v != null ? Convert.ToSingle(v) : 0f;
		}

		private static Color C(object o, string n)
		{
			var m = M(o.GetType(), n);
			return m != null && Get(m, o) is Color c ? c : Color.white;
		}

		private static void SetMember(object o, string n, object v)
		{
			try
			{
				var m = M(o.GetType(), n);
				if (m != null)
					Set(m, o, v);
			}
			catch { }
		}
	}
}
