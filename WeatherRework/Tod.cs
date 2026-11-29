//FILE:		Tod.cs

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace WeatherRework
{
	// =========================
	// ZUGRIFF AUF TOD_SKY ("Time of Day", Himmel von Derail Valley)
	// =========================
	// Per Reflection wie in Real Night Sky: kein fester Verweis auf die TOD-Typen nötig, und wenn ein Name in einer
	// Spielversion anders heißt, fällt nur diese eine Funktion aus statt der ganzen Mod.
	// Alle MemberInfos werden genau einmal gesucht und dann zwischengespeichert (kein Suchen pro Frame).
	internal static class Tod
	{
		private const BindingFlags Inst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase;

		private static bool searched;
		private static Type? skyType;
		private static PropertyInfo? instanceProp;
		private static MemberAccess? componentsMember, cloudsMember;

		/// <summary>Wolken-Parameter von TOD (TOD_CloudParameters); fehlende Namen bleiben null.</summary>
		internal static FloatParam? Coverage, Sharpness, Brightness;

		private static void Search()
		{
			if (searched)
				return;
			searched = true;

			foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
			{
				try
				{
					skyType = asm.GetType("TOD_Sky", false);
					if (skyType != null)
						break;
				}
				catch
				{
					// dynamische oder defekte Assemblies überspringen
				}
			}

			if (skyType == null)
			{
				Main.Warn("TOD_Sky type not found – WeatherRework cannot work with this game version.");
				return;
			}

			instanceProp = skyType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
			componentsMember = MemberAccess.Find(skyType, "Components");
			cloudsMember = MemberAccess.Find(skyType, "Clouds");

			var cloudsType = cloudsMember?.ValueType;
			if (cloudsType != null)
			{
				Coverage = FloatParam.Find(cloudsType, "Coverage");
				Sharpness = FloatParam.Find(cloudsType, "Sharpness");
				Brightness = FloatParam.Find(cloudsType, "Brightness");
			}

			Main.Info($"TOD_Sky found (Clouds: {cloudsType?.Name ?? "-"}, Coverage: {Coverage != null}, Sharpness: {Sharpness != null}, Brightness: {Brightness != null})");
		}

		/// <summary>Typ TOD_Sky (oder null, wenn das Spiel ihn nicht hat).</summary>
		internal static Type? SkyType
		{
			get
			{
				Search();
				return skyType;
			}
		}

		/// <summary>Aktive TOD_Sky-Instanz (oder null).</summary>
		internal static Component? Sky
		{
			get
			{
				Search();
				try
				{
					return instanceProp?.GetValue(null) as Component;
				}
				catch
				{
					return null;
				}
			}
		}

		internal static object? Components(Component sky) => componentsMember?.Get(sky);

		/// <summary>Wolken-Parameter-Objekt (Klasse oder Struct).</summary>
		internal static object? Clouds(Component sky) => cloudsMember?.Get(sky);

		/// <summary>Nur nötig, falls die Parameter ein Struct sind (dann arbeitet man auf einer Kopie).</summary>
		internal static void WriteBackClouds(Component sky, object clouds)
		{
			if (cloudsMember != null && cloudsMember.ValueType != null && cloudsMember.ValueType.IsValueType)
				cloudsMember.Set(sky, clouds);
		}

		/// <summary>Material/Renderer o. ä. aus TOD_Components per Name (z. B. "CloudMaterial").</summary>
		internal static T? ComponentMember<T>(object components, string name) where T : class
		{
			try
			{
				return MemberAccess.Find(components.GetType(), name)?.Get(components) as T;
			}
			catch
			{
				return null;
			}
		}

		/// <summary>Alle Zahlenwerte der Wolken-Parameter als eine Logzeile (einmal pro Welt).</summary>
		internal static string DescribeClouds(Component sky)
		{
			var clouds = Clouds(sky);
			if (clouds == null)
				return "-";

			var sb = new StringBuilder();
			var t = clouds.GetType();
			foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
				Append(sb, f.Name, f.FieldType, () => f.GetValue(clouds));
			foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
				if (p.CanRead && p.GetIndexParameters().Length == 0)
					Append(sb, p.Name, p.PropertyType, () => p.GetValue(clouds, null));
			return sb.ToString();
		}

		private static void Append(StringBuilder sb, string name, Type type, Func<object?> get)
		{
			if (!(type == typeof(float) || type == typeof(int) || type == typeof(bool) || type.IsEnum))
				return;
			try
			{
				object? v = get();
				if (sb.Length > 0)
					sb.Append(", ");
				sb.Append(name).Append('=').Append(v is float f ? f.ToString("0.###", CultureInfo.InvariantCulture) : v?.ToString());
			}
			catch
			{
				// Getter mit Nebenwirkungen/Fehlern ignorieren
			}
		}

		// =========================
		// HILFSKLASSEN
		// =========================
		internal sealed class MemberAccess
		{
			private readonly FieldInfo? field;
			private readonly PropertyInfo? prop;

			public Type? ValueType => field?.FieldType ?? prop?.PropertyType;

			private MemberAccess(FieldInfo? f, PropertyInfo? p)
			{
				field = f;
				prop = p;
			}

			private static readonly Dictionary<(Type, string), MemberAccess?> cache = new();

			public static MemberAccess? Find(Type type, string name)
			{
				if (cache.TryGetValue((type, name), out var hit))
					return hit;

				MemberAccess? result = null;
				var f = type.GetField(name, Inst);
				if (f != null)
				{
					result = new MemberAccess(f, null);
				}
				else
				{
					var p = type.GetProperty(name, Inst);
					if (p != null && p.CanRead && p.GetIndexParameters().Length == 0)
						result = new MemberAccess(null, p);
				}

				cache[(type, name)] = result;
				return result;
			}

			public object? Get(object target) => field != null ? field.GetValue(target) : prop?.GetValue(target, null);

			public void Set(object target, object? value)
			{
				if (field != null)
					field.SetValue(target, value);
				else if (prop != null && prop.CanWrite)
					prop.SetValue(target, value, null);
			}
		}

		internal sealed class FloatParam
		{
			public readonly string Name;
			private readonly MemberAccess access;

			private FloatParam(string name, MemberAccess access)
			{
				Name = name;
				this.access = access;
			}

			public static FloatParam? Find(Type type, string name)
			{
				var a = MemberAccess.Find(type, name);
				return a != null && a.ValueType == typeof(float) ? new FloatParam(name, a) : null;
			}

			public float Get(object clouds) => access.Get(clouds) is float f ? f : 0f;

			public void Set(object clouds, float value) => access.Set(clouds, value);
		}
	}
}
