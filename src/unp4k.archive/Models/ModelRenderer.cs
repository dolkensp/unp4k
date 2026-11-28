using System;
using System.Numerics;
using System.Threading.Tasks;

namespace unp4k.archive.Models
{
	/// <summary>
	/// Orbit camera around a model's bounds (CryEngine is Z-up)
	/// </summary>
	public sealed class ModelCamera
	{
		/// <summary>Angle around the vertical axis, in radians</summary>
		public Single Yaw { get; set; } = -MathF.PI * 0.75f;

		/// <summary>Angle above the horizontal, in radians</summary>
		public Single Pitch { get; set; } = 0.35f;

		/// <summary>Distance from the centre: 1 fits the model's bounding sphere in view</summary>
		public Single Distance { get; set; } = 0.9f;

		public void Orbit(Single deltaYaw, Single deltaPitch)
		{
			this.Yaw += deltaYaw;
			this.Pitch = Math.Clamp(this.Pitch + deltaPitch, -1.55f, 1.55f);
		}

		public void Zoom(Single factor) => this.Distance = Math.Clamp(this.Distance * factor, 0.15f, 20f);
	}

	/// <summary>
	/// A small CPU rasteriser for previews: z-buffered, perspective-correct textured triangles with
	/// simple two-sided lighting. It needs no GPU or native code, so it works everywhere (including
	/// headless). The image is split into horizontal bands rendered in parallel.
	/// </summary>
	public static class ModelRenderer
	{
		/// <summary>
		/// Renders into <paramref name="pixels"/> (RGBA, little-endian: red in the low byte)
		/// </summary>
		public static void Render(LoadedModel model, ModelCamera camera, Int32 width, Int32 height, UInt32[] pixels)
		{
			if (pixels.Length < width * height) throw new ArgumentException("Pixel buffer is too small", nameof(pixels));

			var mesh = model.Mesh;
			var center = (model.VisibleMin + model.VisibleMax) / 2;
			var radius = Math.Max(1e-4f, model.VisibleRadius > 0 ? model.VisibleRadius : Vector3.Distance(model.VisibleMin, model.VisibleMax) / 2);

			// Fit the bounding sphere to the narrower field of view
			const Single verticalFov = MathF.PI / 4;
			var aspect = width / (Single)height;
			var horizontalFov = 2 * MathF.Atan(MathF.Tan(verticalFov / 2) * aspect);
			var fit = radius / MathF.Sin(Math.Min(verticalFov, horizontalFov) / 2);
			var distance = fit * camera.Distance;

			var direction = new Vector3(MathF.Cos(camera.Pitch) * MathF.Cos(camera.Yaw), MathF.Cos(camera.Pitch) * MathF.Sin(camera.Yaw), MathF.Sin(camera.Pitch));
			var eye = center + direction * distance;
			var near = Math.Max(radius * 0.01f, distance - radius * 1.5f);
			var far = distance + radius * 2f;

			var view = Matrix4x4.CreateLookAt(eye, center, Vector3.UnitZ);
			var projection = Matrix4x4.CreatePerspectiveFieldOfView(verticalFov, aspect, near, far);
			var viewProjection = view * projection;

			// Light from over the viewer's shoulder
			var light = Vector3.Normalize(direction + new Vector3(0.3f, -0.2f, 0.6f));

			// Project every vertex once
			var count = mesh.Positions.Length;
			var screen = new Vector4[count]; // x, y in pixels; z depth; w = 1/w for perspective correction

			for (var i = 0; i < count; i++)
			{
				var clip = Vector4.Transform(mesh.Positions[i], viewProjection);

				if (clip.W <= near * 0.5f)
				{
					screen[i] = new Vector4(Single.NaN);
					continue;
				}

				var inverseW = 1 / clip.W;
				screen[i] = new Vector4((clip.X * inverseW * 0.5f + 0.5f) * width, (0.5f - clip.Y * inverseW * 0.5f) * height, clip.Z * inverseW, inverseW);
			}

			// Background: soft vertical gradient
			for (var y = 0; y < height; y++)
			{
				var t = y / (Single)Math.Max(1, height - 1);
				var shade = (UInt32)(52 - t * 22);
				var row = 0xFF000000u | (shade + 6) << 16 | (shade + 2) << 8 | shade;
				Array.Fill(pixels, row, y * width, width);
			}

			var depth = new Single[width * height];
			Array.Fill(depth, Single.MaxValue);

			var bands = Math.Max(1, Math.Min(Environment.ProcessorCount * 2, height / 8));
			var bandHeight = (height + bands - 1) / bands;

			Parallel.For(0, bands, band =>
			{
				var top = band * bandHeight;
				var bottom = Math.Min(height, top + bandHeight);

				foreach (var submesh in mesh.Submeshes)
				{
					var material = model.MaterialFor(submesh);
					if (material?.Hidden == true) continue;

					var end = Math.Min(mesh.Indices.Length, submesh.FirstIndex + submesh.IndexCount) - 2;

					for (var i = submesh.FirstIndex; i < end; i += 3)
					{
						var a = mesh.Indices[i];
						var b = mesh.Indices[i + 1];
						var c = mesh.Indices[i + 2];

						if ((UInt32)a >= (UInt32)count || (UInt32)b >= (UInt32)count || (UInt32)c >= (UInt32)count) continue;

						DrawTriangle(mesh, material, screen, a, b, c, light, width, top, bottom, pixels, depth);
					}
				}
			});
		}

