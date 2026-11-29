using System;
using System.Buffers.Binary;
using System.IO;

namespace unp4k.archive.Content
{
	/// <summary>
	/// Headerless square grids used for planets: .r16 (16-bit big-endian, elevation/displacement), .r8 (8-bit
	/// masks), .raw (8-bit when square). Shown as greyscale, 16-bit stretched from its lowest to its
	/// highest value so the shape is visible.
	/// </summary>
	public static class RasterImage
	{
		public static Boolean IsRaster(String name)
		{
			var extension = Path.GetExtension(name).ToLowerInvariant();
			return extension is ".r16" or ".r8" or ".raw";
		}

		/// <summary>
		/// The grid's side and bytes per value, if it is square; null otherwise
		/// </summary>
		public static (Int32 Side, Int32 Bytes)? Shape(String name, Int64 length)
		{
			var extension = Path.GetExtension(name).ToLowerInvariant();
			foreach (var bytes in extension switch { ".r16" => new[] { 2 }, ".r8" => new[] { 1 }, _ => new[] { 1, 2, 4 } })
			{
				if (length % bytes != 0) continue;
				var side = (Int32)Math.Round(Math.Sqrt(length / bytes));
				if ((Int64)side * side * bytes == length && side > 0) return (side, bytes);
			}

			return null;
		}

		public static DdsImage Decode(String name, ReadOnlySpan<Byte> data, Int32 maxSide = 4096)
		{
			if (Shape(name, data.Length) is not { } shape) throw new InvalidDataException($"Not a square grid ({data.Length:N0} bytes)");

			var (side, bytes) = shape;
			var step = Math.Max(1, (side + maxSide - 1) / maxSide);
			var outSide = side / step;

			// Range first, to stretch the values over black..white
			Double min = Double.MaxValue, max = Double.MinValue;
			for (var i = 0; i < side * side; i += step) { var v = Value(data, i, bytes); if (v < min) min = v; if (v > max) max = v; }
			var range = max > min ? max - min : 1;

			var rgba = new Byte[outSide * outSide * 4];
			for (var y = 0; y < outSide; y++)
			{
				for (var x = 0; x < outSide; x++)
				{
					var v = (Byte)Math.Clamp((Value(data, y * step * side + x * step, bytes) - min) / range * 255, 0, 255);
					var o = (y * outSide + x) * 4;
					rgba[o] = rgba[o + 1] = rgba[o + 2] = v;
					rgba[o + 3] = 255;
				}
			}

			var kind = bytes switch { 2 => "16-bit", 4 => "32-bit float", _ => "8-bit" };
			var what = Path.GetFileNameWithoutExtension(name).ToLowerInvariant() switch
			{
				var n when n.EndsWith("_displ") || n.EndsWith("_elev") || n.EndsWith("_height") => "height map",
				var n when n.Contains("mask") => "mask",
				_ => "grid",
			};

			var scale = step > 1 ? $", shown at {outSide}×{outSide}" : String.Empty;
			return new DdsImage(outSide, outSide, rgba, $"{kind} {what}, {side}×{side}{scale}; values {min:N0} to {max:N0}, stretched to black..white");
		}

		private static Double Value(ReadOnlySpan<Byte> data, Int32 index, Int32 bytes) => bytes switch
		{
			// Big-endian: read that way, neighbouring heights differ ~20× less than little-endian
			2 => BinaryPrimitives.ReadUInt16BigEndian(data.Slice(index * 2)),
			4 => BinaryPrimitives.ReadSingleLittleEndian(data.Slice(index * 4)),
			_ => data[index],
		};
	}

	/// <summary>
	/// The sky's star catalogue (Libs/Sky/stars.dat): "STAR", two 16-bit versions, a count, then 12
	/// bytes per star: right ascension (hours, float), declination (degrees, float), colour RGBA (the
	/// alpha reads as brightness)
	/// </summary>
	public static class StarCatalogue
	{
		public readonly record struct Star(Single RightAscension, Single Declination, Byte R, Byte G, Byte B, Byte A);

		public static Boolean IsCatalogue(ReadOnlySpan<Byte> head) => head.StartsWith("STAR"u8);

		public static Star[] Read(ReadOnlySpan<Byte> data)
		{
			if (!IsCatalogue(data) || data.Length < 12) throw new InvalidDataException("Not a star catalogue");

			var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8));
			if (count < 0 || 12 + (Int64)count * 12 > data.Length) throw new InvalidDataException("The star count does not fit the file");

			var stars = new Star[count];
			for (var i = 0; i < count; i++)
			{
				var s = data.Slice(12 + i * 12);
				stars[i] = new Star(BinaryPrimitives.ReadSingleLittleEndian(s), BinaryPrimitives.ReadSingleLittleEndian(s.Slice(4)), s[8], s[9], s[10], s[11]);
			}

			return stars;
		}

		/// <summary>
		/// The whole sky as an equirectangular map (right ascension across, 24h at the left as on
		/// sky charts; declination +90° at the top), each star a dot in its colour, brighter ones bigger
		/// </summary>
		public static DdsImage SkyMap(Star[] stars, Int32 width = 2048)
		{
			var height = width / 2;
			var rgba = new Byte[width * height * 4];
			for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255; // black, opaque

			// Brightness: most stars are faint (low alpha), so a square-root curve lifts them into view
			Int32 brightest = 0;
			foreach (var star in stars)
			{
				if (!Single.IsFinite(star.RightAscension) || !Single.IsFinite(star.Declination)) continue;

				var x = (Int32)((24 - star.RightAscension) / 24 * width) % width;
				var y = (Int32)((90 - star.Declination) / 180 * height);
				if (y < 0 || y >= height) continue;
				if (star.A > 200) brightest++;

				var radius = star.A > 200 ? 2 : star.A > 120 ? 1 : 0;
				for (var dy = -radius; dy <= radius; dy++)
				{
					for (var dx = -radius; dx <= radius; dx++)
					{
						if (dx * dx + dy * dy > radius * radius + 1) continue;
						var px = ((x + dx) % width + width) % width;
						var py = y + dy;
						if (py < 0 || py >= height) continue;

						var o = (py * width + px) * 4;
						var a = MathF.Min(1, MathF.Sqrt(star.A / 255f) * 1.4f) * (dx * dx + dy * dy > 1 ? 0.5f : 1f);
						rgba[o] = (Byte)Math.Max(rgba[o], star.R * a);
						rgba[o + 1] = (Byte)Math.Max(rgba[o + 1], star.G * a);
						rgba[o + 2] = (Byte)Math.Max(rgba[o + 2], star.B * a);
					}
				}
			}

			return new DdsImage(width, height, rgba, $"{stars.Length:N0} star{(stars.Length == 1 ? "" : "s")} ({brightest:N0} bright); right ascension across (24h at the left), declination +90° at the top");
		}
	}
}
