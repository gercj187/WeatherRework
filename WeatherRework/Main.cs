//FILE:		Main.cs

using System;
using System.Collections;
using System.IO;
using DV.Utils;
using UnityEngine;
using UnityModManagerNet;

namespace WeatherRework
{
	// =========================
	// CLOUD REWORK
	// =========================
	// Ersetzt die Wolken-Texturen des Himmels (TOD_Sky) und formt die Wolken je nach Wetter um.
	// Das Wetter selbst bleibt beim Spiel (und wird im Multiplayer von der Multiplayer-Mod synchronisiert):
	// Die Mod liest die Wolkenbedeckung, die das Spiel gerade setzt, und leitet daraus den Look ab.
	//
	// Keine Harmony-Patches: ein einziges Event-Abo (WorldStreamingInit.LoadingFinished) und ein MonoBehaviour am
	// TOD_Sky-Objekt (verschwindet automatisch mit der Welt). Das Wetter des Spiels wird nur gelesen, nie verändert.
	public static class Main
	{
		public static UnityModManager.ModEntry Mod = null!;

		/// <summary>Eigene Einstellungen (Settings.xml).</summary>
		public static WeatherReworkSettings LocalSettings = null!;

		/// <summary>Wirksame Einstellungen: Einzelspieler/Host = LocalSettings, MP-Client = Werte des Hosts.</summary>
		public static WeatherReworkSettings Settings = null!;

		public static bool ModEnabled { get; private set; } = true;

		private static bool loadingHooked;
		private static float nextWindSync;
		private static bool hostDirty;
		private static float hostDirtySince;

		// =========================
		// LOG (nur Wichtiges; Details nur mit Debug-Log)
		// =========================
		public static bool DebugOn => LocalSettings != null && LocalSettings.debugLog;

		public static void Log(string msg)
		{
			if (DebugOn)
				Write("[WeatherRework] " + msg, false);
		}

		public static void Info(string msg) => Write("[WeatherRework] " + msg, false);

		public static void Warn(string msg) => Write("[WeatherRework] " + msg, true);

		// Option "Eigenständiges Mod-Log": alles in WeatherRework.log direkt neben Player.log
		// (…\AppData\LocalLow\Altfuture\Derail Valley). Pro Spielstart neu; das vorige wird wie bei Unity
		// als WeatherRework-prev.log aufgehoben. Jede Zeile mit Uhrzeit, sofort geschrieben.
		internal static string LogFilePath => Path.Combine(Application.persistentDataPath, "WeatherRework.log");
		private static string PrevLogFilePath => Path.Combine(Application.persistentDataPath, "WeatherRework-prev.log");
		private static StreamWriter? logWriter;
		private static bool logFailed;