		private static void DrawTriangle(IvoModel mesh, ModelMaterial? material, Vector4[] screen, Int32 a, Int32 b, Int32 c, Vector3 light, Int32 width, Int32 top, Int32 bottom, UInt32[] pixels, Single[] depth)
		{
			var s0 = screen[a];
			var s1 = screen[b];
			var s2 = screen[c];

			if (Single.IsNaN(s0.X) || Single.IsNaN(s1.X) || Single.IsNaN(s2.X)) return;

			var minY = Math.Max(top, (Int32)MathF.Floor(MathF.Min(s0.Y, MathF.Min(s1.Y, s2.Y))));
			var maxY = Math.Min(bottom - 1, (Int32)MathF.Ceiling(MathF.Max(s0.Y, MathF.Max(s1.Y, s2.Y))));
			if (minY > maxY) return;

			var minX = Math.Max(0, (Int32)MathF.Floor(MathF.Min(s0.X, MathF.Min(s1.X, s2.X))));
			var maxX = Math.Min(width - 1, (Int32)MathF.Ceiling(MathF.Max(s0.X, MathF.Max(s1.X, s2.X))));
			if (minX > maxX) return;

			var area = (s1.X - s0.X) * (s2.Y - s0.Y) - (s2.X - s0.X) * (s1.Y - s0.Y);
			if (MathF.Abs(area) < 1e-8f) return;

			var inverseArea = 1 / area;

			// Two-sided lighting from the face normal
			var p0 = mesh.Positions[a];
			var normal = Vector3.Cross(mesh.Positions[b] - p0, mesh.Positions[c] - p0);
			var length = normal.Length();
			var shade = length > 0 ? 0.28f + 0.72f * MathF.Abs(Vector3.Dot(normal / length, light)) : 0.6f;

			var texture = material?.Texture;
			var color = (material?.Color ?? new Vector3(0.75f)) * shade * 255;
			var flat = 0xFF000000u | (UInt32)Math.Clamp(color.Z, 0, 255) << 16 | (UInt32)Math.Clamp(color.Y, 0, 255) << 8 | (UInt32)Math.Clamp(color.X, 0, 255);

			// Perspective-correct UVs: interpolate u/w, v/w and 1/w
			var uv0 = mesh.Uvs[a] * s0.W;
			var uv1 = mesh.Uvs[b] * s1.W;
			var uv2 = mesh.Uvs[c] * s2.W;
			var textureWidth = material?.TextureWidth ?? 0;
			var textureHeight = material?.TextureHeight ?? 0;
			var cutoff = (UInt32)(material?.AlphaCutoff ?? 0);

			// The material's diffuse colour tints its texture (as in CryEngine)
			var tint = (material?.Color ?? Vector3.One) * shade * 256;
			UInt32 tintR = (UInt32)Math.Clamp(tint.X, 0, 512), tintG = (UInt32)Math.Clamp(tint.Y, 0, 512), tintB = (UInt32)Math.Clamp(tint.Z, 0, 512);

			for (var y = minY; y <= maxY; y++)
			{
				var py = y + 0.5f;
				var row = y * width;

				for (var x = minX; x <= maxX; x++)
				{
					var px = x + 0.5f;

					// Barycentric weights (either winding: the mesh is drawn two-sided)
					var w0 = ((s1.X - px) * (s2.Y - py) - (s2.X - px) * (s1.Y - py)) * inverseArea;
					var w1 = ((s2.X - px) * (s0.Y - py) - (s0.X - px) * (s2.Y - py)) * inverseArea;
					var w2 = 1 - w0 - w1;

					if (w0 < 0 || w1 < 0 || w2 < 0) continue;

					var z = w0 * s0.Z + w1 * s1.Z + w2 * s2.Z;
					var index = row + x;
					if (z >= depth[index]) continue;

					if (texture == null)
					{
						depth[index] = z;
						pixels[index] = flat;
						continue;
					}

					var inverseW = w0 * s0.W + w1 * s1.W + w2 * s2.W;
					var u = (w0 * uv0.X + w1 * uv1.X + w2 * uv2.X) / inverseW;
					var v = (w0 * uv0.Y + w1 * uv1.Y + w2 * uv2.Y) / inverseW;

					// Repeat wrap, nearest sample
					u -= MathF.Floor(u);
					v -= MathF.Floor(v);
					var texel = texture[Math.Min(textureHeight - 1, (Int32)(v * textureHeight)) * textureWidth + Math.Min(textureWidth - 1, (Int32)(u * textureWidth))];

					// Alpha test: cut-out parts of decals and alpha-tested materials are not drawn
					if ((texel >> 24) < cutoff) continue;
					depth[index] = z;

					var r = ((texel & 0xFF) * tintR) >> 8;
					var g = (((texel >> 8) & 0xFF) * tintG) >> 8;
					var bl = (((texel >> 16) & 0xFF) * tintB) >> 8;
					pixels[index] = 0xFF000000u | Math.Min(255u, bl) << 16 | Math.Min(255u, g) << 8 | Math.Min(255u, r);
				}
			}
		}
	}
}
