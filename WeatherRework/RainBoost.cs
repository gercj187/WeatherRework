//FILE:		RainBoost.cs

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace WeatherRework
{
	// =========================
	// REGENSTÄRKE
	// =========================
	// Das Spiel (DV.Rain.RainParticles) setzt in jedem Update:
	//     emission.rateOverTimeMultiplier = system.emissionRate * RainValue * globalEmissionMultiplier
	// emissionRate ist der beim Start gemerkte Grundwert. Diesen Grundwert multiplizieren wir → das Spiel rechnet
	// selbst mit der höheren Menge weiter (kein Gegeneinander-Setzen). Höchstzahl der Partikel wird mit angehoben.
	//
	// Tropfen auf Scheiben / Pfützen-Ringe: WeatherDriver setzt jedes Frame RainRipples.rainAmount = RainValue
	// (globaler Shader-Wert _rainAmount). Wir verstärken ihn danach (LateUpdate, vor dem Rendern).
	//
	// Wind: Regen fällt schräg (bis 45°), siehe ApplyWind.
	// Nur visuell, nichts wird gespeichert; beim Abschalten werden die Grundwerte zurückgesetzt.
	// Läuft NACH allen normalen Skripten (auch nach DV.Rain.RainParticles.Update, das die Partikelwerte jedes Frame
	// neu setzt), aber noch VOR der Partikel-Simulation des Frames (die startet vor LateUpdate).
	[DefaultExecutionOrder(10000)]
	internal sealed class RainBoost : MonoBehaviour
	{
		private sealed class Entry
		{
			public DV.Rain.RainParticles Rp = null!;
			public float[] BaseRate = new float[0];
			public int[] BaseMax = new int[0];
			public float Applied = 1f;
			// Wind-Schräge
			public float[] FallSpeed = new float[0];		// gemessene Fallgeschwindigkeit (m/s), 0 = noch nicht gemessen
			public float[] BaseX = new float[0], BaseZ = new float[0], SetX = new float[0], SetZ = new float[0];
			public bool[] WeEnabled = new bool[0];
		}

		private static readonly ParticleSystem.Particle[] sample = new ParticleSystem.Particle[64];
		internal static float TiltDeg { get; private set; }
		internal const float GameWindMax = 10f;		// Wind-Regler des Spiels: 0…10

		private readonly List<Entry> entries = new List<Entry>();
		private float nextScan;

		internal static int Found { get; private set; }

		internal static RainBoost Create(GameObject host) => host.AddComponent<RainBoost>();

		private void Scan()
		{
			entries.RemoveAll(e => e.Rp == null);
			// RainParticles schaltet sein Objekt bei trockenem Wetter ab → auch inaktive suchen
			foreach (var rp in Resources.FindObjectsOfTypeAll<DV.Rain.RainParticles>())
			{
				if (rp == null || !rp.gameObject.scene.IsValid() || entries.Exists(e => e.Rp == rp))
					continue;
				var arr = rp.particleSystems;
				if (arr == null || arr.Length == 0)
					continue;
				bool started = false;
				for (int i = 0; i < arr.Length; i++)
					if (arr[i].emissionRate > 0f)
						started = true;
				if (!started)
					continue;		// Start() noch nicht gelaufen → später nochmal

				int n = arr.Length;
				var e = new Entry
				{
					Rp = rp, BaseRate = new float[n], BaseMax = new int[n], FallSpeed = new float[n],
					BaseX = new float[n], BaseZ = new float[n], SetX = new float[n], SetZ = new float[n], WeEnabled = new bool[n]
				};
				for (int i = 0; i < n; i++) { e.SetX[i] = float.NaN; e.SetZ[i] = float.NaN; }
				for (int i = 0; i < arr.Length; i++)
				{
					e.BaseRate[i] = arr[i].emissionRate;
					e.BaseMax[i] = arr[i].system != null ? arr[i].system.main.maxParticles : 0;
				}
				entries.Add(e);
				Main.Info($"Rain particles found: {rp.name} ({arr.Length} system(s))");
			}
			Found = entries.Count;
		}

		private void Update()
		{
			UpdateWindows();
			ApplyWind();		// hier statt in LateUpdate: sonst rechnen die Partikel schon mit den Werten des Spiels
			if (Time.unscaledTime >= nextScan)
			{
				nextScan = Time.unscaledTime + (Found == 0 ? 2f : 10f);
				Scan();
			}
			Apply(Main.ModEnabled ? Main.Settings.rainBoost : 1f);
		}

		private void LateUpdate()
		{
			// nach WeatherDriver.Update (setzt rainAmount = RainValue), vor dem Rendern
			if (!Main.ModEnabled)
				return;
			float boost = Main.Settings.rainBoost;
			if (boost > 1.001f && Main.Settings.skyClouds && WeatherState.HasCurrent && DV.WeatherSystem.WeatherDriver.Instance != null)
				RainRipples.rainAmount = WeatherState.Current.Rain * boost;		// setzen statt multiplizieren → kein Aufschaukeln
		}

		private void Apply(float boost)
		{
			foreach (var e in entries)
			{
				if (e.Rp == null || Mathf.Abs(e.Applied - boost) < 0.001f)
					continue;
				var arr = e.Rp.particleSystems;
				for (int i = 0; i < arr.Length && i < e.BaseRate.Length; i++)
				{
					arr[i].emissionRate = e.BaseRate[i] * boost;
					if (arr[i].system != null && e.BaseMax[i] > 0)
					{
						var main = arr[i].system.main;
						main.maxParticles = Mathf.Max(1, Mathf.RoundToInt(e.BaseMax[i] * boost));
					}
				}
				e.Applied = boost;
			}
		}

		// =========================
		// REGEN SCHRÄG IM WIND
		// =========================
		// Das Spiel gibt den Tropfen bei fahrendem Zug eine waagerechte Geschwindigkeit (velocityOverLifetime x/z,
		// in jedem Update neu gesetzt). Wir addieren danach den Wind: waagerecht = Fallgeschwindigkeit × tan(Winkel),
		// Winkel bis 45° bei "Wind für 45°". Setzt das Spiel den Wert nicht neu, wird nicht aufaddiert (Basis-Erkennung).
		private void ApplyWind()
		{
			var s = Main.Settings;
			var field = CloudController.Current?.Field;
			bool on = Main.ModEnabled && s.rainWind && field != null;
			Vector2 dir = field != null ? field.DriftDir : Vector2.zero;
			float tilt = 0f;
			if (on)
			{
				WeatherState.Wind(out _, out float speed);
				tilt = 45f * Mathf.Clamp01(speed / GameWindMax);		// 45° erst bei maximalem Wind des Spiels
			}
			TiltDeg = tilt;
			float tan = Mathf.Tan(tilt * Mathf.Deg2Rad);

			foreach (var e in entries)
			{
				if (e.Rp == null)
					continue;
				var arr = e.Rp.particleSystems;
				for (int i = 0; i < arr.Length && i < e.FallSpeed.Length; i++)
				{
					var ps = arr[i].system;
					if (ps == null || !ps.gameObject.activeInHierarchy)
						continue;

					if (e.FallSpeed[i] <= 0f && ps.particleCount >= 20)
						e.FallSpeed[i] = MeasureFallSpeed(ps);
					float fall = e.FallSpeed[i] > 0f ? e.FallSpeed[i] : 8f;

					var vol = ps.velocityOverLifetime;
					if (!vol.enabled)
					{
						if (!on || tilt <= 0.01f)
							continue;
						vol.enabled = true;
						vol.space = ParticleSystemSimulationSpace.World;
						vol.x = new ParticleSystem.MinMaxCurve(0f);
						vol.y = new ParticleSystem.MinMaxCurve(0f);
						vol.z = new ParticleSystem.MinMaxCurve(0f);
						e.WeEnabled[i] = true;
						e.BaseX[i] = e.BaseZ[i] = 0f;
						e.SetX[i] = e.SetZ[i] = 0f;
					}

					var cx = vol.x;
					var cz = vol.z;
					if (cx.mode != ParticleSystemCurveMode.Constant && cx.mode != ParticleSystemCurveMode.TwoConstants)
						continue;		// eigene Kurven des Spiels nicht anfassen

					float curX = cx.constantMax, curZ = cz.constantMax;
					if (float.IsNaN(e.SetX[i]) || Mathf.Abs(curX - e.SetX[i]) > 0.001f) e.BaseX[i] = curX;		// Spiel hat neu gesetzt
					if (float.IsNaN(e.SetZ[i]) || Mathf.Abs(curZ - e.SetZ[i]) > 0.001f) e.BaseZ[i] = curZ;

					float wx = on ? dir.x * fall * tan : 0f;
					float wz = on ? dir.y * fall * tan : 0f;
					float nx = e.BaseX[i] + wx, nz = e.BaseZ[i] + wz;
					cx.constantMin = nx; cx.constantMax = nx; if (cx.mode == ParticleSystemCurveMode.Constant) cx.constant = nx;
					cz.constantMin = nz; cz.constantMax = nz; if (cz.mode == ParticleSystemCurveMode.Constant) cz.constant = nz;
					vol.x = cx;
					vol.z = cz;
					e.SetX[i] = nx;
					e.SetZ[i] = nz;
				}
			}
		}

		private static float MeasureFallSpeed(ParticleSystem ps)
		{
			int n = ps.GetParticles(sample);
			float sum = 0f;
			int c = 0;
			for (int i = 0; i < n; i++)
			{
				float vy = -sample[i].totalVelocity.y;
				if (vy > 0.5f) { sum += vy; c++; }
			}
			float v = c > 0 ? sum / c : 8f;
			Main.Log($"Rain fall speed {ps.name}: {v:F1} m/s");
			return v;
		}

		private void RestoreWind()
		{
			foreach (var e in entries)
			{
				if (e.Rp == null)
					continue;
				var arr = e.Rp.particleSystems;
				for (int i = 0; i < arr.Length && i < e.FallSpeed.Length; i++)
				{
					var ps = arr[i].system;
					if (ps == null)
						continue;
					try
					{
						var vol = ps.velocityOverLifetime;
						if (e.WeEnabled[i])
						{
							vol.enabled = false;
							e.WeEnabled[i] = false;
						}
						else if (!float.IsNaN(e.SetX[i]))
						{
							var cx = vol.x; cx.constantMin = cx.constantMax = e.BaseX[i]; vol.x = cx;
							var cz = vol.z; cz.constantMin = cz.constantMax = e.BaseZ[i]; vol.z = cz;
						}
						e.SetX[i] = e.SetZ[i] = float.NaN;
					}
					catch { }
				}
			}
		}

		// =========================
		// TROPFEN AUF DEN SCHEIBEN
		// =========================
		// DV.Rain.Window: Tropfen pro Scheibe = dropletsBuffer.count × rainAmount × dropletCountMultiplier
		// (dropletCountMultiplier = 1 nur bei höchster Regenqualität). Der Puffer wird beim Erstellen der Scheibe aus
		// WindowSettings.maxDropletCountPerSquareMeter × Fläche angelegt → bei 100 % Regen ist er schon voll.
		// Daher: maxDropletCountPerSquareMeter vervielfachen und die Puffer bestehender Scheiben neu anlegen (Reflexion,
		// wie Window.SetupSimulation). Zusätzlich kommen die Tropfen nach dem Wischen schneller wieder (respawnRate).
		private const float WindowFactorMax = 6f;		// Leistung: höchstens ×6 Tropfen auf den Scheiben
		private float nextWindowCheck;
		private DV.Rain.WindowSettings? winSettings;
		private int origMaxPerM2 = -1;
		private float origRespawnMax, origRespawnMin;
		private float appliedWindowFactor = 1f;
		private static FieldInfo? fBuffer, fK1, fK2, fK3, fK4;
		private static MethodInfo? mSetStuff, mReset;
		private static bool windowReflectionOk, windowReflectionTried;
		internal static int WindowsResized { get; private set; }

		private static void FindWindowReflection()
		{
			if (windowReflectionTried)
				return;
			windowReflectionTried = true;
			const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
			var t = typeof(DV.Rain.Window);
			fBuffer = t.GetField("dropletsBuffer", F);
			fK1 = t.GetField("DropletRenderClearKernel", F);
			fK2 = t.GetField("DropletSimulationKernel", F);
			fK3 = t.GetField("DropletRenderKernel", F);
			fK4 = t.GetField("CopyOverRenderTextureKernel", F);
			mSetStuff = t.GetMethod("SetStuff", F);
			mReset = t.GetMethod("ResetDropletsPosition", F);
			windowReflectionOk = fBuffer != null && fK1 != null && fK2 != null && fK3 != null && fK4 != null && mSetStuff != null && mReset != null;
			if (!windowReflectionOk)
				Main.Warn("Window droplets: game code changed – drop count on windows is not boosted.");
		}

		private void UpdateWindows()
		{
			if (Time.unscaledTime < nextWindowCheck)
				return;
			nextWindowCheck = Time.unscaledTime + 2f;

			float factor = Main.ModEnabled ? Mathf.Clamp(Main.Settings.rainBoost, 1f, WindowFactorMax) : 1f;
			try
			{
				if (winSettings == null)
				{
					winSettings = DV.Utils.SingletonBehaviour<DV.Rain.WindowSettings>.Instance;
					if (winSettings == null)
						return;
					origMaxPerM2 = winSettings.maxDropletCountPerSquareMeter;
					origRespawnMax = winSettings.respawnRateMaxRain;
					origRespawnMin = winSettings.respawnRateMinRain;
					Main.Log($"Window droplets: {origMaxPerM2}/m², respawn {origRespawnMin}…{origRespawnMax}");
				}
				if (Mathf.Abs(factor - appliedWindowFactor) > 0.001f)
				{
					winSettings.maxDropletCountPerSquareMeter = Mathf.RoundToInt(origMaxPerM2 * factor);
					winSettings.respawnRateMaxRain = origRespawnMax * Mathf.Min(factor, 3f);
					winSettings.respawnRateMinRain = origRespawnMin * Mathf.Min(factor, 3f);
					appliedWindowFactor = factor;
				}
				ResizeWindowBuffers(winSettings.maxDropletCountPerSquareMeter);
			}
			catch (Exception e)
			{
				Main.Warn("Window droplets: " + e.Message);
				nextWindowCheck = Time.unscaledTime + 30f;
			}
		}

		private static void ResizeWindowBuffers(int perM2)
		{
			FindWindowReflection();
			if (!windowReflectionOk)
				return;
			var mgr = DV.Utils.SingletonBehaviour<DV.Rain.WindowSimulationManager>.Instance;
			if (mgr == null || mgr.windows == null)
				return;
			foreach (var w in mgr.windows)
			{
				if (w == null || !w.simulate)
					continue;
				int want = Mathf.Max(1, (int)(perM2 * w.sizeInMeters.x * w.sizeInMeters.y) / 8 * 8);
				var old = fBuffer!.GetValue(w) as ComputeBuffer;
				if (old == null || old.count == want)
					continue;
				var nb = new ComputeBuffer(want, old.stride);
				fBuffer.SetValue(w, nb);
				old.Release();
				foreach (var k in new[] { fK1!, fK2!, fK3!, fK4! })
					mSetStuff!.Invoke(w, new object[] { (int)k.GetValue(w) });
				mReset!.Invoke(w, null);
				WindowsResized++;
			}
		}

		private void RestoreWindows()
		{
			try
			{
				if (winSettings != null && origMaxPerM2 > 0)
				{
					winSettings.maxDropletCountPerSquareMeter = origMaxPerM2;
					winSettings.respawnRateMaxRain = origRespawnMax;
					winSettings.respawnRateMinRain = origRespawnMin;
					appliedWindowFactor = 1f;
					ResizeWindowBuffers(origMaxPerM2);
				}
			}
			catch { }
		}

		private void OnDisable()
		{
			Apply(1f);
			RestoreWind();
			RestoreWindows();
		}

		private void OnDestroy()
		{
			Apply(1f);
			RestoreWind();
			RestoreWindows();
		}
	}
}
