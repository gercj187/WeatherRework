//FILE:		CloudShadows.cs

using System;
using UnityEngine;

namespace WeatherRework
{
	// =========================
	// WOLKENSCHATTEN (optional)
	// =========================
	// Über ein "Cookie" am Sonnenlicht (eingebaute Unity-Funktion, kein eigener Shader nötig):
	// Eine Textur, die das Licht auf die Welt projiziert – weiß = Licht, dunkel = Schatten. Die Mod zeichnet dort für jede
	// sichtbare Wolke einen weichen Fleck an die Stelle, an der ihr Schatten liegt (Projektion entlang des Lichts macht
	// Unity selbst). Die Schatten ziehen dadurch exakt mit den Wolken mit.
	//
	// Nachts hängt TOD dasselbe Licht an den Mond → Mondschatten (eigene Stärke, weiches Überblenden beim Wechsel).
	// Das Licht hatte vorher evtl. schon ein Cookie → wird gemerkt und beim Abschalten zurückgesetzt.
	internal sealed class CloudShadows : MonoBehaviour
	{
		private const int Size = 1024;
		private const float CookieSize = CloudField.Radius * 2.4f;		// eine Kachel deckt den ganzen Sichtkreis ab

		private CloudField field = null!;
		private Light? light;
		private RenderTexture? rt;
		private Material? mat;
		private Texture? originalCookie;
		private float originalCookieSize;
		private bool applied;
		private int frame;

		// Tag/Nacht: TOD hängt sein Licht tagsüber an die Sonne, nachts an den Mond.
		// Beim Wechsel springt die Lichtrichtung → Schatten aus- und mit neuer Richtung weich wieder einblenden.
		private float fade;				// 0…1 aktuelle Einblendung
		private Vector3 lastLightDir;
		private bool lastWasMoon;
		private float diagTimer;
		private bool diagNightDone;

		internal static CloudShadows Create(CloudField field)
		{
			var s = field.gameObject.AddComponent<CloudShadows>();
			s.field = field;
			return s;
		}

		private bool Prepare()
		{
			light = field.Sun;
			if (light == null || light.type != LightType.Directional)
				return false;

			if (mat == null)
			{
				var shader = Shader.Find("Hidden/Internal-Colored");
				if (shader == null)
				{
					Main.Warn("Cloud shadows: shader Hidden/Internal-Colored not found.");
					enabled = false;
					return false;
				}
				mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
				// Ziel = Ziel × (1 − Deckung): dunkelt nur ab, hellt nie auf
				mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
				mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
				mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
				mat.SetInt("_ZWrite", 0);
				mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
			}

			if (rt == null)
			{
				rt = new RenderTexture(Size, Size, 0, RenderTextureFormat.ARGB32)
				{
					name = "WeatherRework.ShadowCookie",
					wrapMode = TextureWrapMode.Repeat,
					filterMode = FilterMode.Bilinear,
					useMipMap = false
				};
				rt.Create();
			}

			if (!applied)
			{
				originalCookie = light.cookie;
				originalCookieSize = light.cookieSize;
				applied = true;
				Main.Info($"Cloud shadows on light '{light.name}' (lossy scale {light.transform.lossyScale}, previous cookie: {(originalCookie != null ? originalCookie.name : "none")})");
			}
			return true;
		}

