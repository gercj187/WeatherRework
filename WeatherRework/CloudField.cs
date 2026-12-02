//FILE:		CloudField.cs

using System;
using System.Collections.Generic;
using UnityEngine;

namespace WeatherRework
{
	// =========================
	// EINZELNE FOTO-WOLKEN AM HIMMEL
	// =========================
	// Modell: Die Wolken liegen auf einer gedachten Ebene ~2,4 km über der Kamera, verteilt auf ein Raster (1,5 km),
	// das als Ganzes mit dem Wind verschoben wird. Dadurch
	//   • ziehen ALLE Wolken in dieselbe Richtung (Wind des Spiels), kommen am Horizont hoch und gehen am anderen unter,
	//   • wirken entfernte Wolken automatisch kleiner (Perspektive), Wolken über einem groß,
	//   • gibt es keinen Sprung um 0 Uhr (die Verschiebung läuft durchgehend weiter).
	//
	// Entstehen/Vergehen nur am Horizont: Ob eine Rasterzelle eine Wolke trägt, wird genau EINMAL entschieden – wenn die
	// Zelle in den Sichtkreis (Radius 22 km) hineinzieht, also am Horizont auf der Windseite. Maßgeblich ist das Wetter
	// in diesem Moment. Schlechteres Wetter → mehr (und dunklere, größere) Wolken ziehen am Horizont auf; besseres Wetter
	// → es kommen weniger nach, die vorhandenen ziehen auf der anderen Seite ab.
	//
	// Sturmzonen: ein großräumiges, mitziehendes Rauschfeld bestimmt, wo sich schlechtes Wetter sammelt. Steigt die
	// Bedeckung, werden zuerst diese Zonen dunkel und dicht – man sieht sie in der Ferne aufziehen.
	//
	// Darstellung: eine Fläche pro Wolke (Sprites/Default, keine eigenen Shader nötig). Farbe pro Ecke (Vertex-Farben):
	// Sonnenseite hell, abgewandte Seite dunkel, Unterseite etwas dunkler, Silberrand Richtung Sonne. Nebel wird wie beim
	// Himmel von DV berechnet (gleiche Formel, gleiche Werte) und blendet die Wolken aus.
	internal sealed class CloudField : MonoBehaviour
	{
		// --- Geometrie ---
		internal const float Radius = 22000f;			// Sichtkreis (Horizont)
		private const float FadeBand = 0.22f;			// äußere 22 % des Radius: Ein-/Ausblenden am Horizont
		private const double CellSize = 1500.0;
		private const float CloudHeight = 2400f;		// über der Kamera
		private const float BaseWidthMin = 400f, BaseWidthMax = 1000f;	// Meter bei Größe x1.0
		private const float FadeSeconds = 6f;			// weiches Ein-/Ausblenden
		private const float MinDrift = 1.0f;			// m/s, damit sich der Himmel auch bei Windstille erneuert

		private static readonly float CellsInDisc = Mathf.PI * Radius * Radius / (float)(CellSize * CellSize);

		private sealed class Cell
		{
			public long Key;
			public long Cx, Cz;
			public bool HasCloud;
			public int Tex = -1;
			public float Width, Aspect, HeightOffset, JitterX, JitterZ, Storm, Yaw;
			public float Rain, Thunder, Coverage;		// angezeigtes Wetter der Wolke (weich nachgeführt)
			public float TargetRain, TargetThunder;		// beim Entstehen (bzw. nach Wettersprung) festgelegt
			public float Zone;							// Sturmzone (fest pro Zelle)
			public float Fade;			// 0…1, läuft weich
			public bool Leaving;		// verlässt den Kreis → ausblenden, dann entfernen
			public bool Retire;			// Wetter besser geworden (Sprung) → ausblenden, Zelle bleibt
			public GameObject? Go;
			public Transform? T;
			public Mesh? Mesh;
			public MeshRenderer? R;
			public Vector3 LastWorldPos;
			public float LastAlpha;
			public Vector3 UpWorld;		// aktuelle "Oben"-Richtung des Bildes (wird mitgeführt, springt nie)
		}

		private readonly Dictionary<long, Cell> cells = new();
		private readonly List<long> removeList = new();
		private readonly List<Color> colorBuffer = new();
		private List<Texture2D> textures = new();
		private Material[] materials = Array.Empty<Material>();
		private int[] texUse = Array.Empty<int>();
		private int renderQueue = 2960;

		private Component sky = null!;
		private Light? sun;
		private bool initialFill = true;
		private float builtSizeMin = -1f, builtSizeMax = -1f;

		// für neu entstehende Zellen (in LateUpdate gesetzt)
		private float windDirX, windDirZ, driftNow = 1f, baseCountNow;

		// Windverschiebung der ganzen Wolkenebene (Meter, Welt-XZ). Im MP vom Host abgeglichen.
		private double offX, offZ;
		private bool hasHostOffset;
		private double hostOffX, hostOffZ;
		private double lastGameSeconds = double.NaN;

		// geglättete Farben (gegen Flackern bei Sonnen-/Mondwechsel)
		private Color litSmooth = Color.white, shadeSmooth = Color.gray;
		internal Color LitColor => litSmooth;			// Sonnenseiten-Farbe (für Easter Eggs)
		internal Vector2 DriftDir => new Vector2(windDirX, windDirZ);	// Zugrichtung (mit "Wind umkehren")
		internal int RenderQueue => renderQueue;

		internal int CloudCount { get; private set; }
		internal int TargetCount { get; private set; }
		internal float LastCoverage { get; private set; } = -1f;
		internal float LastRain { get; private set; }
		internal float LastThunder { get; private set; }
		internal float WindDegrees { get; private set; }
		internal float WindSpeed { get; private set; }
		internal int TextureCount => textures.Count;
		internal double OffsetX => offX;
		internal double OffsetZ => offZ;
		internal Light? Sun => sun;

		internal static CloudField Create(Component todSky)
		{
			var go = new GameObject("WeatherRework.SkyClouds");
			var f = go.AddComponent<CloudField>();
			f.sky = todSky;
			f.Setup();
			return f;
		}

