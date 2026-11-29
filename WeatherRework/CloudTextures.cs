//FILE:		CloudTextures.cs

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace WeatherRework
{
	// =========================
	// TEXTUREN
	// =========================
	// Foto-Wolken als PNG im Mod-Ordner (Textures/Clouds/) – ohne Unity-Editor austauschbar/erweiterbar.
	// Dazu eine leere Textur, mit der die Vanilla-Wolken ausgeblendet werden.
	internal static class CloudTextures
	{
		private static string folder = "";
		private static Texture2D? empty;

		internal static void Init(string texturesFolder) => folder = texturesFolder;

		/// <summary>Leere Textur (Dichte 0) – ersetzt die Vanilla-Wolkentexturen, damit keine Vanilla-Wolken mehr erscheinen.</summary>
		internal static Texture2D Empty
		{
			get
			{
				if (empty == null)
				{
					empty = new Texture2D(4, 4, TextureFormat.RGBA32, false, true)
					{
						name = "WeatherRework_Empty",
						hideFlags = HideFlags.DontUnloadUnusedAsset,
						wrapMode = TextureWrapMode.Repeat
					};
					var px = new Color32[16];
					empty.SetPixels32(px);
					empty.Apply(false, true);
				}
				return empty;
			}
		}

		// =========================
		// FOTO-WOLKEN FÜR DEN HIMMEL (Textures/Clouds/*.png)
		// =========================
		private static List<Texture2D>? skySprites;

		/// <summary>Anzahl geladener Wolkenbilder (für den Tooltip; "–" solange noch nicht geladen).</summary>
		internal static string LoadedSkySprites => skySprites != null ? skySprites.Count.ToString() : "–";

		// Vorladen: im Hauptmenü ein Bild pro Frame (verteilt das Dekodieren, kein spürbarer Hänger)
		private static string[]? pending;
		private static int pendingIndex;
		private static readonly List<Texture2D> loading = new List<Texture2D>();

		private static string[] Files()
		{
			string dir = Path.Combine(folder, "Clouds");
			if (!Directory.Exists(dir))
			{
				Main.Warn("Folder missing: " + dir);
				return Array.Empty<string>();
			}
			var files = Directory.GetFiles(dir, "*.png");
			Array.Sort(files, StringComparer.OrdinalIgnoreCase);
			return files;
		}

		internal static void StartPreload()
		{
			if (skySprites != null || pending != null)
				return;
			pending = Files();
			pendingIndex = 0;
			var go = new GameObject("WeatherRework.Preloader") { hideFlags = HideFlags.HideAndDontSave };
			UnityEngine.Object.DontDestroyOnLoad(go);
			go.AddComponent<Preloader>();
		}

		/// <summary>Lädt das nächste Bild; true = fertig.</summary>
		private static bool LoadNext()
		{
			if (skySprites != null)
				return true;
			if (pending == null)
				pending = Files();
			if (pendingIndex < pending.Length)
			{
				string file = pending[pendingIndex++];
				var tex = LoadFile(file, Path.GetFileNameWithoutExtension(file));
				if (tex != null)
					loading.Add(tex);
			}
			if (pendingIndex >= pending.Length)
			{
				skySprites = new List<Texture2D>(loading);
				loading.Clear();
				Main.Info($"Cloud images loaded: {skySprites.Count}");
				return true;
			}
			return false;
		}

		private sealed class Preloader : MonoBehaviour
		{
			private void Update()
			{
				if (LoadNext())
					Destroy(gameObject);
			}
		}

		// =========================
		// EASTER EGGS (Textures/EasterEggs/*.png|*.jpg) – farbig, daher unkomprimiert; wenige Bilder
		// =========================
		private static List<Texture2D>? eggs;

		internal static List<Texture2D> LoadEasterEggs()
		{
			if (eggs != null)
				return eggs;
			eggs = new List<Texture2D>();
			string dir = Path.Combine(folder, "EasterEggs");
			if (!Directory.Exists(dir))
				return eggs;
			var files = new List<string>();
			files.AddRange(Directory.GetFiles(dir, "*.png"));
			files.AddRange(Directory.GetFiles(dir, "*.jpg"));
			files.Sort(StringComparer.OrdinalIgnoreCase);		// feste Reihenfolge → im MP gleiche Auswahl
			foreach (var f in files)
			{
				try
				{
					var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, false)
					{
						name = "WeatherRework_Egg_" + Path.GetFileNameWithoutExtension(f),
						hideFlags = HideFlags.DontUnloadUnusedAsset
					};
					if (!tex.LoadImage(File.ReadAllBytes(f), false))
					{
						UnityEngine.Object.Destroy(tex);
						Main.Warn("Easter egg image could not be decoded (PNG/JPG only): " + f);
						continue;
					}
					tex.wrapMode = TextureWrapMode.Clamp;
					tex.filterMode = FilterMode.Trilinear;
					tex.anisoLevel = 4;
					FadeEdges(tex);
					tex.Apply(true, true);
					eggs.Add(tex);
				}
				catch (Exception e)
				{
					Main.Warn($"Easter egg {f} could not be loaded: {e.Message}");
				}
			}
			return eggs;
		}

		// Alpha zum Rand hin weich auf 0 (4 % der kürzeren Seite) → keine geraden Schnittkanten
		private static void FadeEdges(Texture2D tex)
		{
			int w = tex.width, h = tex.height;
			float band = Mathf.Max(2f, Mathf.Min(w, h) * 0.04f);
			var px = tex.GetPixels32();
			for (int y = 0; y < h; y++)
			{
				float fy = Mathf.Clamp01(Mathf.Min(y, h - 1 - y) / band);
				for (int x = 0; x < w; x++)
				{
					float f = Mathf.Min(fy, Mathf.Clamp01(Mathf.Min(x, w - 1 - x) / band));
					if (f >= 1f)
						continue;
					int i = y * w + x;
					px[i].a = (byte)(px[i].a * (f * f * (3f - 2f * f)));
				}
			}
			tex.SetPixels32(px);
		}

		/// <summary>Alle Wolkenbilder aus Textures/Clouds (einmal pro Sitzung, sRGB, mit Mipmaps, unkomprimiert).
		/// Normalerweise schon im Hauptmenü vorgeladen; sonst wird der Rest hier sofort geladen.</summary>
		internal static List<Texture2D> LoadSkySprites()
		{
			while (!LoadNext()) { }
			return skySprites!;
		}

		private static Texture2D? LoadFile(string path, string name)
		{
			try
			{
				var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, false)
				{
					name = "WeatherRework_" + name,
					hideFlags = HideFlags.DontUnloadUnusedAsset		// übersteht Resources.UnloadUnusedAssets beim Szenenwechsel
				};

				if (!tex.LoadImage(File.ReadAllBytes(path), false))
				{
					UnityEngine.Object.Destroy(tex);
					Main.Warn("Texture could not be decoded: " + path);
					return null;
				}

				tex.wrapMode = TextureWrapMode.Clamp;
				tex.filterMode = FilterMode.Trilinear;
				tex.anisoLevel = 4;
				// Die Wolkenbilder sind in der Farbe komplett weiß – die Form steckt nur im Alpha-Kanal. DXT5 speichert
				// Alpha nahezu verlustfrei (Ø-Fehler < 0,2/255) und braucht nur 1/4 des Grafikspeichers → alle 100 Bilder
				// in etwa so viel Speicher wie vorher 24 unkomprimierte.
				tex.Apply(true, false);		// Mipmaps erzeugen, noch lesbar für die Kompression
				if (tex.width % 4 == 0 && tex.height % 4 == 0)
					tex.Compress(true);		// RGBA32 → DXT5 (alle Mip-Stufen)
				tex.Apply(false, true);		// hochladen, CPU-Kopie freigeben
				Main.Log($"Texture loaded: {name} {tex.width}x{tex.height} {tex.format}");
				return tex;
			}
			catch (Exception e)
			{
				Main.Warn($"Texture {name} could not be loaded: {e.Message}");
				return null;
			}
		}
	}
}
