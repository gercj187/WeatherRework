//FILE:		Settings.cs

using System.IO;
using UnityEngine;
using UnityModManagerNet;

namespace WeatherRework
{
	// =========================
	// EINSTELLUNGEN
	// =========================
	// Wirksam ist immer Main.Settings:
	//   Einzelspieler / Host → die eigenen Einstellungen (Settings.xml)
	//   MP-Client            → die Werte des Hosts (eigene Datei bleibt unangetastet)
	//
	// Zwei Hauptschalter:
	//   moddedSky     → Fotowolken, Vanilla-Wolken aus, Himmel/Licht nach Regen, Schatten, Mondlicht, Easter Eggs
	//   moddedWeather → Regenstärke, Regen braucht Wolken, Regen schräg im Wind
	// Feste Werte, die früher einstellbar waren, sind unten als Eigenschaften (nicht gespeichert) hinterlegt,
	// damit der übrige Code unverändert darauf zugreift.
	public class WeatherReworkSettings : UnityModManager.ModSettings
	{
		// --- Himmel ---
		public bool moddedSky = true;
		public int cloudsMin = 5;				// klarer Himmel (0 % Bewölkung): zufällig zwischen min und max Wolken
		public int cloudsMax = 15;
		public float densityRate = 2f;			// Wolkendichte-Rate x0,5 / x1,0 / x1,5 / x2,0 (x1,0 = eine Wolke je 1 % Bewölkung)
		public float sizeMin = 2.5f;			// interner Größenfaktor 2,5…8 (angezeigt als 1…5)
		public float sizeMax = 5.25f;
		public bool eggsOn = true;				// Easter Eggs
		public float eggChance = 0.05f;			// Chance pro Spieltag (1…10 %)
		public bool cloudShadows = true;
		public float moonlight = 1.5f;			// Mondlicht 100…250 %

		// --- Wetter ---
		public bool moddedWeather = true;
		public float rainStrength = 5f;			// Regen-Partikel × (1…10)
		public bool windAffectsRain = true;		// Regen schräg im Wind (45° bei maximalem Wind)

		// --- lokal (nicht synchronisiert) ---
		public bool debugLog = false;
		public bool ownLogFile = false;

		// Grenzen
		public const int ClearMinLimit = 10, ClearMaxLimit = 20;
		public const int CloudsLimit = 40;			// Obergrenze der Wolken insgesamt
		public const float SizeLow = 2.5f, SizeHigh = 8f;
		public const float MoonlightMin = 1f, MoonlightMax = 2.5f;
		public const float RainBoostMax = 10f;
		public const float EggChanceMin = 0.01f, EggChanceMax = 0.10f;

		// =========================
		// ABGELEITETE / FESTE WERTE (nicht gespeichert)
		// =========================
		public bool hideVanilla => moddedSky;
		public bool neutralSky => moddedSky;
		public bool neutralLight => moddedSky;
		public bool skyClouds => moddedSky;
		public bool shadows => moddedSky && cloudShadows;
		public bool moonShadows => true;
		public float moonContrast => moddedSky ? moonlight : 0f;
		public bool easterEggs => moddedSky && eggsOn;
		public float percentPerCloud => 1f / Mathf.Max(0.5f, densityRate);
		public float windFactor => 1f;
		public bool windInvert => false;
		public float stormDarkness => 1f;
		public float colorStrength => 1f;
		public float lightningGlow => 1f;
		public float shadowStrength => 1f;
		public bool rainNeedsClouds => moddedWeather;
		public float rainBoost => moddedWeather ? rainStrength : 1f;
		public bool rainWind => moddedWeather && windAffectsRain;

		/// <summary>Größenfaktor intern (2,5…8) → Anzeige (1…5).</summary>
		public static float SizeToDisplay(float v) => 1f + (v - SizeLow) / (SizeHigh - SizeLow) * 4f;
		public static float SizeFromDisplay(float d) => SizeLow + (d - 1f) / 4f * (SizeHigh - SizeLow);

		public override void Save(UnityModManager.ModEntry modEntry)
		{
			Save(this, modEntry);
		}

		public void Sanitize()
		{
			cloudsMin = Mathf.Clamp(cloudsMin, 0, ClearMinLimit);
			cloudsMax = Mathf.Clamp(cloudsMax, cloudsMin, ClearMaxLimit);
			densityRate = Mathf.Clamp(Mathf.Round(densityRate * 2f) / 2f, 0.5f, 2f);		// nur x0,5 / x1,0 / x1,5 / x2,0
			sizeMin = Mathf.Clamp(sizeMin, SizeLow, SizeHigh);
			sizeMax = Mathf.Clamp(sizeMax, sizeMin, SizeHigh);
			eggChance = Mathf.Clamp(eggChance, EggChanceMin, EggChanceMax);
			moonlight = Mathf.Clamp(moonlight, MoonlightMin, MoonlightMax);
			rainStrength = Mathf.Clamp(rainStrength, 1f, RainBoostMax);
		}

		public WeatherReworkSettings Clone() => (WeatherReworkSettings)MemberwiseClone();

		/// <summary>Wolken bei einer Bewölkung (0…1), mit zufälliger Grundmenge zwischen min und max.</summary>
		public float CloudsFor(float coverage, float baseCount) => baseCount + coverage * 100f / percentPerCloud;

		// =========================
		// MULTIPLAYER (Host → Clients)
		// =========================
		public void WriteSync(BinaryWriter w)
		{
			w.Write(moddedSky);
			w.Write(cloudsMin); w.Write(cloudsMax);
			w.Write(densityRate);
			w.Write(sizeMin); w.Write(sizeMax);
			w.Write(eggsOn); w.Write(eggChance);
			w.Write(cloudShadows);
			w.Write(moonlight);
			w.Write(moddedWeather);
			w.Write(rainStrength);
			w.Write(windAffectsRain);
		}

		public void ReadSync(BinaryReader r)
		{
			moddedSky = r.ReadBoolean();
			cloudsMin = r.ReadInt32(); cloudsMax = r.ReadInt32();
			densityRate = r.ReadSingle();
			sizeMin = r.ReadSingle(); sizeMax = r.ReadSingle();
			eggsOn = r.ReadBoolean(); eggChance = r.ReadSingle();
			cloudShadows = r.ReadBoolean();
			moonlight = r.ReadSingle();
			moddedWeather = r.ReadBoolean();
			rainStrength = r.ReadSingle();
			windAffectsRain = r.ReadBoolean();
		}
	}
}