		private void Setup()
		{
			textures = CloudTextures.LoadSkySprites();
			var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");
			sun = FindSun();
			renderQueue = FindRenderQueue();

			materials = new Material[textures.Count];
			texUse = new int[textures.Count];
			if (shader != null)
			{
				for (int i = 0; i < textures.Count; i++)
					materials[i] = new Material(shader) { mainTexture = textures[i], name = "WeatherRework.Cloud", renderQueue = renderQueue };
			}

			WeatherState.Bind(sky);
			Main.Info($"Sky clouds: {textures.Count} cloud texture(s), shader {(shader != null ? shader.name : "MISSING")}, sun light {(sun != null ? sun.name : "not found")}, render queue {renderQueue}");
		}

		private Light? FindSun()
		{
			try
			{
				var comps = Tod.Components(sky);
				var l = comps != null ? Tod.ComponentMember<Light>(comps, "LightSource") : null;
				if (l != null)
					return l;
			}
			catch { }

			if (RenderSettings.sun != null)
				return RenderSettings.sun;

			Light? best = null;
			foreach (var l in FindObjectsOfType<Light>())
				if (l.type == LightType.Directional && (best == null || l.intensity > best.intensity))
					best = l;
			return best;
		}

		// Nach ALLEM, was der Himmel zeichnet (Atmosphäre, Sterne, Sonne, Mond) → Wolken verdecken den Mond
		private static int FindRenderQueue()
		{
			int max = 2951;
			foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
			{
				if (m == null || m.shader == null)
					continue;
				string n = m.shader.name;
				if (n.IndexOf("Time of Day", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("RealNightSky", StringComparison.OrdinalIgnoreCase) >= 0)
					max = Mathf.Max(max, m.renderQueue);
			}
			return Mathf.Clamp(max + 1, 2952, 3999);
		}

		// =========================
		// MULTIPLAYER: Windverschiebung vom Host
		// =========================
		internal void ApplyHostOffset(double x, double z)
		{
			if (!hasHostOffset)
			{
				// erste Meldung: übernehmen und Himmel neu aufbauen (sonst Sprung aller Wolken)
				offX = x;
				offZ = z;
				ClearAll();
				initialFill = true;
			}
			hasHostOffset = true;
			hostOffX = x;
			hostOffZ = z;
		}

		internal void ResetHostOffset() => hasHostOffset = false;

		internal void Rebuild()
		{
			ClearAll();
			initialFill = true;
		}

		private void ClearAll()
		{
			foreach (var c in cells.Values)
				DestroyVisual(c);
			cells.Clear();
			Array.Clear(texUse, 0, texUse.Length);
		}

		// =========================
		// JEDES FRAME
		// =========================
		private void LateUpdate()
		{
			var s = Main.Settings;
			if (!s.skyClouds || !Main.ModEnabled || materials.Length == 0)
			{
				if (cells.Count > 0)
					ClearAll();
				CloudCount = 0;
				return;
			}

			var cam = Camera.main;
			if (cam == null)
				return;

			// Größe wird beim Entstehen festgelegt → bei Änderung den Himmel neu aufbauen
			if (Mathf.Abs(s.sizeMin - builtSizeMin) > 0.001f || Mathf.Abs(s.sizeMax - builtSizeMax) > 0.001f)
			{
				if (builtSizeMin > 0f)
					Rebuild();
				builtSizeMin = s.sizeMin;
				builtSizeMax = s.sizeMax;
			}

			float dt = Mathf.Min(Time.unscaledDeltaTime, 0.25f);
			double gameSeconds = GameClock.Seconds;
			double gdt = double.IsNaN(lastGameSeconds) ? 0 : gameSeconds - lastGameSeconds;
			lastGameSeconds = gameSeconds;
			if (gdt < 0 || gdt > 600)
				gdt = 0;		// Zeitsprung (Schlafen, Laden) → nicht durchschieben

			// --- Wind ---
			WeatherState.Wind(out float deg, out float speed);
			WindDegrees = deg;
			WindSpeed = speed;
			// Wind des Spiels 0…10 (Standard 1) → Zuggeschwindigkeit der Wolken: 3 m/s + 4 m/s je Windstufe
			// (Standard ≈ 7 m/s, Maximum ≈ 43 m/s), mal "Windeinfluss"
			float drift = Mathf.Max((3f + 4f * speed) * s.windFactor, MinDrift);
			float rad = (deg + (s.windInvert ? 180f : 0f)) * Mathf.Deg2Rad;
			offX += Math.Sin(rad) * drift * gdt;
			offZ += Math.Cos(rad) * drift * gdt;
			windDirX = Mathf.Sin(rad);
			windDirZ = Mathf.Cos(rad);
			driftNow = drift;

			if (hasHostOffset)
			{
				// MP-Client: sanft zur Position des Hosts ziehen (läuft zwischen den Meldungen selbst weiter)
				double k = Math.Min(1.0, dt * 0.5);
				offX += (hostOffX - offX) * k;
				offZ += (hostOffZ - offZ) * k;
				hostOffX += Math.Sin(rad) * drift * gdt;
				hostOffZ += Math.Cos(rad) * drift * gdt;
			}

			// --- Wetter jetzt (Anzeige, Licht) ---
			WeatherState.Refresh();
			var now = WeatherState.Now(sky);
			LastCoverage = now.Coverage;
			LastRain = now.Rain;
			LastThunder = now.Thunder;
			baseCountNow = Mathf.Lerp(s.cloudsMin, Mathf.Max(s.cloudsMin, s.cloudsMax), BaseNoise(gameSeconds));
			TargetCount = Mathf.RoundToInt(s.CloudsFor(now.Coverage, baseCountNow));

			UpdateCells(cam, s);
			SmoothCellWeather(dt);
			WatchForJumps(now, cam, s);
			DrawCells(cam, now, s, dt);
			initialFill = false;
		}

		// Zufällige Grundmenge, die sich über Stunden fließend ändert (kein Sprung um Mitternacht)
		private static float BaseNoise(double gameSeconds)
		{
			double t = gameSeconds / (6 * 3600.0);
			long i = (long)Math.Floor(t);
			float f = (float)(t - i);
			f = f * f * (3f - 2f * f);
			return Mathf.Lerp(Hash01(i, 977), Hash01(i + 1, 977), f);
		}

		// =========================
		// ZELLEN: in den Kreis hinein / heraus
		// =========================
		private void UpdateCells(Camera cam, WeatherReworkSettings s)
		{
			Vector3 camPos = WorldOrigin.ToAbsolute(cam.transform.position);		// unabhängig vom Welt-Verschieben
			double ax = camPos.x - offX, az = camPos.z - offZ;		// Kamera im mitziehenden Raster
			long cx0 = (long)Math.Floor(ax / CellSize), cz0 = (long)Math.Floor(az / CellSize);
			int span = (int)Math.Ceiling(Radius / CellSize) + 1;
			float r2 = Radius * Radius;

			foreach (var c in cells.Values)
				c.Leaving = true;

			for (int dz = -span; dz <= span; dz++)
			{
				for (int dx = -span; dx <= span; dx++)
				{
					long cx = cx0 + dx, cz = cz0 + dz;
					double wx = (cx + 0.5) * CellSize - ax, wz = (cz + 0.5) * CellSize - az;
					if (wx * wx + wz * wz > r2)
						continue;

					long key = (cx * 73856093L) ^ (cz * 19349663L);
					if (cells.TryGetValue(key, out var cell))
					{
						if (cell.Cx == cx && cell.Cz == cz)
						{
							cell.Leaving = false;
							continue;
						}
						DestroyVisual(cell);		// seltene Schlüssel-Kollision: alte Zelle sauber entfernen
					}

					cells[key] = NewCell(key, cx, cz, wx, wz, s);
				}
			}

			removeList.Clear();
			foreach (var kv in cells)
			{
				var c = kv.Value;
				if (c.Retire && !c.Leaving && c.Fade <= 0.001f)
				{
					DestroyVisual(c);		// HasCloud = false, Zelle bleibt im Kreis
					c.Retire = false;
					continue;
				}
				if (!c.Leaving)
					continue;
				// erst ausblenden, dann entfernen (am Horizont, also unsichtbar)
				if (!c.HasCloud || c.Fade <= 0.001f)
				{
					DestroyVisual(c);
					removeList.Add(kv.Key);
				}
			}
			foreach (var k in removeList)
				cells.Remove(k);
		}

		private Cell NewCell(long key, long cx, long cz, double relX, double relZ, WeatherReworkSettings s)
		{
			var c = new Cell { Key = key, Cx = cx, Cz = cz };
			c.HasCloud = Decide(c, relX, relZ, s);
			if (c.HasCloud)
				SetupCloud(c, s);
			return c;
		}

		/// <summary>Wetter der Zelle festlegen und entscheiden, ob sie eine Wolke trägt.</summary>
		private bool Decide(Cell c, double relX, double relZ, WeatherReworkSettings s)
		{
			long cx = c.Cx, cz = c.Cz;

			// Wetter, das diese Wolke mitbringt: aktuelles Wetter + vorhergesagte Änderung bis zu dem Zeitpunkt,
			// an dem sie über der Kamera ankommt. Zellen auf der Windseite kommen später an → dort sieht man
			// das kommende Wetter (z. B. Regenfront) zuerst.
			c.Zone = ValueNoise(cx * CellSize / 12000.0, cz * CellSize / 12000.0, 31);		// Sturmzonen ~12 km, ziehen mit
			var w = CellWeather(c, relX, relZ, out float rain, out float thunder);
			c.TargetRain = rain; c.TargetThunder = thunder;
			if (!c.HasCloud || initialFill)
			{
				c.Rain = rain; c.Thunder = thunder;		// neue Wolke: gleich mit ihrem Wetter
			}
			c.Coverage = w.Coverage;
			c.Storm = Mathf.Max(rain, thunder);

			// Regen/Gewitter erhöhen die Bewölkung prozentual: maximal → doppelt so viel Bewölkung (Option)
			float countCoverage = w.Coverage;
			if (s.rainNeedsClouds)
				countCoverage *= (1f + w.Rain) * (1f + w.Thunder);		// Regen ×2, Gewitter ×2 → beides ×4 (skaliert)
			float target = s.CloudsFor(countCoverage, baseCountNow);
			float p = Mathf.Clamp01(target / CellsInDisc);
			return Hash01(cx, cz) < p;
		}

		private void SetupCloud(Cell c, WeatherReworkSettings s)
		{
			long cx = c.Cx, cz = c.Cz;
			c.JitterX = (Hash01(cx, cz + 7) - 0.5f) * (float)CellSize * 0.8f;
			c.JitterZ = (Hash01(cx + 7, cz) - 0.5f) * (float)CellSize * 0.8f;
			c.HeightOffset = (Hash01(cx + 3, cz + 5) - 0.5f) * 500f;
			c.Yaw = Hash01(cx + 11, cz + 13) * 360f;
			// Größe: Zufall zwischen min und max. Die Bewölkung verschiebt den Zufall: wenig Wolken → eher klein,
			// dichte Bewölkung → eher groß. Nie außerhalb von min…max.
			float r = Hash01(cx + 31, cz + 37);
			float sizeCov = s.rainNeedsClouds ? c.Coverage * (1f + c.TargetRain) * (1f + c.TargetThunder) : c.Coverage;
			float bias = Mathf.Lerp(1.8f, 0.45f, Mathf.Clamp01(sizeCov));		// Exponent < 1 → Richtung max
			// Bewölkung unter 35 %: höchstens die Mitte zwischen min und max (z. B. 2,5…8 → 2,5…5,25)
			float maxSize = Mathf.Max(s.sizeMin, s.sizeMax);
			if (sizeCov < 0.35f)
				maxSize = Mathf.Lerp(s.sizeMin, maxSize, 0.5f);
			float sizeFactor = Mathf.Lerp(s.sizeMin, maxSize, Mathf.Pow(r, bias));
			c.Width = Mathf.Lerp(BaseWidthMin, BaseWidthMax, Hash01(cx + 17, cz + 19)) * sizeFactor;

			// Wolkenbild: zufällig, aber möglichst keins, das schon am Himmel ist
			int start = (int)(Hash01(cx + 23, cz + 29) * textures.Count) % Math.Max(1, textures.Count);
			int best = start, bestUse = int.MaxValue;
			for (int i = 0; i < textures.Count; i++)
			{
				int idx = (start + i) % textures.Count;
				if (texUse[idx] < bestUse)
				{
					best = idx;
					bestUse = texUse[idx];
					if (bestUse == 0)
						break;
				}
			}
			c.Tex = best;
			texUse[best]++;
			var tex = textures[best];
			c.Aspect = tex.height > 0 ? (float)tex.width / tex.height : 2f;

			// sanft einblenden (beim Laden, beim Neu-Auswürfeln; am Horizont zusätzlich über die Entfernung)
			c.Fade = 0f;
			c.Retire = false;
		}

		// =========================
		// SPRUNGHAFTE WETTERÄNDERUNG (z. B. Sandbox-Wettereditor)
		// =========================
		// Wetter einer Wolke beim ENTSTEHEN: was laut Vorhersage herrscht, wenn sie über der Kamera ankommt.
		// Am Horizont gegen den Wind (Ankunft z. B. in 1 h) spawnen dadurch schon 1 h vor dem Unwetter Wolken mit
		// dessen Farbe – Sekunde für Sekunde etwas dunkler, so wie die Vorhersage ansteigt. Endet das Unwetter in 1 h,
		// spawnen dort wieder helle Wolken → man sieht das Ende kommen. Unterwegs ändert sich eine Wolke nicht mehr.
		private WeatherState.Sample CellWeather(Cell c, double relX, double relZ, out float rain, out float thunder)
		{
			double upwind = -(relX * windDirX + relZ * windDirZ);		// > 0: liegt gegen den Wind
			double hoursAhead = Math.Max(0.0, upwind) / Math.Max(0.5, driftNow) / 3600.0;
			var w = WeatherState.At(sky, hoursAhead);
			float r = w.Rain;
			float t = w.Thunder;
			// Sturmzonen färben etwas kräftiger, andere etwas schwächer
			float storm = Mathf.Max(r, t);
			float zoneStorm = Mathf.Clamp01((c.Zone - (1f - storm * 1.3f)) * 3f);
			rain = Mathf.Clamp01(r * Mathf.Lerp(0.75f, 1.15f, zoneStorm));
			thunder = Mathf.Clamp01(t * Mathf.Lerp(0.7f, 1.15f, zoneStorm));
			return w;
		}

		// Farbe weich nachführen – ändert sich nur, wenn der Himmel nach einem Wettersprung (Editor, Laden,
		// Zeitsprung) neu entschieden wurde. Natürliche Wetterwechsel kommen nur über neue Wolken am Horizont.
		private void SmoothCellWeather(float dt)
		{
			float k = 1f - Mathf.Exp(-dt / 4f);
			foreach (var c in cells.Values)
			{
				if (!c.HasCloud)
					continue;
				c.Rain += (c.TargetRain - c.Rain) * k;
				c.Thunder += (c.TargetThunder - c.Thunder) * k;
				c.Storm = Mathf.Max(c.Rain, c.Thunder);
			}
		}

		// Natürliche Wetterwechsel sind langsam → neue Wolken nur am Horizont. Springt das Wetter (Editor, Laden,
		// Zeitsprung), würde das sonst sehr lange dauern: dann wird der ganze Himmel neu entschieden – Wolken blenden
		// weich ein/aus, bestehende übernehmen die neuen Regen-/Gewitterfarben.
		private float watchTime = -1f, rerollAt = -1f;
		private float watchCov, watchRain, watchThunder;

		private void WatchForJumps(WeatherState.Sample now, Camera cam, WeatherReworkSettings s)
		{
			float t = Time.unscaledTime;
			if (watchTime < 0f)
			{
				watchTime = t;
				watchCov = now.Coverage; watchRain = now.Rain; watchThunder = now.Thunder;
				return;
			}

			if (t - watchTime >= 1f)
			{
				bool jump = Mathf.Abs(now.Coverage - watchCov) > 0.04f || Mathf.Abs(now.Rain - watchRain) > 0.08f || Mathf.Abs(now.Thunder - watchThunder) > 0.08f;
				if (jump)
					rerollAt = t + 1.5f;		// warten, bis der Regler losgelassen ist
				watchTime = t;
				watchCov = now.Coverage; watchRain = now.Rain; watchThunder = now.Thunder;
			}

			if (rerollAt > 0f && t >= rerollAt)
			{
				rerollAt = -1f;
				RerollAll(cam, s);
			}
		}

		private void RerollAll(Camera cam, WeatherReworkSettings s)
		{
			Vector3 camPos = WorldOrigin.ToAbsolute(cam.transform.position);
			int added = 0, removed = 0;
			foreach (var c in cells.Values)
			{
				if (c.Leaving)
					continue;
				double relX = (c.Cx + 0.5) * CellSize + offX - camPos.x;
				double relZ = (c.Cz + 0.5) * CellSize + offZ - camPos.z;
				bool had = c.HasCloud && !c.Retire;
				bool has = Decide(c, relX, relZ, s);
				if (has && !c.HasCloud)
				{
					c.HasCloud = true;
					SetupCloud(c, s);
					added++;
				}
				else if (has && c.Retire)
				{
					c.Retire = false;		// war gerade am Ausblenden → wieder einblenden
				}
				else if (!has && had)
				{
					c.Retire = true;
					removed++;
				}
			}
			Main.Log($"Weather jump → sky re-decided: +{added} / −{removed} clouds");
		}

		private void DestroyVisual(Cell c)
		{
			if (c.Tex >= 0 && c.Tex < texUse.Length && c.HasCloud)
				texUse[c.Tex] = Math.Max(0, texUse[c.Tex] - 1);
			if (c.Mesh != null)
				Destroy(c.Mesh);
			if (c.Go != null)
				Destroy(c.Go);
			c.Go = null;
			c.Mesh = null;
			c.HasCloud = false;
		}

		private void EnsureVisual(Cell c)
		{
			if (c.Go != null)
				return;
			c.Go = new GameObject("Cloud");
			c.Go.transform.SetParent(transform, false);
			c.T = c.Go.transform;
			c.Mesh = BuildGrid();
			c.Go.AddComponent<MeshFilter>().sharedMesh = c.Mesh;
			c.R = c.Go.AddComponent<MeshRenderer>();
			c.R.sharedMaterial = materials[c.Tex];
			c.R.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			c.R.receiveShadows = false;
			c.R.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
			c.R.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
		}

		// 5×4 Ecken → Farbverlauf über die Wolke (Sonnenseite / Schattenseite / Unterseite)
		private const int GX = 5, GY = 4;
		private static readonly Vector2[] gridLocal = BuildGridLocal();

		private static Vector2[] BuildGridLocal()
		{
			var v = new Vector2[GX * GY];
			for (int y = 0; y < GY; y++)
				for (int x = 0; x < GX; x++)
					v[y * GX + x] = new Vector2(x / (float)(GX - 1) - 0.5f, y / (float)(GY - 1) - 0.5f);
			return v;
		}

		private static Mesh BuildGrid()
		{
			var m = new Mesh { name = "WeatherRework.Cloud" };
			var verts = new Vector3[GX * GY];
			var uv = new Vector2[GX * GY];
			var col = new Color[GX * GY];
			for (int i = 0; i < verts.Length; i++)
			{
				verts[i] = gridLocal[i];
				uv[i] = gridLocal[i] + new Vector2(0.5f, 0.5f);
				col[i] = Color.white;
			}
			var tris = new int[(GX - 1) * (GY - 1) * 6];
			int t = 0;
			for (int y = 0; y < GY - 1; y++)
			{
				for (int x = 0; x < GX - 1; x++)
				{
					int a = y * GX + x, b = a + 1, c = a + GX, d = c + 1;
					tris[t++] = a; tris[t++] = c; tris[t++] = b;
					tris[t++] = b; tris[t++] = c; tris[t++] = d;
				}
			}
			m.vertices = verts;
			m.uv = uv;
			m.colors = col;
			m.triangles = tris;
			m.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
			m.MarkDynamic();
			return m;
		}

		// =========================
		// ZEICHNEN
		// =========================
		private void DrawCells(Camera cam, WeatherState.Sample now, WeatherReworkSettings s, float dt)
		{
			Vector3 camPos = cam.transform.position;
			float clipLimit = cam.farClipPlane * 0.98f;		// harte Grenze für die äußerste Ecke jeder Wolke
			float far = Mathf.Min(cam.farClipPlane * 0.85f, 30000f);
			float near = far * 0.60f;
			float fogDist = Mathf.Min(cam.farClipPlane * 0.665f, 20000f);	// Nebel wie bisher an derselben Stelle messen

			Vector3 sunDir = WeatherState.SunDirection(sky, sun);
			Vector3 moonDir = WeatherState.MoonDirection(sky, sunDir);
			SkyPalette.Colors(sunDir, moonDir, GameClock.HourOfDay, s.colorStrength, out Color lit, out Color shade);

			// gegen Flackern (Licht springt z. B. von Sonne auf Mond): Farben über ~3 s glätten
			float k = 1f - Mathf.Exp(-dt / 3f);
			litSmooth = Color.Lerp(litSmooth, lit, initialFill ? 1f : k);
			shadeSmooth = Color.Lerp(shadeSmooth, shade, initialFill ? 1f : k);

			// Schlechtwetter-Farben im gleichen Licht (Helligkeit der Tageszeit):
			//   Regen (max)    → Oberseite grau, Unterseite dunkelgrau
			//   Gewitter (max) → zusätzlich noch einmal um denselben Faktor dunkler
			float lightLevel = Mathf.Max(litSmooth.r, Mathf.Max(litSmooth.g, litSmooth.b));
			Color thunderTop = new Color(0.46f, 0.47f, 0.50f) * lightLevel;
			Color thunderBottom = new Color(0.17f, 0.17f, 0.19f) * lightLevel;

			Fog.Read(cam);
			Lightning.Update(now.Thunder);
			float sheet = 0f;		// Wetterleuchten: schwacher Schein am ganzen Himmel
			foreach (var fl in Lightning.Active)
				sheet = Mathf.Max(sheet, fl.Strength * 0.18f);
			Color flashColor = new Color(0.80f, 0.85f, 1.00f);
			bool linearSpace = QualitySettings.activeColorSpace == ColorSpace.Linear;
			int count = 0;

			foreach (var c in cells.Values)
			{
				if (!c.HasCloud)
					continue;

				// Position auf der Ebene (Welt)
				double ax = (c.Cx + 0.5) * CellSize + c.JitterX + offX;
				double az = (c.Cz + 0.5) * CellSize + c.JitterZ + offZ;
				// Raster in absoluten Koordinaten → zurück in Unity-Weltkoordinaten (DV verschiebt die Welt beim Fahren)
				Vector3 shift = WorldOrigin.Shift;
				var world = new Vector3((float)(ax + shift.x), camPos.y + CloudHeight + c.HeightOffset, (float)(az + shift.z));
				Vector3 rel = world - camPos;
				float horiz = new Vector2(rel.x, rel.z).magnitude;
				float realDist = rel.magnitude;

				// Horizont: weich ein-/ausblenden; ausserhalb → auslaufen lassen
				float horizon = Mathf.Clamp01((Radius - horiz) / (Radius * FadeBand));
				float targetFade = (c.Leaving || c.Retire) ? 0f : 1f;
				c.Fade = Mathf.MoveTowards(c.Fade, targetFade, dt / FadeSeconds);

				Vector3 dir = rel / Mathf.Max(realDist, 1f);
				float fog = Fog.Factor(camPos, dir, fogDist, cam.nearClipPlane);
				float alpha = c.Fade * horizon * fog;

				if (alpha <= 0.003f)
				{
					if (c.R != null && c.R.enabled) c.R.enabled = false;
					continue;
				}

				EnsureVisual(c);
				if (!c.R!.enabled) c.R.enabled = true;
				count++;

				// näher → weiter vorne gezeichnet (richtige Überdeckung der Wolken untereinander)
				float renderDist = Mathf.Lerp(near, far, Mathf.Clamp01(realDist / (Radius * 1.05f)));

				// Die Fläche muss komplett vor der Sichtweite (Far Clip Plane) liegen, sonst wird sie je nach Blickwinkel
				// gerade abgeschnitten: Ecken reichen bis renderDist + halbe Diagonale → Abstand entsprechend begrenzen.
				float halfDiag = 0.5f * c.Width * Mathf.Sqrt(1f + 1f / (c.Aspect * c.Aspect)) / Mathf.Max(realDist, 1f);
				renderDist = Mathf.Min(renderDist, clipLimit / (1f + halfDiag));
				float scale = renderDist / realDist;
				float width = c.Width * scale;

				// Ausrichtung: Fläche zur Kamera. Die "Oben"-Richtung des Bildes wird von Bild zu Bild mitgeführt
				// (springt nie). Am Horizont zieht sie zügig nach senkrecht (Wolke steht aufrecht), hoch am Himmel
				// nur ganz langsam – eine Wolke, die über einen hinwegzieht, dreht sich dadurch nicht mehr um.
				Vector3 target = Vector3.up - dir * dir.y;
				float tlen = target.magnitude;
				Vector3 up = c.UpWorld - dir * Vector3.Dot(dir, c.UpWorld);
				if (up.sqrMagnitude < 1e-4f)
				{
					var yawAxis = Quaternion.Euler(0f, c.Yaw, 0f) * Vector3.forward;
					up = tlen > 0.2f ? target : yawAxis - dir * Vector3.Dot(dir, yawAxis);
				}
				up.Normalize();
				if (tlen > 0.01f)
				{
					float pull = Mathf.Clamp01(1f - dir.y * 1.15f);		// ab ~60° Höhe kein Zug mehr
					float maxStep = (1.5f + 40f * pull * pull) * dt;		// Grad pro Sekunde: oben ~1,5°, Horizont ~40°
					float ang = Vector3.SignedAngle(up, target / tlen, dir);
					up = Quaternion.AngleAxis(Mathf.Clamp(ang, -maxStep, maxStep), dir) * up;
				}
				c.UpWorld = up;
				c.T!.position = camPos + dir * renderDist;
				c.T.rotation = Quaternion.LookRotation(dir, up);
				c.T.localScale = new Vector3(width, width / c.Aspect, 1f);

				// Farben je Ecke
				Vector3 right = c.T.right, upAxis = c.T.up;
				var s2 = new Vector2(Vector3.Dot(sunDir, right), Vector3.Dot(sunDir, upAxis));
				float s2len = s2.magnitude;
				if (s2len > 0.0001f) s2 /= s2len;
				float towardSun = Mathf.Clamp01(Vector3.Dot(dir, sunDir));
				float silver = Mathf.Pow(towardSun, 8f) * 0.6f * Mathf.Clamp01(sunDir.y * 6f + 0.3f);

				float dark = s.stormDarkness;
				float rainAmt = Mathf.Clamp01(c.Rain * dark);
				float thunderAmt = Mathf.Clamp01(c.Thunder * dark);
				Color cLit = litSmooth, cShade = shadeSmooth;

				// Blitz in der Nähe: Wolke von unten/innen hell (bis ~5 km Abstand, waagerecht gemessen)
				float flash = sheet * s.lightningGlow;
				foreach (var fl in Lightning.Active)
				{
					float dx = world.x - fl.Position.x, dz = world.z - fl.Position.z;
					float d2 = (dx * dx + dz * dz) / (5000f * 5000f);
					flash = Mathf.Max(flash, fl.Strength * Mathf.Exp(-d2 * 2.5f) * 1.4f * s.lightningGlow);
				}

				colorBuffer.Clear();
				for (int i = 0; i < gridLocal.Length; i++)
				{
					Vector2 g = gridLocal[i] * 2f;		// -1…1
					float side = Vector2.Dot(g, s2) * Mathf.Lerp(0.2f, 0.65f, s2len);
					float f = Mathf.Clamp01(0.62f + side + g.y * 0.18f);
					Color col = Color.Lerp(cShade, cLit, f);
					// Regen/Gewitter zweifarbig von unten nach oben (top = 0 unten … 1 oben), Sonnenseite bleibt etwas heller
					float top = Mathf.Clamp01(g.y * 0.5f + 0.5f);
					float shading = Mathf.Lerp(0.8f, 1.05f, f);
					if (rainAmt > 0.001f)
						col = Color.Lerp(col, Color.Lerp(thunderBottom, thunderTop, top) * shading, rainAmt);
					if (thunderAmt > 0.001f)
						col *= Mathf.Lerp(1f, Mathf.Lerp(0.18f, 0.48f, top), thunderAmt);		// gleicher Schritt noch einmal
					col += litSmooth * (silver * (1f - Mathf.Max(rainAmt, thunderAmt)) * Mathf.Clamp01(0.6f + side));
					if (flash > 0.001f)
						col += flashColor * (flash * (0.75f - g.y * 0.25f));		// Unterseite etwas heller
					// Palette ist in sRGB gedacht; DV rendert linear → Vertex-Farben umrechnen
					if (linearSpace)
						col = col.linear;
					col.a = alpha;
					colorBuffer.Add(col);
				}
				c.Mesh!.SetColors(colorBuffer);

				c.LastWorldPos = world;
				c.LastAlpha = alpha;
			}

			CloudCount = count;
		}

		/// <summary>Für die Schatten: alle sichtbaren Wolken (Weltposition, Breite, Deckkraft).</summary>
		internal void ForEachCloud(Action<Vector3, float, float, float> visit)
		{
			foreach (var c in cells.Values)
				if (c.HasCloud && c.Go != null && c.R != null && c.R.enabled)
					visit(c.LastWorldPos, c.Width, c.Width / Mathf.Max(0.3f, c.Aspect), c.Fade * (1f - 0.3f * c.Storm) + 0.3f * c.Storm);
		}

		private void OnDestroy()
		{
			ClearAll();
			foreach (var m in materials)
				if (m != null)
					Destroy(m);
		}

		// =========================
		// ZUFALL (deterministisch → im MP bei allen gleich)
		// =========================
		internal static float Hash01(long x, long z)
		{
			unchecked
			{
				ulong h = (ulong)(x * 374761393L + z * 668265263L);
				h = (h ^ (h >> 13)) * 1274126177UL;
				h ^= h >> 16;
				return (h & 0xFFFFFF) / (float)0x1000000;
			}
		}

		private static float ValueNoise(double x, double z, int seed)
		{
			long ix = (long)Math.Floor(x), iz = (long)Math.Floor(z);
			float fx = (float)(x - ix), fz = (float)(z - iz);
			fx = fx * fx * (3f - 2f * fx);
			fz = fz * fz * (3f - 2f * fz);
			float a = Hash01(ix + seed, iz), b = Hash01(ix + 1 + seed, iz);
			float c = Hash01(ix + seed, iz + 1), d = Hash01(ix + 1 + seed, iz + 1);
			return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
		}
	}

