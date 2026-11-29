//FILE:		EasterEggs.cs

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace WeatherRework
{
	// =========================
	// EASTER EGGS AM HIMMEL
	// =========================
	// Bilder aus Textures/EasterEggs/*.png|*.jpg ziehen sehr selten über den Himmel – nicht auf der Wolkenebene,
	// sondern wie der Mond weit dahinter: Wolken und Nebel verdecken sie. Die Sonne färbt sie (Morgen-/Abendrot),
	// Regen und Gewitter nicht.
	//
	// Zeitplan rein aus der Spielzeit (2-Stunden-Fenster + Hash) → im Multiplayer bei allen gleich, ohne Netzwerk,
	// solange alle dieselben Bilder im Ordner haben.
	internal sealed class EasterEggs : MonoBehaviour
	{
		private const double SlotHours = 2.0;			// je 2 Spielstunden höchstens ein Auftritt
		private const double DurationHours = 1.2;		// so lange dauert ein Überflug

		private CloudField field = null!;
		private List<Texture2D> textures = new List<Texture2D>();
		private Material? material;
		private GameObject? go;
		private Mesh? mesh;

		private int lastTex = -1;
		private double forcedStart = double.NaN;		// "Jetzt testen" (nur lokal)
		private int forcedTex;

		internal static EasterEggs? Current { get; private set; }

		internal static EasterEggs Create(CloudField f)
		{
			var e = f.gameObject.AddComponent<EasterEggs>();
			e.field = f;
			e.textures = CloudTextures.LoadEasterEggs();
			Current = e;
			if (e.textures.Count > 0)
				Main.Info($"Easter eggs: {e.textures.Count} image(s)");
			return e;
		}

		internal int Count => textures.Count;

		/// <summary>Debug: sofort einen Überflug starten (nur auf diesem Rechner).</summary>
		internal void TestNow()
		{
			if (textures.Count == 0)
				return;
			forcedStart = GameClock.Seconds / 3600.0;
			forcedTex = (lastTex + 1 + UnityEngine.Random.Range(0, textures.Count)) % textures.Count;
		}

		private void OnDestroy()
		{
			if (Current == this)
				Current = null;
			if (go != null) Destroy(go);
			if (material != null) Destroy(material);
			if (mesh != null) Destroy(mesh);
		}

		private void OnDisable()
		{
			if (go != null) go.SetActive(false);
		}

		// =========================
		// ZEITPLAN
		// =========================
		private struct Pass
		{
			public int Tex;
			public double T;				// 0…1 Fortschritt
			public float Az0, PeakEl, Span, SizeDeg;
			public bool Mirror;			// Bild spiegeln, damit "oben" oben bleibt, wenn es nach links fliegt
		}

		private static uint Hash(long a, uint salt)
		{
			unchecked
			{
				ulong h = (ulong)a * 0x9E3779B97F4A7C15UL ^ (salt * 0xBF58476D1CE4E5B9UL);
				h ^= h >> 31; h *= 0x94D049BB133111EBUL; h ^= h >> 29;
				return (uint)h;
			}
		}

		private static float H01(long a, uint salt) => (Hash(a, salt) & 0xFFFFFF) / 16777216f;

		private bool FindPass(double hours, out Pass p)
		{
			p = default;
			var s = Main.Settings;
			if (!s.easterEggs || textures.Count == 0)
				return false;

			long slot;
			double start;
			int tex;
			if (!double.IsNaN(forcedStart) && hours >= forcedStart && hours < forcedStart + DurationHours)
			{
				slot = (long)Math.Floor(forcedStart * 997.0);
				start = forcedStart;
				tex = forcedTex;
			}
			else
			{
				if (!double.IsNaN(forcedStart) && hours >= forcedStart + DurationHours)
					forcedStart = double.NaN;

				slot = (long)Math.Floor(hours / SlotHours);
				// Chance pro Spieltag → Chance pro 2-h-Fenster (12 Fenster am Tag)
				float perSlot = 1f - Mathf.Pow(1f - Mathf.Clamp01(s.eggChance), 1f / 12f);
				if (H01(slot, 1) >= perSlot)
					return false;
				start = slot * SlotHours + H01(slot, 2) * (SlotHours - DurationHours);
				if (hours < start || hours >= start + DurationHours)
					return false;
				tex = (int)(Hash(slot, 3) % (uint)textures.Count);
			}

			p.Tex = tex;
			p.T = (hours - start) / DurationHours;
			p.Az0 = H01(slot, 4) * 360f;
			p.PeakEl = Mathf.Lerp(22f, 58f, H01(slot, 5));
			p.Span = Mathf.Lerp(110f, 160f, H01(slot, 6)) * (H01(slot, 7) < 0.5f ? 1f : -1f);
			p.SizeDeg = Mathf.Lerp(5f, 9f, H01(slot, 8));
			// Spiegeln einmal pro Überflug festlegen (am Scheitelpunkt), damit es nicht mittendrin umklappt
			Vector3 mid = PathDir(p, 0.5f);
			Vector3 tan = PathDir(p, 0.52f) - PathDir(p, 0.48f);
			Vector3 upMid = Vector3.Cross(mid, (tan - mid * Vector3.Dot(mid, tan)).normalized);
			p.Mirror = Vector3.Dot(upMid, Vector3.up - mid * mid.y) < 0f;
			return true;
		}

		private static Vector3 Dir(float azDeg, float elDeg)
		{
			float az = azDeg * Mathf.Deg2Rad, el = elDeg * Mathf.Deg2Rad;
			return new Vector3(Mathf.Sin(az) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Cos(az) * Mathf.Cos(el));
		}

		// Bahn: vom Horizont über einen Scheitelpunkt zum Horizont (quadratische Slerp-Kurve)
		private static Vector3 PathDir(in Pass p, float t)
		{
			Vector3 a = Dir(p.Az0, -6f), m = Dir(p.Az0 + p.Span * 0.5f, p.PeakEl), b = Dir(p.Az0 + p.Span, -6f);	// Start/Ende unter dem Horizont
			// Kontrollpunkt so legen, dass die Kurve bei t=0,5 durch m geht
			Vector3 c = (2f * m - 0.5f * (a + b)).normalized;
			Vector3 ab = Vector3.Slerp(a, c, t), bc = Vector3.Slerp(c, b, t);
			return Vector3.Slerp(ab, bc, t).normalized;
		}

		// =========================
		// ZEICHNEN
		// =========================
		private void LateUpdate()
		{
			var cam = Camera.main;
			if (cam == null || !Main.ModEnabled || !Main.Settings.skyClouds || !FindPass(GameClock.Seconds / 3600.0, out var p))
			{
				if (go != null && go.activeSelf) go.SetActive(false);
				return;
			}

			EnsureVisual();
			if (p.Tex != lastTex)
			{
				lastTex = p.Tex;
				material!.mainTexture = textures[p.Tex];
				Main.Log($"Easter egg: {textures[p.Tex].name}");
			}

			float t = (float)p.T;
			Vector3 dir = PathDir(p, t);
			Vector3 camPos = cam.transform.position;

			// Kein Ein-/Ausblenden (sonst wird das Objekt vor dem Sternenhimmel durchsichtig): Es geht unter dem Horizont
			// auf und unter – die Landschaft verdeckt es. Erst ganz unter dem Horizont wird es entfernt.
			float farClip = cam.farClipPlane;
			// Nebel verdeckt das Objekt (wie Wolken und Sterne). SmoothStep: bei leichtem Dunst bleibt es fast deckend,
			// damit nachts keine Sterne hindurchglitzern; bei dichtem Nebel verschwindet es ganz.
			float fog = Fog.Factor(camPos, dir, Mathf.Min(farClip * 0.665f, 20000f), cam.nearClipPlane);
			float alpha = Mathf.SmoothStep(0f, 1f, fog);
			if (alpha <= 0.01f)
			{
				if (go!.activeSelf) go.SetActive(false);
				return;
			}
			float halfDeg = p.SizeDeg * 0.6f;
			if (dir.y < -Mathf.Sin(halfDeg * Mathf.Deg2Rad))
			{
				if (go!.activeSelf) go.SetActive(false);
				return;
			}
			if (!go!.activeSelf) go.SetActive(true);

			// weiter weg als alle Wolken → wird von ihnen überdeckt (gleiche Render-Queue, hinten zuerst)
			var tex = textures[p.Tex];
			float aspect = tex.width / (float)Mathf.Max(1, tex.height);
			float d = Mathf.Min(farClip * 0.9f, 31000f);
			float width = 2f * d * Mathf.Tan(p.SizeDeg * 0.5f * Mathf.Deg2Rad);
			float halfDiag = 0.5f * width * Mathf.Sqrt(1f + 1f / (aspect * aspect)) / d;
			d = Mathf.Min(d, farClip * 0.98f / (1f + halfDiag));
			width = 2f * d * Mathf.Tan(p.SizeDeg * 0.5f * Mathf.Deg2Rad);

			// Ausrichtung: die RECHTE Bildseite zeigt in Flugrichtung (Komet: Kopf rechts, Raumschiff: Nase rechts).
			// Fliegt es auf dem Bildschirm nach links, wird gespiegelt statt auf den Kopf gestellt.
			Vector3 tangent = PathDir(p, Mathf.Min(1f, t + 0.01f)) - PathDir(p, Mathf.Max(0f, t - 0.01f));
			tangent -= dir * Vector3.Dot(dir, tangent);
			if (tangent.sqrMagnitude < 1e-10f) tangent = Vector3.Cross(Vector3.up, dir);
			tangent.Normalize();
			Vector3 up = Vector3.Cross(dir, tangent);		// so ist cross(up, dir) = tangent → lokale +x = Flugrichtung
			float sx = 1f;
			if (p.Mirror)
			{
				up = -up;		// lokale +x zeigt jetzt gegen die Flugrichtung …
				sx = -1f;		// … gespiegelt → rechte Bildseite wieder vorne, "oben" bleibt oben
			}
			var t2 = go.transform;
			t2.position = camPos + dir * d;
			t2.rotation = Quaternion.LookRotation(dir, up);
			t2.localScale = new Vector3(width * sx, width / aspect, 1f);

			// Farbe: von der Sonne getönt (wie die Sonnenseite der Wolken), nachts nicht völlig dunkel – kein Regen/Gewitter
			Color lit = field.LitColor;
			float lum = Mathf.Max(lit.r, Mathf.Max(lit.g, lit.b));
			if (lum < 0.45f) lit *= 0.45f / Mathf.Max(lum, 0.01f);
			lit.a = alpha;
			material!.color = lit;
			material.renderQueue = field.RenderQueue;
		}

		private void EnsureVisual()
		{
			if (go != null)
				return;
			go = new GameObject("WeatherRework.EasterEgg");
			go.transform.SetParent(transform, false);
			mesh = new Mesh { name = "WeatherRework.EasterEggQuad" };
			mesh.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f) };
			mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
			mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
			mesh.colors = new[] { Color.white, Color.white, Color.white, Color.white };
			mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
			go.AddComponent<MeshFilter>().sharedMesh = mesh;
			var r = go.AddComponent<MeshRenderer>();
			r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			r.receiveShadows = false;
			var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");
			material = new Material(shader) { name = "WeatherRework.EasterEgg" };
			r.sharedMaterial = material;
		}
	}
}
