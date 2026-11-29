//FILE:		WeatherState.cs

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace WeatherRework
{
	// =========================
	// WETTER, WIND, SONNE (nur lesen – die Mod verändert das Wetter des Spiels nicht)
	// =========================
	//   Bedeckung  → TOD_Sky.Clouds.Coverage (0 = bestes Wetter, 1 = dichte Wolkendecke), setzt das Wettersystem von DV
	//   Wind       → TOD_Animation.WindDegrees / WindSpeed (damit ziehen auch die Vanilla-Wolken)
	//   Sonne/Mond → TOD_Sky.SunDirection / MoonDirection, sonst Richtung des Sonnenlichts
	//   Regen/Gewitter jetzt → WeatherDriver.CurrentChungusState (rainValue, thunderValue)
	//   Vorhersage → WeatherForecaster.weatherForecastData (alle 0,2 h für 24 h ab 6 Uhr, je dateTime, rainValue,
	//                thunderValue, currentLow.cloudCoverage) – dieselben Daten, aus denen DV die Vorhersage im Stationsbüro macht
	// Alles per Reflection, einmal gesucht und zwischengespeichert. Fehlt etwas, gibt es einen Ersatzwert und eine Logzeile.
	internal static class WeatherState
	{
		private static Component? anim;
		private static Tod.MemberAccess? windDeg, windSpeed, sunDirMember, moonDirMember;
		private static Component? boundSky;

		internal static bool WindFound => anim != null && windDeg != null && windSpeed != null;
		internal static bool SunFound => sunDirMember != null;

		/// <summary>
		/// Bedeckung des Spiels 0…1 – direkt aus dem Wettersystem (WeatherPresetManager: cloudCoverageOverride ?? LerpedSnapshot.cloudCoverage,
		/// genau das, was der Sandbox-Editor verstellt). Ersatz: Wert in TOD.
		/// </summary>
		internal static float Coverage(Component sky)
		{
			if (gameCoverageValid)
				return gameCoverage;
			try
			{
				var clouds = Tod.Clouds(sky);
				if (clouds != null && Tod.Coverage != null)
					return Mathf.Clamp01(Tod.Coverage.Get(clouds));
			}
			catch { }
			return 0.3f;
		}

		/// <summary>Sturmanteil 0…1 aus der Bedeckung (ab ~55 % beginnt es dunkler zu werden).</summary>

		internal static void Bind(Component sky)
		{
			if (boundSky == sky)
				return;
			boundSky = sky;

			anim = null;
			foreach (var c in sky.GetComponentsInChildren<Component>(true))
			{
				if (c != null && c.GetType().Name == "TOD_Animation")
				{
					anim = c;
					break;
				}
			}

			if (anim != null)
			{
				windDeg = Tod.MemberAccess.Find(anim.GetType(), "WindDegrees");
				windSpeed = Tod.MemberAccess.Find(anim.GetType(), "WindSpeed");
			}

			sunDirMember = Tod.MemberAccess.Find(sky.GetType(), "SunDirection");
			moonDirMember = Tod.MemberAccess.Find(sky.GetType(), "MoonDirection");

			Main.Info($"Wind source: {(WindFound ? "TOD_Animation" : "not found (fallback 250°, 6 m/s)")}, sun direction: {(SunFound ? "TOD_Sky.SunDirection" : "light transform")}");
		}

		/// <summary>Wind des Spiels: Richtung in Grad und Geschwindigkeit (Rohwert von TOD).</summary>
		private static bool loggedWind;

		internal static void Wind(out float degrees, out float speed)
		{
			degrees = 250f;
			speed = 6f;
			if (!WindFound)
				return;
			try
			{
				// DV: WindSpeed ist ein OverridableValue<float> (Sandbox-Regler) → wirksamen Wert auspacken.
				// (Vorher wurde er nie gelesen → Wolken zogen immer mit dem Ersatzwert 6.)
				degrees = ReadFloat(anim!, "WindDegrees");
				speed = Mathf.Max(0f, ReadFloat(anim!, "WindSpeed"));
				if (!loggedWind)
				{
					loggedWind = true;
					Main.Info($"Wind: {degrees:F0}°, speed {speed:F2}");
				}
			}
			catch { }
		}

		internal static Vector3 SunDirection(Component sky, Light? light)
		{
			try
			{
				if (sunDirMember != null && sunDirMember.Get(sky) is Vector3 v && v.sqrMagnitude > 0.5f)
					return v.normalized;
			}
			catch { }
			return light != null ? -light.transform.forward : Vector3.up;
		}

		internal static Vector3 MoonDirection(Component sky, Vector3 sun)
		{
			try
			{
				if (moonDirMember != null && moonDirMember.Get(sky) is Vector3 v && v.sqrMagnitude > 0.5f)
					return v.normalized;
			}
			catch { }
			return -sun;
		}

		// =========================
		// REGEN, GEWITTER, VORHERSAGE
		// =========================
		internal struct Sample
		{
			public float Coverage, Rain, Thunder;
		}

		private const BindingFlags AnyInst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
		private static bool reflSearched;
		private static MemberInfo? currentStateMember;
		private static MethodInfo? linearTimeMethod;
		private static Type? forecasterType;
		private static PropertyInfo? forecasterInstance;
		private static FieldInfo? forecastDataField;

		// Vorhersage als einfache Arrays (bei jeder neuen Vorhersage einmal umgerechnet)
		private static float[] fTime = Array.Empty<float>(), fCov = Array.Empty<float>(), fRain = Array.Empty<float>(), fThunder = Array.Empty<float>();
		private static object? cachedList;
		private static int cachedCount = -1;
		private static float nextRefresh;
		private static Sample current;
		private static bool currentValid;
		private static float linearNow = float.NaN;

		internal static bool ForecastAvailable => fTime.Length > 1;
		internal static Sample Current => currentValid ? current : default;
		internal static bool HasCurrent => currentValid;
		private static float ThunderMax = 0.6f;

		private static void SearchReflection()
		{
			if (reflSearched)
				return;
			reflSearched = true;
			try
			{
				var driverType = typeof(DV.WeatherSystem.WeatherDriver);
				currentStateMember = (MemberInfo?)driverType.GetProperty("CurrentChungusState", AnyInst) ?? driverType.GetField("CurrentChungusState", AnyInst);
				linearTimeMethod = driverType.GetMethod("GetLinearTime", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(DateTime) }, null);

				foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
				{
					try
					{
						forecasterType = asm.GetType("DV.WeatherSystem.WeatherForecaster", false) ?? asm.GetType("WeatherForecaster", false);
						if (forecasterType != null)
							break;
					}
					catch { }
				}
				if (forecasterType != null)
				{
					forecasterInstance = forecasterType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
					forecastDataField = forecasterType.GetField("weatherForecastData", AnyInst);
				}
			}
			catch (Exception e)
			{
				Main.Warn("Weather reflection failed: " + e.Message);
			}

			Main.Info($"Weather data: current state {(currentStateMember != null ? "ok" : "missing")}, linear time {(linearTimeMethod != null ? "ok" : "missing")}, forecast {(forecastDataField != null && forecasterInstance != null ? "ok" : "missing")}");
		}

		private static float gameCoverage;
		private static bool gameCoverageValid;

		/// <summary>Einmal pro Frame: Regen/Gewitter jetzt lesen; alle 10 s prüfen, ob es eine neue Vorhersage gibt.</summary>
		internal static void Refresh()
		{
			SearchReflection();
			currentValid = false;
			try
			{
				var driver = DV.WeatherSystem.WeatherDriver.Instance;
				if (driver == null)
					return;

				// Bedeckung + Regen-Stärke wie im Wettereditor (Snapshot des WeatherPresetManager)
				gameCoverageValid = false;
				var mgr = driver.manager;
				if (mgr != null)
				{
					var snap = mgr.LerpedSnapshot;
					if (snap != null)
					{
						gameCoverage = Mathf.Clamp01(mgr.cloudCoverageOverride ?? snap.cloudCoverage);
						gameCoverageValid = true;
					}
				}

				// Regen/Gewitter sind OverridableValue<float> (Sandbox-Regler überschreiben sie) → wirksamen Wert lesen
				// (per Reflexion, damit keine zusätzliche Assembly-Referenz für OverridableValue nötig ist)
				current.Rain = Mathf.Clamp01(ReadFloat(driver, "RainValue"));
				current.Thunder = Mathf.Clamp01(ReadFloat(driver, "ThunderValue") / Mathf.Max(0.05f, driver.thunderMaxValue));
				currentValid = true;

				if (linearTimeMethod != null && driver.manager != null)
					linearNow = Convert.ToSingle(linearTimeMethod.Invoke(null, new object[] { driver.manager.DateTime }));

				ThunderMax = Mathf.Max(0.05f, driver.thunderMaxValue);

				if (Time.unscaledTime >= nextRefresh)
				{
					nextRefresh = Time.unscaledTime + 10f;
					RefreshForecast();
				}

				ClearSky.Update();
			}
			catch (Exception e)
			{
				Main.Log("Weather read failed: " + e.Message);
			}
		}

		private static void RefreshForecast()
		{
			if (forecasterInstance == null || forecastDataField == null)
				return;
			var inst = forecasterInstance.GetValue(null, null);
			if (inst == null)
				return;
			if (!(forecastDataField.GetValue(inst) is IList list) || list.Count == 0)
				return;

			// gleiche Liste mit gleicher Länge und gleichem ersten Zeitpunkt → nichts zu tun
			float first = ReadFloat(list[0], "dateTime");
			if (ReferenceEquals(list, cachedList) && list.Count == cachedCount && fTime.Length > 0 && Mathf.Approximately(fTime[0], first))
				return;

			int n = list.Count;
			var t = new float[n]; var c = new float[n]; var r = new float[n]; var th = new float[n];
			for (int i = 0; i < n; i++)
			{
				var e = list[i];
				if (e == null)
					continue;
				t[i] = ReadFloat(e, "dateTime");
				r[i] = Mathf.Clamp01(ReadFloat(e, "rainValue"));
				th[i] = Mathf.Clamp01(ReadFloat(e, "thunderValue") / ThunderMax);
				var low = ReadObject(e, "currentLow");
				c[i] = low != null ? Mathf.Clamp01(ReadFloat(low, "cloudCoverage")) : 0.3f;
			}
			fTime = t; fCov = c; fRain = r; fThunder = th;
			cachedList = list;
			cachedCount = n;
			float maxR = 0f, maxT = 0f;
			for (int i = 0; i < n; i++) { maxR = Mathf.Max(maxR, r[i]); maxT = Mathf.Max(maxT, th[i]); }
			Main.Info($"Forecast loaded: {n} samples, time {t[0]:F3}…{t[n - 1]:F3} (now {linearNow:F3}), max rain {maxR:F2}, max thunder {maxT:F2}");
		}

		/// <summary>Wetter jetzt: Bedeckung von TOD, Regen/Gewitter vom Wettersystem.</summary>
		internal static Sample Now(Component sky)
		{
			var s = currentValid ? current : default;
			s.Coverage = Coverage(sky);
			return s;
		}

		// =========================
		// HIMMEL NICHT DURCH BEDECKUNG AUFHELLEN
		// =========================
		// DV schreibt die Wolkenwerte über das Event TOD_Sky.UpdateScatteringValuesRequested (WeatherPresetManager.UpdateScattering).
		// Unser Handler hängt sich DANACH an und setzt nur die Bedeckung in TOD auf 0 → der TOD-Himmel wird bei starker Bewölkung
		// nicht mehr weiß. Das Licht dimmt DV über den Snapshot-Wert, nicht über TOD → bleibt unverändert.
		private static EventInfo? scatterEvent, otherEvent;
		private static Delegate? scatterHandler, otherHandler;
		private static Component? hookedSky;

		internal static void HookSky(Component sky)
		{
			if (hookedSky == sky)
				return;
			UnhookSky();
			try
			{
				scatterEvent = sky.GetType().GetEvent("UpdateScatteringValuesRequested", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
				if (scatterEvent == null || scatterEvent.EventHandlerType == null)
				{
					Main.Info("Sky neutralisation: event UpdateScatteringValuesRequested not found");
					return;
				}
				var mi = typeof(WeatherState).GetMethod(nameof(OnScattering), BindingFlags.Static | BindingFlags.NonPublic);
				scatterHandler = Delegate.CreateDelegate(scatterEvent.EventHandlerType, mi!);
				scatterEvent.AddEventHandler(sky, scatterHandler);

				otherEvent = sky.GetType().GetEvent("UpdateOtherValuesRequested", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
				if (otherEvent != null && otherEvent.EventHandlerType != null)
				{
					var mo = typeof(WeatherState).GetMethod(nameof(OnOther), BindingFlags.Static | BindingFlags.NonPublic);
					otherHandler = Delegate.CreateDelegate(otherEvent.EventHandlerType, mo!);
					otherEvent.AddEventHandler(sky, otherHandler);
				}
				hookedSky = sky;
				Main.Info("Sky neutralisation: hooked after weather system");
			}
			catch (Exception e)
			{
				Main.Warn("Sky neutralisation failed: " + e.Message);
			}
		}

		internal static void UnhookSky()
		{
			ClearSky.RestoreCelestial();
			try
			{
				if (hookedSky != null && scatterEvent != null && scatterHandler != null)
					scatterEvent.RemoveEventHandler(hookedSky, scatterHandler);
				if (hookedSky != null && otherEvent != null && otherHandler != null)
					otherEvent.RemoveEventHandler(hookedSky, otherHandler);
				otherHandler = null;
				// Bedeckung in TOD wieder auf den Spielwert
				if (hookedSky != null && gameCoverageValid)
				{
					var clouds = Tod.Clouds(hookedSky);
					if (clouds != null && Tod.Coverage != null)
					{
						Tod.Coverage.Set(clouds, gameCoverage);
						Tod.WriteBackClouds(hookedSky, clouds);
					}
				}
			}
			catch { }
			hookedSky = null;
		}

		private static void OnScattering()
		{
			var s = Main.Settings;
			if (hookedSky == null || !Main.ModEnabled || !s.hideVanilla || !s.neutralSky)
				return;
			try
			{
				var clouds = Tod.Clouds(hookedSky);
				if (clouds == null || Tod.Coverage == null)
					return;
				Tod.Coverage.Set(clouds, 0f);
				Tod.WriteBackClouds(hookedSky, clouds);
				ClearSky.ApplyScattering(hookedSky);
			}
			catch { }
		}

		private static void OnOther()
		{
			var s = Main.Settings;
			if (hookedSky == null || !Main.ModEnabled || !s.hideVanilla || (!s.neutralSky && !s.neutralLight))
				return;
			try
			{
				ClearSky.ApplyOther(hookedSky);
			}
			catch { }
		}

		/// <summary>
		/// Wetter in hoursAhead Spielstunden: aktuelles Wetter + die VORHERGESAGTE VERÄNDERUNG bis dahin.
		/// So gilt immer das, was gerade eingestellt ist (z. B. im Sandbox-Wettereditor), und die Vorhersage
		/// bestimmt nur, ob es besser oder schlechter wird. Ohne Vorhersage: Wetter jetzt.
		/// </summary>
		internal static Sample At(Component sky, double hoursAhead)
		{
			var now = Now(sky);
			if (hoursAhead <= 0.01 || !ForecastAvailable || float.IsNaN(linearNow))
				return now;

			if (!Interpolate(linearNow, out var fNow))
				return now;
			if (!Interpolate(linearNow + (float)(hoursAhead / 24.0), out var fThen))
				return now;

			return new Sample
			{
				Coverage = Mathf.Clamp01(now.Coverage + (fThen.Coverage - fNow.Coverage)),
				Rain = Mathf.Clamp01(now.Rain + (fThen.Rain - fNow.Rain)),
				Thunder = Mathf.Clamp01(now.Thunder + (fThen.Thunder - fNow.Thunder))
			};
		}

		private static bool Interpolate(float t, out Sample result)
		{
			result = default;
			int n = fTime.Length;
			if (n < 2 || t <= fTime[0] || t >= fTime[n - 1])
				return false;

			int i = Array.BinarySearch(fTime, t);
			if (i < 0)
				i = ~i;
			i = Mathf.Clamp(i, 1, n - 1);
			float k = Mathf.InverseLerp(fTime[i - 1], fTime[i], t);
			result.Coverage = Mathf.Lerp(fCov[i - 1], fCov[i], k);
			result.Rain = Mathf.Lerp(fRain[i - 1], fRain[i], k);
			result.Thunder = Mathf.Lerp(fThunder[i - 1], fThunder[i], k);
			return true;
		}

		private static readonly Dictionary<(Type, string), MemberInfo?> memberCache = new();

		private static MemberInfo? Member(Type t, string name)
		{
			if (memberCache.TryGetValue((t, name), out var m))
				return m;
			m = (MemberInfo?)t.GetField(name, AnyInst) ?? t.GetProperty(name, AnyInst);
			memberCache[(t, name)] = m;
			return m;
		}

		private static object? ReadObject(object o, string name)
		{
			var m = Member(o.GetType(), name);
			return m is FieldInfo f ? f.GetValue(o) : (m as PropertyInfo)?.GetValue(o, null);
		}

		private static float ReadFloat(object o, string name)
		{
			try
			{
				var v = ReadObject(o, name);
				if (v == null)
					return 0f;
				if (v is IConvertible)
					return Convert.ToSingle(v, System.Globalization.CultureInfo.InvariantCulture);
				// DV: OverridableValue<float> → wirksamer Wert (mit Sandbox-Überschreibung)
				foreach (var n in new[] { "CurrentValue", "Value", "RealValue" })
				{
					var inner = ReadObject(v, n);
					if (inner is IConvertible)
						return Convert.ToSingle(inner, System.Globalization.CultureInfo.InvariantCulture);
				}
				return 0f;
			}
			catch
			{
				return 0f;
			}
		}

		// =========================
		// EINMALIGE ÜBERSICHT ÜBER DAS WETTERSYSTEM VON DV (für spätere Vorhersage-Nutzung)
		// =========================
		private static bool dumped;

		internal static void DumpDvWeather()
		{
			if (dumped)
				return;
			dumped = true;

			try
			{
				var driver = DV.WeatherSystem.WeatherDriver.Instance;
				if (driver == null)
					return;
				Main.Info("DV WeatherDriver members: " + Describe(driver));
				if (driver.manager != null)
					Main.Info("DV weather manager members: " + Describe(driver.manager));
			}
			catch (Exception e)
			{
				Main.Log("Weather dump failed: " + e.Message);
			}
		}

		private static string Describe(object o)
		{
			const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
			var sb = new StringBuilder();
			var t = o.GetType();
			sb.Append(t.FullName).Append(" | fields: ");
			foreach (var fi in t.GetFields(f))
				sb.Append(fi.Name).Append(':').Append(fi.FieldType.Name).Append(' ');
			sb.Append("| methods: ");
			foreach (var m in t.GetMethods(f))
				if (!m.IsSpecialName)
					sb.Append(m.Name).Append('(').Append(m.GetParameters().Length).Append(") ");
			return sb.ToString();
		}
	}
}
