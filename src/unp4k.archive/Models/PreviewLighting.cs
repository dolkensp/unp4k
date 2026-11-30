using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace unp4k.archive.Models
{
	/// <summary>
	/// A light as the preview draws it: where it is, which way it shines, its colour times its
	/// intensity, how far it reaches, and its cone as cosines (-1 for a light that shines every way)
	/// </summary>
	public readonly record struct PreviewLight(Vector3 Position, Vector3 Direction, Vector3 Color, Single Radius, Single CosOuter, Single CosInner, Boolean Ambient);

	/// <summary>
	/// How the preview lights a model with its interior lights (the GPU view's shader does the same
	/// per pixel). A surface catches a light only on the side facing the viewer, so lights inside a
	/// ship do not show through onto its hull (the preview has no shadows). Each light fades to
	/// nothing at its radius.
	/// </summary>
	public static class PreviewLighting
	{
		/// <summary>
		/// The most lights drawn at once (the GPU view's shader takes this many)
		/// </summary>
		public const Int32 MaxLights = 48;

		/// <summary>
		/// How bright an authored intensity of 1 is in the preview
		/// </summary>
		public const Single Gain = 4.0f;

		/// <summary>
		/// The base light (from over the viewer's shoulder) while the interior lights are on: dim, so
		/// they show
		/// </summary>
		public const Single LitAmbient = 0.16f, LitDiffuse = 0.34f;

		/// <summary>
		/// The model's lights in their normal state, as the preview draws them (lights that give no
		/// light left out)
		/// </summary>
		public static PreviewLight[] Of(IReadOnlyList<PlacedLight> lights)
		{
			var list = new List<PreviewLight>(lights.Count);
			foreach (var light in lights)
			{
				var state = light.Light.Default;
				var radius = light.Light.Radius > 0 ? light.Light.Radius : 3;
				if (state.Intensity <= 0 || radius <= 0) continue;

				var (cosOuter, cosInner) = light.Light.Kind switch
				{
					// A projector's cone (FOV is its full angle); a planar light lights the half in front of it
					SocLightKind.Projector when light.Light.Fov is > 0 and < 179.5f => (MathF.Cos(light.Light.Fov * 0.5f * MathF.PI / 180), MathF.Cos(light.Light.Fov * 0.4f * MathF.PI / 180)),
					SocLightKind.Planar => (0f, 0.35f),
					_ => (-1f, -1f),
				};

				list.Add(new PreviewLight(light.Position, light.Direction, state.Color * state.Intensity, radius, cosOuter, cosInner, light.Light.Kind == SocLightKind.Ambient));
			}

			return list.ToArray();
		}

		/// <summary>
		/// Up to <paramref name="max"/> lights that matter most from <paramref name="eye"/>: those
		/// whose reach is nearest (a light the viewer is inside comes first)
		/// </summary>
		public static PreviewLight[] Nearest(PreviewLight[] lights, Vector3 eye, Int32 max = MaxLights)
		{
			if (lights.Length <= max) return lights;
			return lights.OrderBy(l => Vector3.Distance(l.Position, eye) - l.Radius).Take(max).ToArray();
		}

		/// <summary>
		/// The light falling on a point of a surface: <paramref name="normal"/> is the surface's
		/// normal turned to face the viewer; <paramref name="gain"/> how bright an authored intensity
		/// of 1 is (<see cref="Gain"/> times the viewer's brightness)
		/// </summary>
		public static Vector3 At(ReadOnlySpan<PreviewLight> lights, Vector3 point, Vector3 normal, Single gain = Gain)
		{
			var sum = Vector3.Zero;
			foreach (var light in lights)
			{
				var toLight = light.Position - point;
				var distanceSquared = toLight.LengthSquared();
				var radiusSquared = light.Radius * light.Radius;
				if (distanceSquared >= radiusSquared) continue;

				var distance = MathF.Sqrt(distanceSquared);
				var direction = distance > 1e-5f ? toLight / distance : normal;
				var window = 1 - distanceSquared / radiusSquared;
				var reach = window * window;

				var facing = light.Ambient ? 0.6f : MathF.Max(0, Vector3.Dot(normal, direction));
				if (facing <= 0) continue;

				var cone = 1f;
				if (light.CosOuter > -1)
				{
					var along = Vector3.Dot(-direction, light.Direction);
					cone = SmoothStep(light.CosOuter, light.CosInner, along);
					if (cone <= 0) continue;
				}

				sum += light.Color * (reach * facing * cone * gain);
			}

			return sum;
		}

		private static Single SmoothStep(Single edge0, Single edge1, Single x)
		{
			var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
			return t * t * (3 - 2 * t);
		}
	}
}