	// =========================
	// FARBEN JE TAGESZEIT
	// =========================
	// Morgens blau/rosa/gelb, tagsüber weiß, abends orange/lila, nachts dunkles Blaugrau mit etwas Mondlicht.
	// Fließend über die Sonnenhöhe; morgens/abends über die Uhrzeit unterschieden.
	internal static class SkyPalette
	{
		internal static void Colors(Vector3 sunDir, Vector3 moonDir, float hour, float strength, out Color lit, out Color shade)
		{
			float e = Mathf.Asin(Mathf.Clamp(sunDir.y, -1f, 1f)) * Mathf.Rad2Deg;
			bool morning = hour < 12f;

			// Stützstellen (Sonnenhöhe in Grad)
			Color dayLit = new Color(1.00f, 0.98f, 0.95f), dayShade = new Color(0.60f, 0.65f, 0.74f);
			Color goldLit = morning ? new Color(1.00f, 0.86f, 0.78f) : new Color(1.00f, 0.66f, 0.40f);
			Color goldShade = morning ? new Color(0.55f, 0.60f, 0.80f) : new Color(0.56f, 0.44f, 0.64f);
			Color twiLit = morning ? new Color(0.86f, 0.58f, 0.70f) : new Color(0.90f, 0.42f, 0.33f);
			Color twiShade = morning ? new Color(0.24f, 0.28f, 0.46f) : new Color(0.30f, 0.20f, 0.38f);
			float moon = Mathf.Clamp01(moonDir.y * 3f);
			Color nightLit = new Color(0.10f, 0.12f, 0.17f) + new Color(0.08f, 0.09f, 0.12f) * moon;
			Color nightShade = new Color(0.04f, 0.05f, 0.07f) + new Color(0.02f, 0.025f, 0.035f) * moon;

			// weniger starke Färbung → näher am Tageswert (bei Nacht bleibt es dunkel)
			goldLit = Color.Lerp(dayLit, goldLit, strength); goldShade = Color.Lerp(dayShade, goldShade, strength);
			twiLit = Color.Lerp(Color.Lerp(dayLit, nightLit, 0.5f), twiLit, strength);
			twiShade = Color.Lerp(Color.Lerp(dayShade, nightShade, 0.5f), twiShade, strength);

			if (e >= 18f) { lit = dayLit; shade = dayShade; }
			else if (e >= 4f) { float t = (e - 4f) / 14f; lit = Color.Lerp(goldLit, dayLit, t); shade = Color.Lerp(goldShade, dayShade, t); }
			else if (e >= -4f) { float t = (e + 4f) / 8f; lit = Color.Lerp(twiLit, goldLit, t); shade = Color.Lerp(twiShade, goldShade, t); }
			else if (e >= -12f) { float t = (e + 12f) / 8f; lit = Color.Lerp(nightLit, twiLit, t); shade = Color.Lerp(nightShade, twiShade, t); }
			else { lit = nightLit; shade = nightShade; }

			lit.a = shade.a = 1f;
		}
	}

