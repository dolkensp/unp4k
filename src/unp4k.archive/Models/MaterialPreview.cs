using System;
using System.Collections.Generic;
using System.Numerics;

namespace unp4k.archive.Models
{
	/// <summary>
	/// Renders a material on a sphere ("material ball"), with the same CPU renderer as models
	/// </summary>
	public static class MaterialPreview
	{
		private static readonly Lazy<IvoModel> Sphere = new(() => CreateSphere(48, 24));

		/// <summary>
		/// Renders <paramref name="material"/> into a <paramref name="size"/>² RGBA image (red in the low byte)
		/// </summary>
		public static UInt32[] Render(ModelMaterial material, Int32 size)
		{
			var sphere = Sphere.Value;

			// Draw it even if the model would hide it (NoDraw, untextured decals): the point is to see it
			var shown = material.Hidden ? new ModelMaterial
			{
				Name = material.Name,
				Shader = material.Shader,
				Color = material.Color,
				TexturePath = material.TexturePath,
				Texture = material.Texture,
				TextureWidth = material.TextureWidth,
				TextureHeight = material.TextureHeight,
			} : material;

			var model = new LoadedModel
			{
				Mesh = sphere,
				Materials = new[] { shown },
				Warnings = Array.Empty<String>(),
				VisibleMin = sphere.BoundsMin,
				VisibleMax = sphere.BoundsMax,
				VisibleRadius = 1,
			};

			var pixels = new UInt32[size * size];
			ModelRenderer.Render(model, new ModelCamera { Yaw = -MathF.PI * 0.6f, Pitch = 0.3f, Distance = 1.02f }, size, size, pixels);
			return pixels;
		}

		/// <summary>
		/// A unit UV sphere, Z up, with the texture wrapped twice around and once top to bottom
		/// </summary>
		private static IvoModel CreateSphere(Int32 segments, Int32 rings)
		{
			var positions = new List<Vector3>();
			var uvs = new List<Vector2>();
			var indices = new List<Int32>();

			for (var ring = 0; ring <= rings; ring++)
			{
				var v = ring / (Single)rings;
				var theta = v * MathF.PI;

				for (var segment = 0; segment <= segments; segment++)
				{
					var u = segment / (Single)segments;
					var phi = u * MathF.PI * 2;
					positions.Add(new Vector3(MathF.Sin(theta) * MathF.Cos(phi), MathF.Sin(theta) * MathF.Sin(phi), MathF.Cos(theta)));
					uvs.Add(new Vector2(u * 2, v));
				}
			}

			var stride = segments + 1;

			for (var ring = 0; ring < rings; ring++)
			{
				for (var segment = 0; segment < segments; segment++)
				{
					var a = ring * stride + segment;
					var b = a + stride;
					indices.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
				}
			}

			var submeshes = new[] { new IvoSubmesh(0, 0, indices.Count, 0, positions.Count) };
			return new IvoModel(positions.ToArray(), uvs.ToArray(), new UInt32[positions.Count], indices.ToArray(), submeshes, new Vector3(-1), new Vector3(1), null);
		}
	}
}