		private static void Write(string line, bool warning)
		{
			if (LocalSettings != null && LocalSettings.debugLog && LocalSettings.ownLogFile && !logFailed)		// nur mit Debug-Log
			{
				try
				{
					if (logWriter == null)
					{
						if (File.Exists(LogFilePath))
						{
							if (File.Exists(PrevLogFilePath))
								File.Delete(PrevLogFilePath);
							File.Move(LogFilePath, PrevLogFilePath);
						}
						logWriter = new StreamWriter(LogFilePath, false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
						logWriter.WriteLine($"WeatherRework log – started {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
					}
					logWriter.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {(warning ? "WARN " : "")}{line}");
					return;
				}
				catch (Exception e)
				{
					logFailed = true;
					Debug.LogWarning("[WeatherRework] Own log file not writable, using Player.log: " + e.Message);
				}
			}
			if (warning) Debug.LogWarning(line);
			else Debug.Log(line);
		}

		// =========================
		// LOAD
		// =========================
		public static bool Load(UnityModManager.ModEntry modEntry)
		{
			Mod = modEntry;
			LocalSettings = UnityModManager.ModSettings.Load<WeatherReworkSettings>(modEntry) ?? new WeatherReworkSettings();
			LocalSettings.Sanitize();
			Settings = LocalSettings;

			Loc.LoadExternal(modEntry.Path);
			CloudTextures.Init(Path.Combine(modEntry.Path, "Textures"));
			CloudTextures.StartPreload();		// Wolkenbilder schon im Hauptmenü laden (1 Bild pro Frame) → kein Ruckeln in der Welt

			modEntry.OnGUI = SettingsGui.Draw;
			modEntry.OnSaveGUI = OnSaveGUI;
			modEntry.OnToggle = OnToggle;
			modEntry.OnUpdate = OnUpdate;
			modEntry.OnLateUpdate = InitMultiplayer;		// erst wenn alle Mods geladen sind

			// genau EIN Abo pro Spielsitzung (nicht in jedem WorldStreamingInit.Awake neu)
			if (!loadingHooked)
			{
				loadingHooked = true;
				WorldStreamingInit.LoadingFinished += OnLoadingFinished;
			}

			// Mod während einer laufenden Welt aktiviert (z. B. per UMM-Schalter)
			if (WorldStreamingInit.IsLoaded)
				OnLoadingFinished();

			return true;
		}

		private static bool OnToggle(UnityModManager.ModEntry modEntry, bool value)
		{
			ModEnabled = value;
			if (value)
			{
				if (WorldStreamingInit.IsLoaded)
					OnLoadingFinished();
			}
			else
			{
				CloudController.DetachAll();		// stellt Original-Texturen und -Werte wieder her
			}
			return true;
		}

		private static void OnSaveGUI(UnityModManager.ModEntry modEntry)
		{
			LocalSettings.Sanitize();
			LocalSettings.Save(modEntry);		// nie Host-Werte in die eigene Datei schreiben
			Mp.BroadcastSettings();
		}

		private static void InitMultiplayer(UnityModManager.ModEntry modEntry, float dt)
		{
			modEntry.OnLateUpdate = null;
			Mp.Initialize(modEntry);
		}

		// Host: geänderte Einstellungen gesammelt (höchstens alle 0,5 s) und alle 5 s die Windverschiebung an die Clients
		private static float nextAttachPoll;

		private static void OnUpdate(UnityModManager.ModEntry modEntry, float dt)
		{
			// So früh wie möglich anhängen (noch im Ladebildschirm): sobald Himmel und Wettersystem der Welt existieren.
			// Dann sieht man nie die Vanilla-Wolken und das Umstellen passiert unsichtbar.
			if (ModEnabled && CloudController.Current == null && Time.unscaledTime >= nextAttachPoll)
			{
				nextAttachPoll = Time.unscaledTime + 0.2f;
				if (DV.WeatherSystem.WeatherDriver.Instance != null && Tod.Sky != null)
					CloudController.TryAttach();
			}

			if (!Mp.Available)
				return;

			if (hostDirty && Time.unscaledTime - hostDirtySince >= 0.5f)
			{
				hostDirty = false;
				Mp.BroadcastSettings();
			}

			if (Time.unscaledTime >= nextWindSync)
			{
				nextWindSync = Time.unscaledTime + 5f;
				var field = CloudController.Current?.Field;
				if (field != null && Mp.IsHost)
					Mp.BroadcastWind(field.OffsetX, field.OffsetZ);
			}
		}

		/// <summary>MP-Client: Windverschiebung des Hosts.</summary>
		internal static void ApplyHostWind(double x, double z)
		{
			CloudController.Current?.Field?.ApplyHostOffset(x, z);
		}

		/// <summary>Aus der Settings-GUI: Werte geändert → sofort anwenden, Host verteilt sie kurz danach.</summary>
		internal static void SettingsChanged()
		{
			LocalSettings.Sanitize();
			CloudController.Current?.SettingsChanged();
			if (Mp.IsHost && !hostDirty)
			{
				hostDirty = true;
				hostDirtySince = Time.unscaledTime;
			}
		}

		// =========================
		// WELT GELADEN
		// =========================
		private static void OnLoadingFinished()
		{
			if (!ModEnabled)
				return;

			var cm = SingletonBehaviour<CoroutineManager>.Instance;
			if (cm != null)
				cm.Run(AttachDelayed());
			else
				CloudController.TryAttach();
		}

		// ein paar Frames warten, bis TOD_Sky und das Wettersystem laufen
		private static IEnumerator AttachDelayed()
		{
			for (int i = 0; i < 10; i++)
				yield return null;

			if (ModEnabled)
			{
				CloudController.TryAttach();
				// schon im Ladebildschirm angehängt → Himmel jetzt mit dem echten Wetter sofort neu aufbauen (ohne Einblenden)
				CloudController.Current?.Field?.Rebuild();
			}
		}

		// =========================
		// MULTIPLAYER
		// =========================
		/// <summary>MP-Client: Werte vom Host übernehmen.</summary>
		internal static void ApplyHostSettings(BinaryReader r)
		{
			var s = LocalSettings.Clone();
			s.ReadSync(r);
			s.Sanitize();
			Settings = s;
			CloudController.Current?.SettingsChanged();
		}

		/// <summary>Verbindung getrennt: wieder die eigenen Einstellungen.</summary>
		internal static void RestoreLocalSettings()
		{
			CloudController.Current?.Field?.ResetHostOffset();
			if (ReferenceEquals(Settings, LocalSettings))
				return;
			Settings = LocalSettings;
			CloudController.Current?.SettingsChanged();
		}
	}
}