	// =========================
	// NEBEL WIE BEIM HIMMEL VON DV
	// =========================
	// Gleiche Formel wie der Atmosphären-Shader (aus Real Night Sky übernommen), gleiche globalen Werte, die
	// DV.WeatherSystem.UpdateFogValues setzt. Ergebnis 1 = kein Nebel, 0 = voller Nebel.
	internal static class Fog
	{
		private static readonly int idSceneFogParams = Shader.PropertyToID("_SceneFogParams");
		private static readonly int idSceneFogMode = Shader.PropertyToID("_SceneFogMode");
		private static readonly int idDistanceParams = Shader.PropertyToID("_DistanceParams");
		private static readonly int idDensityParams = Shader.PropertyToID("_DensityParams");
		private static Vector4 sceneFogParams, sceneFogMode, distanceParams, densityParams, height0;
		private static readonly List<Vector4> heightBuffer = new();
		internal static bool Active { get; private set; }

		internal static void Read(Camera cam)
		{
			sceneFogParams = Shader.GetGlobalVector(idSceneFogParams);
			sceneFogMode = Shader.GetGlobalVector(idSceneFogMode);
			distanceParams = Shader.GetGlobalVector(idDistanceParams);
			densityParams = Shader.GetGlobalVector(idDensityParams);
			heightBuffer.Clear();
			Shader.GetGlobalVectorArray("_HeightParams", heightBuffer);
			height0 = heightBuffer.Count > 0 ? heightBuffer[0] : Vector4.zero;
			int mode = Mathf.RoundToInt(sceneFogMode.x);
			Active = mode >= 1 && mode <= 3;
		}

