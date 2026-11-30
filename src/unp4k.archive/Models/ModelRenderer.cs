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
		public Single Distance { get; set; } = 1f;

		public void Orbit(Single deltaYaw, Single deltaPitch)
		{
			this.Yaw += deltaYaw;
			this.Pitch = Math.Clamp(this.Pitch + deltaPitch, -1.55f, 1.55f);
		}

		public void Zoom(Single factor) => this.Distance = Math.Clamp(this.Distance * factor, 0.02f, 20f);

		/// <summary>
		/// Where the camera looks, relative to the centre of the model's bounds, in units of its radius
		/// </summary>
		public Vector3 Offset { get; set; }

		/// <summary>
		/// Moves the camera sideways and up/down by a drag of (dx, dy) pixels in a viewport
		/// <paramref name="viewHeight"/> pixels high, so the model follows the pointer
		/// </summary>
		public void Pan(Single dx, Single dy, Single viewHeight)
		{
			var (right, up) = this.Axes();

			// At the target's distance the view is 2·tan(fov/2)·distance high; distance is in radii
			// (1 fits the sphere: 1/sin(fov/2)), so a pixel is this many radii
			const Single verticalFov = MathF.PI / 4;
			var perPixel = 2 * MathF.Tan(verticalFov / 2) * this.Distance / MathF.Sin(verticalFov / 2) / Math.Max(1, viewHeight);
			this.Offset += (-dx * right + dy * up) * perPixel;
		}

		/// <summary>
		/// The view's right and up directions
		/// </summary>
		private (Vector3 Right, Vector3 Up) Axes()
		{
			var direction = new Vector3(MathF.Cos(this.Pitch) * MathF.Cos(this.Yaw), MathF.Cos(this.Pitch) * MathF.Sin(this.Yaw), MathF.Sin(this.Pitch));
			var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, direction));
			var up = Vector3.Cross(direction, right);
			return (right, up);
		}

		/// <summary>
		/// View and projection for a model in a viewport of the given aspect ratio: the bounding
		/// sphere fits the narrower field of view at <see cref="Distance"/> 1. The light comes from
		/// over the viewer's shoulder.
		/// </summary>
		public CameraView ViewFor(LoadedModel model, Single aspect)
		{
			var radius = Math.Max(1e-4f, model.VisibleRadius > 0 ? model.VisibleRadius : Vector3.Distance(model.VisibleMin, model.VisibleMax) / 2);
			var center = (model.VisibleMin + model.VisibleMax) / 2 + this.Offset * radius;

			const Single verticalFov = MathF.PI / 4;
			var horizontalFov = 2 * MathF.Atan(MathF.Tan(verticalFov / 2) * aspect);
			var distance = radius / MathF.Sin(Math.Min(verticalFov, horizontalFov) / 2) * this.Distance;

			var direction = new Vector3(MathF.Cos(this.Pitch) * MathF.Cos(this.Yaw), MathF.Cos(this.Pitch) * MathF.Sin(this.Yaw), MathF.Sin(this.Pitch));
			var eye = center + direction * distance;
			// Panned, the model may be behind the target: keep it all within the depth range
			var reach = radius * (1.5f + this.Offset.Length());
			var near = Math.Max(radius * 0.005f, distance - reach);
			var far = distance + reach + radius;

			var view = Matrix4x4.CreateLookAt(eye, center, Vector3.UnitZ);
			var projection = Matrix4x4.CreatePerspectiveFieldOfView(verticalFov, aspect, near, far);
			return new CameraView(view * projection, eye, Vector3.Normalize(direction + new Vector3(0.3f, -0.2f, 0.6f)), near);
		}
	}

	/// <summary>
	/// How models are drawn (named as in Blender's viewport)
	/// </summary>
	public enum ModelViewMode
	{
		/// <summary>Materials, textures and paint</summary>
		Textured,

		/// <summary>Plain grey surfaces, to see the shape</summary>
		Solid,

		/// <summary>Triangle edges only</summary>
		Wireframe,
	}

	/// <param name="ViewProjection">World to clip space (row vectors, as System.Numerics)</param>
	public readonly record struct CameraView(Matrix4x4 ViewProjection, Vector3 Eye, Vector3 Light, Single Near);

	/// <summary>
	/// A small CPU rasteriser for previews: z-buffered, perspective-correct textured triangles with
	/// simple two-sided lighting. It needs no GPU or native code, so it works everywhere (including
	/// headless). The image is split into horizontal bands rendered in parallel.
	/// </summary>
	public static class ModelRenderer
	{
		private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Collections.Generic.IReadOnlyList<PlacedLight>, PreviewLight[]> PreviewLights = new();

		/// <summary>
		/// The model's interior lights as the preview draws them (worked out once per model)
		/// </summary>
		public static PreviewLight[] LightsOf(LoadedModel model) => model.Lights.Count == 0 ? Array.Empty<PreviewLight>() : PreviewLights.GetValue(model.Lights, PreviewLighting.Of);

		/// <summary>
		/// Renders into <paramref name="pixels"/> (RGBA, little-endian: red in the low byte), lit by
		/// the model's interior lights when <paramref name="lights"/> is set and it has any
		/// </summary>
		public static void Render(LoadedModel model, ModelCamera camera, Int32 width, Int32 height, UInt32[] pixels, ModelViewMode mode = ModelViewMode.Textured, Boolean lights = false, Single lightBrightness = 1)
		{
			if (pixels.Length < width * height) throw new ArgumentException("Pixel buffer is too small", nameof(pixels));

			var mesh = model.Mesh;
			var (viewProjection, eye, light, near) = camera.ViewFor(model, width / (Single)height);
			var lit = lights && mode != ModelViewMode.Wireframe ? PreviewLighting.Nearest(LightsOf(model), eye) : Array.Empty<PreviewLight>();
			var gain = PreviewLighting.Gain * lightBrightness;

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

				// Opaque first, then glass and see-through materials blended over it, then holograms
				// added over everything (as the GPU view does)
				for (var pass = 0; pass < 3; pass++)
				foreach (var submesh in mesh.Submeshes)
				{
					var material = model.MaterialFor(submesh);
					if (material?.Hidden == true) continue;

					var textured = mode == ModelViewMode.Textured;
					var hologram = textured && material?.IsHologram == true;
					var see = material is { IsGlass: true } or { IsTranslucent: true } || (!textured && material?.IsHologram == true);
					var kind = hologram ? 2 : see && mode != ModelViewMode.Wireframe ? 1 : 0;
					if (kind != pass) continue;

					// How much of it shows over what is behind (of 256)
					var opacity = material switch
					{
						{ IsGlass: true } => GlassOpacity,
						{ IsHologram: true } => hologram ? (UInt32)Math.Clamp((Math.Max(material.Opacity, 0.05f) + material.Glow) * 256, 1, 256) : 38u,
						{ IsTranslucent: true } => (UInt32)Math.Clamp(material.Opacity * 256, 1, 256),
						_ => 256u,
					};

					// Solid: one grey for everything
					if (mode == ModelViewMode.Solid) material = SolidMaterial;

					var end = Math.Min(mesh.Indices.Length, submesh.FirstIndex + submesh.IndexCount) - 2;

					for (var i = submesh.FirstIndex; i < end; i += 3)
					{
						var a = mesh.Indices[i];
						var b = mesh.Indices[i + 1];
						var c = mesh.Indices[i + 2];

						if ((UInt32)a >= (UInt32)count || (UInt32)b >= (UInt32)count || (UInt32)c >= (UInt32)count) continue;

						if (mode == ModelViewMode.Wireframe)
						{
							DrawLine(screen[a], screen[b], width, top, bottom, pixels);
							DrawLine(screen[b], screen[c], width, top, bottom, pixels);
							DrawLine(screen[c], screen[a], width, top, bottom, pixels);
						}
						else
						{
							DrawTriangle(mesh, material, screen, a, b, c, light, width, top, bottom, pixels, depth, kind == 0 ? 256u : opacity, hologram, lit, eye, gain);
						}
					}
				}
			});
		}

		private static readonly ModelMaterial SolidMaterial = new() { Name = "solid", Color = new Vector3(0.78f) };

		private const UInt32 WireColor = 0xFFD8D0C8;

		/// <summary>
		/// A line between two projected points, the rows within [top, bottom) only (each band draws its share)
		/// </summary>
		private static void DrawLine(Vector4 from, Vector4 to, Int32 width, Int32 top, Int32 bottom, UInt32[] pixels)
		{
			if (Single.IsNaN(from.X) || Single.IsNaN(to.X)) return;
			if ((from.Y < top && to.Y < top) || (from.Y >= bottom && to.Y >= bottom)) return;
			if ((from.X < 0 && to.X < 0) || (from.X >= width && to.X >= width)) return;

			var dx = to.X - from.X;
			var dy = to.Y - from.Y;
			var steps = (Int32)MathF.Ceiling(Math.Max(MathF.Abs(dx), MathF.Abs(dy)));
			if (steps > 8192) return;

			for (var i = 0; i <= steps; i++)
			{
				var t = steps == 0 ? 0 : i / (Single)steps;
				var x = (Int32)(from.X + dx * t);
				var y = (Int32)(from.Y + dy * t);
				if (y >= top && y < bottom && (UInt32)x < (UInt32)width) pixels[y * width + x] = WireColor;
			}
		}

		/// <summary>
		/// Glass is drawn at this opacity over what is behind it, without hiding what is drawn later
		/// </summary>
		private const UInt32 GlassOpacity = 77; // of 256

		/// <summary>
		/// <paramref name="over"/> laid on <paramref name="under"/> at <paramref name="opacity"/> (of
		/// 256), or added to it (a hologram's light)
		/// </summary>
		private static UInt32 Blend(UInt32 under, UInt32 over, UInt32 opacity = GlassOpacity, Boolean additive = false)
		{
			if (additive)
			{
				var ar = Math.Min(255u, (under & 0xFF) + (((over & 0xFF) * opacity) >> 8));
				var ag = Math.Min(255u, ((under >> 8) & 0xFF) + ((((over >> 8) & 0xFF) * opacity) >> 8));
				var ab = Math.Min(255u, ((under >> 16) & 0xFF) + ((((over >> 16) & 0xFF) * opacity) >> 8));
				return 0xFF000000u | ab << 16 | ag << 8 | ar;
			}

			var keep = 256 - opacity;
			var r = ((under & 0xFF) * keep + (over & 0xFF) * opacity) >> 8;
			var g = (((under >> 8) & 0xFF) * keep + ((over >> 8) & 0xFF) * opacity) >> 8;
			var b = (((under >> 16) & 0xFF) * keep + ((over >> 16) & 0xFF) * opacity) >> 8;
			return 0xFF000000u | b << 16 | g << 8 | r;
		}

		private static void DrawTriangle(IvoModel mesh, ModelMaterial? material, Vector4[] screen, Int32 a, Int32 b, Int32 c, Vector3 light, Int32 width, Int32 top, Int32 bottom, UInt32[] pixels, Single[] depth, UInt32 opacity, Boolean hologram, PreviewLight[] lights, Vector3 eye, Single gain)
		{
			// Blended (glass, see-through, holograms): over what is drawn, without hiding what comes later
			var glass = opacity < 256 || hologram;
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

			// Interior lights: worked out at each corner (the face's normal turned to the viewer) and
			// blended across the face
			Vector3 lightA = default, lightB = default, lightC = default;
			var corners = lights.Length > 0 && !hologram;
			if (hologram) shade = 1;
			if (corners)
			{
				var facing = length > 0 ? normal / length : Vector3.UnitZ;
				if (Vector3.Dot(facing, eye - p0) < 0) facing = -facing;

				var baseLight = new Vector3(PreviewLighting.LitAmbient + PreviewLighting.LitDiffuse * MathF.Abs(Vector3.Dot(facing, light)));
				lightA = baseLight + PreviewLighting.At(lights, mesh.Positions[a], facing, gain);
				lightB = baseLight + PreviewLighting.At(lights, mesh.Positions[b], facing, gain);
				lightC = baseLight + PreviewLighting.At(lights, mesh.Positions[c], facing, gain);
				shade = 1;
			}

			var texture = material?.Texture;
			var color = (material?.Color ?? new Vector3(0.75f)) * shade * 255;
			var flat = 0xFF000000u | (UInt32)Math.Clamp(color.Z, 0, 255) << 16 | (UInt32)Math.Clamp(color.Y, 0, 255) << 8 | (UInt32)Math.Clamp(color.X, 0, 255);

			// Perspective-correct UVs: interpolate u/w, v/w and 1/w
			var tiling = material?.UvTiling ?? 1;
			var uv0 = mesh.Uvs[a] * (s0.W * tiling);
			var uv1 = mesh.Uvs[b] * (s1.W * tiling);
			var uv2 = mesh.Uvs[c] * (s2.W * tiling);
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

					if (corners)
					{
						var lightHere = w0 * lightA + w1 * lightB + w2 * lightC;
						Vector3 surface;
						if (texture == null)
						{
							surface = material?.Color ?? new Vector3(0.75f);
						}
						else
						{
							var iw = w0 * s0.W + w1 * s1.W + w2 * s2.W;
							var tu = (w0 * uv0.X + w1 * uv1.X + w2 * uv2.X) / iw;
							var tv = (w0 * uv0.Y + w1 * uv1.Y + w2 * uv2.Y) / iw;
							tu -= MathF.Floor(tu);
							tv -= MathF.Floor(tv);
							var sample = texture[Math.Min(textureHeight - 1, (Int32)(tv * textureHeight)) * textureWidth + Math.Min(textureWidth - 1, (Int32)(tu * textureWidth))];
							if ((sample >> 24) < cutoff) continue;
							surface = new Vector3(sample & 0xFF, (sample >> 8) & 0xFF, (sample >> 16) & 0xFF) / 255 * (material?.Color ?? Vector3.One);
						}

						var shaded = surface * lightHere * 255;
						var pixel = 0xFF000000u | (UInt32)Math.Clamp(shaded.Z, 0, 255) << 16 | (UInt32)Math.Clamp(shaded.Y, 0, 255) << 8 | (UInt32)Math.Clamp(shaded.X, 0, 255);
						if (glass) { pixels[index] = Blend(pixels[index], pixel, opacity, hologram); continue; }
						depth[index] = z;
						pixels[index] = pixel;
						continue;
					}

					if (texture == null)
					{
						if (glass) { pixels[index] = Blend(pixels[index], flat, opacity, hologram); continue; }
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
					if (!glass) depth[index] = z;

					var r = ((texel & 0xFF) * tintR) >> 8;
					var g = (((texel >> 8) & 0xFF) * tintG) >> 8;
					var bl = (((texel >> 16) & 0xFF) * tintB) >> 8;
					var colour = 0xFF000000u | Math.Min(255u, bl) << 16 | Math.Min(255u, g) << 8 | Math.Min(255u, r);
					pixels[index] = glass ? Blend(pixels[index], colour, opacity, hologram) : colour;
				}
			}
		}
	}
}