		private void LateUpdate()
		{
			var s = Main.Settings;
			if (!s.shadows || !s.skyClouds || !Main.ModEnabled)
			{
				Restore();
				return;
			}

			// jedes 2. Frame reicht (Schatten bewegen sich langsam)
			if ((++frame & 1) == 1 && applied)
				return;

			if (!Prepare())
				return;

			Vector3 lightDir = -light!.transform.forward;
			bool moon = IsMoonLight(lightDir);
			float dt = Time.deltaTime * 2f;		// nur jedes 2. Frame

			// Richtungssprung (Sonne ↔ Mond) → Schatten ausblenden, dann mit neuer Richtung einblenden
			if (lastLightDir.sqrMagnitude > 0.5f && (moon != lastWasMoon || Vector3.Angle(lastLightDir, lightDir) > 15f))
				fade = 0f;
			lastLightDir = lightDir;
			lastWasMoon = moon;

			float target = moon ? (s.moonShadows ? 1f : 0f) : s.shadowStrength;		// Mondlicht ist schwach → volle Deckung
			fade = Mathf.MoveTowards(fade, 1f, dt / 4f);	// ~4 s weich einblenden
			float strength = target * fade * Mathf.Clamp01(lightDir.y * 8f);		// tief stehendes Licht → schwächer

			var prev = RenderTexture.active;
			RenderTexture.active = rt;
			GL.Clear(false, true, Color.white);

			if (strength > 0.01f)
			{
				GL.PushMatrix();
				GL.LoadOrtho();
				mat!.SetPass(0);
				GL.Begin(GL.TRIANGLES);

				// Lichtraum OHNE Skalierung: das Licht hängt bei TOD am (auf Sichtweite hochskalierten) Himmelsobjekt.
				// Mit worldToLocalMatrix schrumpften alle Schatten auf einen Punkt unter der Kamera → "immer dunkel".
				Matrix4x4 w2l = Matrix4x4.TRS(light.transform.position, light.transform.rotation, Vector3.one).inverse;
				field.ForEachCloud((pos, width, height, alpha) =>
				{
					Vector3 l = w2l.MultiplyPoint3x4(pos);
					// Unity: uv = 0.5 + Lichtraum.xy / cookieSize (Kachel um den Lichtursprung zentriert, wiederholt)
					float u = Frac(0.5f + l.x / CookieSize);
					float v = Frac(0.5f + l.y / CookieSize);
					float ru = width * 0.42f / CookieSize;
					float rv = height * 0.5f / CookieSize + ru * 0.35f;
					float a = Mathf.Clamp01(alpha) * strength;

					Blob(u, v, ru, rv, a);
					// am Kachelrand zusätzlich auf der Gegenseite (Wiederholung)
					if (u - ru < 0f) Blob(u + 1f, v, ru, rv, a);
					if (u + ru > 1f) Blob(u - 1f, v, ru, rv, a);
					if (v - rv < 0f) Blob(u, v + 1f, ru, rv, a);
					if (v + rv > 1f) Blob(u, v - 1f, ru, rv, a);
				});

				GL.End();
				GL.PopMatrix();
			}

			RenderTexture.active = prev;

			light.cookie = rt;
			light.cookieSize = CookieSize;
		}

		// Hängt das Licht gerade am Mond? (Richtung näher am Mond als an der Sonne und Sonne unter dem Horizont)
		private bool IsMoonLight(Vector3 lightDir)
		{
			var sky = Tod.Sky;
			if (sky == null)
				return false;
			Vector3 sunDir = WeatherState.SunDirection(sky, null);
			if (sunDir == Vector3.up)		// Sonnenrichtung unbekannt (Fallback) → als Sonne behandeln
				return false;
			Vector3 moonDir = WeatherState.MoonDirection(sky, sunDir);
			bool moon = sunDir.y < 0f && Vector3.Dot(lightDir, moonDir) > Vector3.Dot(lightDir, sunDir);

			// einmalige Diagnose nachts: folgt das Licht wirklich dem Mond?
			if (!diagNightDone && sunDir.y < -0.15f && moonDir.y > 0.15f && (diagTimer += Time.deltaTime) > 10f)
			{
				diagNightDone = true;
				Main.Info($"Moon shadows: light '{light!.name}' angle to moon {Vector3.Angle(lightDir, moonDir):F1}°, to sun {Vector3.Angle(lightDir, sunDir):F1}°, intensity {light.intensity:F3}, enabled {light.enabled}");
			}
			return moon;
		}

		// weicher Fleck: Mitte deckend, Rand durchsichtig (Dreiecksfächer)
		private static void Blob(float u, float v, float ru, float rv, float a)
		{
			const int seg = 18;
			for (int i = 0; i < seg; i++)
			{
				float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
				GL.Color(new Color(0f, 0f, 0f, a));
				GL.Vertex3(u, v, 0f);
				GL.Color(new Color(0f, 0f, 0f, 0f));
				GL.Vertex3(u + Mathf.Cos(a0) * ru, v + Mathf.Sin(a0) * rv, 0f);
				GL.Vertex3(u + Mathf.Cos(a1) * ru, v + Mathf.Sin(a1) * rv, 0f);
			}
		}

		private static float Frac(float x) => x - Mathf.Floor(x);

		private void Restore()
		{
			if (!applied)
				return;
			applied = false;
			if (light != null)
			{
				light.cookie = originalCookie;
				light.cookieSize = originalCookieSize;
			}
		}

		private void OnDisable() => Restore();

		private void OnDestroy()
		{
			Restore();
			if (rt != null)
			{
				rt.Release();
				Destroy(rt);
			}
			if (mat != null)
				Destroy(mat);
		}
	}
}