		/// <summary>Nebel an der Stelle, an der der Himmel dahinter gemessen wird (Abstand dist in Blickrichtung).</summary>
		internal static float Factor(Vector3 camPos, Vector3 dir, float dist, float nearClip)
		{
			if (!Active)
				return 1f;

			Vector3 worldPos = camPos + dir * dist;
			Vector3 toCamera = camPos - worldPos;
			float depth = 0f;

			if (Mathf.Approximately(distanceParams.z, 1f))
				depth = (toCamera.magnitude - nearClip) * densityParams.x;

			depth += distanceParams.x;

			if (Mathf.Approximately(distanceParams.w, 1f))
			{
				Vector4 h = height0;
				float fogDotCamera = camPos.y - h.x;
				float fogDotPoint = worldPos.y - h.x;
				float belowFog = Mathf.Min(fogDotPoint * (1f - 2f * h.z), 0f);
				depth += -(toCamera * h.w).magnitude * (h.z * (fogDotCamera + fogDotPoint) - belowFog * belowFog / Mathf.Abs(toCamera.y + 0.00001f));
			}

			depth = Mathf.Max(depth, 0f);

			float fog;
			int mode = Mathf.RoundToInt(sceneFogMode.x);
			if (mode == 1)
				fog = depth * sceneFogParams.z + sceneFogParams.w;
			else if (mode == 2)
				fog = Mathf.Pow(2f, -depth * sceneFogParams.y);
			else
			{
				float d = depth * sceneFogParams.x;
				fog = Mathf.Pow(2f, -d * d);
			}

			return Mathf.Clamp01(fog);
		}
	}

