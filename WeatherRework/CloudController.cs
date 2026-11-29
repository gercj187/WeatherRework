//FILE:		CloudController.cs

using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace WeatherRework
{
	// =========================
	// STEUERUNG AM HIMMEL
	// =========================
	// Hängt als Komponente am TOD_Sky-Objekt → verschwindet automatisch, wenn die Welt entladen wird.
	//
	// 1) Vanilla-Wolken ausblenden: In allen TOD-Materialien werden die Wolkentexturen (cloud_layers = Wolkenschicht,
	//    cloud_atlas = Einzelwolken) gegen eine leere Textur getauscht → keine Dichte, keine Vanilla-Wolken.
	//    Das Wetter des Spiels (Bedeckung, Licht, Regen) bleibt unverändert. Originale werden beim Abschalten zurückgesetzt.
	// 2) Erzeugt das Wolkenfeld (CloudField) und die Wolkenschatten (CloudShadows).
	// 3) Eine Diagnose-Zeile ca. 15 s nach dem Laden.
	internal sealed class CloudController : MonoBehaviour
	{
		internal static CloudController? Current { get; private set; }

		private Component sky = null!;

		private sealed class TexSwap
		{
			public Material Material = null!;
			public int PropertyId;
			public Texture Original = null!;
		}

		private readonly List<TexSwap> swaps = new();

		// Vanilla-Wolkenschatten (Post-Effekt "Cloud Shadows" / TOD_Shadows): passen nicht zu den neuen Wolken
		private readonly List<(UnityEngine.Object Obj, System.Reflection.FieldInfo? Field, bool Original)> vanillaShadows = new();
		private CloudField? field;
		private CloudShadows? shadows;

		internal CloudField? Field => field;

		// =========================
		// AN-/ABMELDEN
		// =========================
		internal static void TryAttach()
		{
			var s = Tod.Sky;
			if (s == null)
			{
				Main.Warn("TOD_Sky instance not found – clouds unchanged.");
				return;
			}

			var existing = s.GetComponent<CloudController>();
			if (existing != null)
			{
				existing.enabled = true;
				existing.SettingsChanged();
				return;
			}

			var c = s.gameObject.AddComponent<CloudController>();
			c.sky = s;
			c.Init();
		}

		internal static void DetachAll()
		{
			if (Current != null)
				Current.enabled = false;		// OnDisable stellt alles wieder her
		}

		private void Init()
		{
			Current = this;
			Main.Info("Attached to TOD_Sky. Clouds: " + Tod.DescribeClouds(sky));
			CollectMaterials();
			CollectVanillaShadows();
			ApplyTextures();
			field = CloudField.Create(sky);
			shadows = CloudShadows.Create(field);
			EasterEggs.Create(field);
			RainBoost.Create(field.gameObject);
			WeatherState.HookSky(sky);
			StartCoroutine(Diagnose());
		}

		private void OnEnable()
		{
			if (sky == null)
				return;
			Current = this;
			ApplyTextures();
			WeatherState.HookSky(sky);
			if (field != null)
			{
				field.gameObject.SetActive(true);
				field.Rebuild();
			}
		}

		private void OnDisable()
		{
			RestoreTextures();
			WeatherState.UnhookSky();
			if (field != null)
				field.gameObject.SetActive(false);		// schaltet auch die Schatten ab (Cookie wird zurückgesetzt)
		}

		private void OnDestroy()
		{
			WeatherState.UnhookSky();
			if (field != null)
				Destroy(field.gameObject);
			if (Current == this)
				Current = null;
		}

		internal void SettingsChanged()
		{
			if (!enabled)
				return;
			ApplyTextures();
		}

		// =========================
		// VANILLA-WOLKEN
		// =========================
		private void CollectMaterials()
		{
			swaps.Clear();
			int mats = 0;
			foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
			{
				if (m == null || m.shader == null)
					continue;
				if (m.shader.name.IndexOf("Time of Day", StringComparison.OrdinalIgnoreCase) < 0)
					continue;
				mats++;

				var shader = m.shader;
				int count = shader.GetPropertyCount();
				for (int i = 0; i < count; i++)
				{
					if (shader.GetPropertyType(i) != UnityEngine.Rendering.ShaderPropertyType.Texture)
						continue;
					int id = shader.GetPropertyNameId(i);
					var tex = m.GetTexture(id);
					if (tex == null)
						continue;
					if (tex.name.Equals("cloud_layers", StringComparison.OrdinalIgnoreCase) || tex.name.Equals("cloud_atlas", StringComparison.OrdinalIgnoreCase))
					{
						swaps.Add(new TexSwap { Material = m, PropertyId = id, Original = tex });
						Main.Log($"  vanilla cloud texture: {m.name} ({shader.name}) {tex.name}");
					}
				}
			}
			Main.Info($"Vanilla cloud textures found: {swaps.Count} slot(s) in {mats} TOD material(s)");
		}

		private void ApplyTextures()
		{
			bool hide = Main.Settings.hideVanilla;
			foreach (var swap in swaps)
			{
				if (swap.Material == null)
					continue;
				Texture target = hide ? CloudTextures.Empty : swap.Original;
				if (swap.Material.GetTexture(swap.PropertyId) != target)
					swap.Material.SetTexture(swap.PropertyId, target);
			}
			SetVanillaShadows(hide);
		}

		private void RestoreTextures()
		{
			foreach (var swap in swaps)
				if (swap.Material != null && swap.Original != null)
					swap.Material.SetTexture(swap.PropertyId, swap.Original);
			SetVanillaShadows(false);
		}

		private void CollectVanillaShadows()
		{
			vanillaShadows.Clear();
			const System.Reflection.BindingFlags inst = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

			// Post-Processing-Effekt (Einstellungsobjekt mit Feld "active")
			foreach (var so in Resources.FindObjectsOfTypeAll<ScriptableObject>())
			{
				if (so == null || so.GetType().Name.IndexOf("CloudShadow", StringComparison.OrdinalIgnoreCase) < 0)
					continue;
				var f = so.GetType().GetField("active", inst);
				if (f != null && f.FieldType == typeof(bool))
					vanillaShadows.Add((so, f, (bool)f.GetValue(so)));
			}

			// Bildeffekt-Komponenten (z. B. TOD_Shadows) an Kameras
			foreach (var b in Resources.FindObjectsOfTypeAll<Behaviour>())
			{
				if (b == null || !b.gameObject.scene.IsValid())
					continue;
				string n = b.GetType().Name;
				if (n.IndexOf("CloudShadow", StringComparison.OrdinalIgnoreCase) >= 0 || n == "TOD_Shadows")
					vanillaShadows.Add((b, null, b.enabled));
			}

			Main.Info($"Vanilla cloud shadow effects found: {vanillaShadows.Count}");
			foreach (var v in vanillaShadows)
				Main.Log($"  vanilla shadow effect: {v.Obj.GetType().Name} '{v.Obj.name}' (on: {v.Original})");
		}

		private void SetVanillaShadows(bool hide)
		{
			foreach (var v in vanillaShadows)
			{
				if (v.Obj == null)
					continue;
				bool on = hide ? false : v.Original;
				if (v.Field != null)
					v.Field.SetValue(v.Obj, on);
				else if (v.Obj is Behaviour b)
					b.enabled = on;
			}
		}

		// =========================
		// DIAGNOSE (eine Zeile ca. 15 s nach dem Laden, kein Dauer-Log)
		// =========================
		private System.Collections.IEnumerator Diagnose()
		{
			WeatherState.DumpDvWeather();
			yield return new WaitForSecondsRealtime(15f);
			if (field == null)
				yield break;

			var cam = Camera.main;
			var sun = field.Sun;
			Main.Info($"Diagnosis: coverage {F(field.LastCoverage)}, target clouds {field.TargetCount}, visible {field.CloudCount}, "
				+ $"wind {F(field.WindDegrees)}° / {F(field.WindSpeed)}, camera far plane {(cam != null ? F(cam.farClipPlane) : "-")}, "
				+ $"fog {(Fog.Active ? "on" : "off")}, light {(sun != null ? sun.name : "-")} cookie {(sun != null && sun.cookie != null ? sun.cookie.name : "none")} "
				+ $"(light pos {(sun != null && cam != null ? F(Vector3.Distance(sun.transform.position, cam.transform.position)) : "-")} m from camera), "
				+ $"rain {F(field.LastRain)}, thunder {F(field.LastThunder)}, forecast {(WeatherState.ForecastAvailable ? "yes" : "no")}, "
				+ $"lightning lights {Lightning.CandidateCount}, flashes seen {Lightning.FlashesSeen}");
			if (Main.DebugOn)
				LogRainObjects();		// teuer (durchsucht alle Objekte) → nur mit Debug-Log
		}

		// Einmalig: alle Objekte/Komponenten, die nach Regen aussehen (Partikel, Sound, Skripte) – für lokalen Regen
		private static void LogRainObjects()
		{
			try
			{
				var sb = new System.Text.StringBuilder();
				int n = 0;
				foreach (var c in Resources.FindObjectsOfTypeAll<Component>())
				{
					if (c == null || c.gameObject.scene.name == null || c is Transform)
						continue;
					string go = c.gameObject.name, type = c.GetType().Name;
					if (go.IndexOf("rain", StringComparison.OrdinalIgnoreCase) < 0 && type.IndexOf("rain", StringComparison.OrdinalIgnoreCase) < 0
						&& go.IndexOf("precip", StringComparison.OrdinalIgnoreCase) < 0)
						continue;
					if (type.IndexOf("terrain", StringComparison.OrdinalIgnoreCase) >= 0 || go.IndexOf("terrain", StringComparison.OrdinalIgnoreCase) >= 0
						|| go.IndexOf("train", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("train", StringComparison.OrdinalIgnoreCase) >= 0
						|| go.IndexOf("drain", StringComparison.OrdinalIgnoreCase) >= 0)
						continue;
					if (++n > 60)
						break;
					string path = go;
					var p = c.transform.parent;
					for (int i = 0; i < 3 && p != null; i++, p = p.parent)
						path = p.name + "/" + path;
					sb.Append($"\n  {path} : {type} (active {c.gameObject.activeInHierarchy})");
				}
				Main.Info($"Rain objects ({n}):" + sb);
			}
			catch (Exception e)
			{
				Main.Info("Rain objects: " + e.Message);
			}
		}

		private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
	}
}