	// =========================
	// SPIELZEIT (synchron im Multiplayer)
	// =========================
	internal static class GameClock
	{
		private static bool failed;

		/// <summary>Fortlaufende Spielsekunden (ohne Sprung um Mitternacht); Ersatz: Echtzeit.</summary>
		internal static double Seconds
		{
			get
			{
				if (!failed)
				{
					try
					{
						var driver = DV.WeatherSystem.WeatherDriver.Instance;
						if (driver != null && driver.manager != null)
							return driver.manager.DateTime.Ticks / (double)TimeSpan.TicksPerSecond;
					}
					catch (Exception e)
					{
						failed = true;
						Main.Warn("Game time not readable, sky clouds use real time: " + e.Message);
					}
				}
				return Time.time;
			}
		}

		internal static float HourOfDay
		{
			get
			{
				double s = Seconds;
				return (float)((s / 3600.0) % 24.0);
			}
		}
	}
}

namespace WeatherRework
{
	// =========================
	// BLITZE (THOR Thunderstorm)
	// =========================
	// Blitze erzeugen kurz ein helles Licht. Die Mod sucht Lichter, deren Objekt (oder Elternobjekt) nach Blitz/THOR heißt,
	// und meldet aktive Blitze mit Position und Stärke. Gesucht wird nur, solange es gewittert (dann 10×/s, sonst alle 3 s),
	// damit es außerhalb von Gewittern nichts kostet.
	internal static class Lightning
	{
		internal struct Flash
		{
			public Vector3 Position;
			public float Strength;		// 0…1
		}

		internal static readonly List<Flash> Active = new();
		private static readonly List<Light> candidates = new();
		private static readonly Dictionary<Light, float> peak = new();
		private static float nextScan;
		internal static int CandidateCount => candidates.Count;
		internal static int FlashesSeen { get; private set; }

		internal static void Update(float thunder)
		{
			if (Time.unscaledTime >= nextScan)
			{
				nextScan = Time.unscaledTime + (thunder > 0.02f ? 0.1f : 3f);
				Scan();
			}

			Active.Clear();
			for (int i = candidates.Count - 1; i >= 0; i--)
			{
				var l = candidates[i];
				if (l == null)
				{
					candidates.RemoveAt(i);
					continue;
				}
				if (!l.isActiveAndEnabled || l.intensity <= 0.01f)
					continue;

				// Stärke relativ zum hellsten Wert, den dieses Licht bisher hatte
				peak.TryGetValue(l, out float p);
				if (l.intensity > p)
				{
					if (p <= 0f)
						FlashesSeen++;
					p = l.intensity;
					peak[l] = p;
				}
				Active.Add(new Flash { Position = l.transform.position, Strength = Mathf.Clamp01(l.intensity / Mathf.Max(p, 0.001f)) });
			}
		}

		private static void Scan()
		{
			foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
			{
				if (l == null || l.type == LightType.Directional || candidates.Contains(l))
					continue;
				if (IsLightning(l.transform))
					candidates.Add(l);
			}
		}

		private static bool IsLightning(Transform t)
		{
			for (int i = 0; i < 4 && t != null; i++, t = t.parent)
			{
				string n = t.name;
				if (n.IndexOf("lightning", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("thor", StringComparison.OrdinalIgnoreCase) >= 0
					|| n.IndexOf("bolt", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("blitz", StringComparison.OrdinalIgnoreCase) >= 0)
					return true;
			}
			return false;
		}
	}
}

namespace WeatherRework
{
	// =========================
	// WELT-VERSCHIEBUNG (WorldMover)
	// =========================
	// DV verschiebt beim Fahren regelmäßig die ganze Welt zurück zum Ursprung (gegen Gleitkomma-Ungenauigkeit).
	// Die Kamera springt dabei in Unity-Koordinaten um hunderte Meter, obwohl sich der Spieler kaum bewegt.
	// Das Wolkenraster rechnet deshalb in absoluten Koordinaten: absolut = Unity-Position − WorldMover.currentMove.
	// Sonst würden bei jedem Verschieben Wolken neu gewürfelt/versetzt und die Schatten kurz verschwinden
	// (und im Multiplayer hätten Host und Clients verschiedene Raster).
	internal static class WorldOrigin
	{
		private static bool searched;
		private static System.Reflection.MemberInfo? member;
		private static Vector3 lastShift;
		private static bool logged;

		internal static Vector3 Shift
		{
			get
			{
				if (!searched)
					Search();
				if (member == null)
					return Vector3.zero;
				try
				{
					object? v = member is System.Reflection.FieldInfo f ? f.GetValue(null) : ((System.Reflection.PropertyInfo)member).GetValue(null, null);
					if (v is Vector3 shift)
					{
						if (Main.DebugOn && (shift - lastShift).sqrMagnitude > 1f)
						{
							Main.Log($"World shift: {lastShift} -> {shift}");
							lastShift = shift;
						}
						return shift;
					}
				}
				catch { member = null; }
				return Vector3.zero;
			}
		}

		internal static Vector3 ToAbsolute(Vector3 unityPos) => unityPos - Shift;

		private static void Search()
		{
			searched = true;
			const System.Reflection.BindingFlags st = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
			try
			{
				foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
				{
					Type? t;
					try { t = asm.GetType("WorldMover", false) ?? asm.GetType("DV.WorldMover", false); }
					catch { continue; }
					if (t == null)
						continue;
					member = (System.Reflection.MemberInfo?)t.GetField("currentMove", st) ?? t.GetProperty("currentMove", st);
					if (member != null)
						break;
				}
			}
			catch { member = null; }
			if (!logged)
			{
				logged = true;
				Main.Info(member != null ? "World shift: WorldMover.currentMove found" : "World shift: WorldMover.currentMove NOT found (clouds may jump when the world shifts)");
			}
		}
	}
}
