using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.IO.Hashing;

namespace unp4k.archive.Models
{
	/// <summary>
	/// Minimal PNG encoder for exported textures: 8-bit RGBA, each row with the Up or None filter
	/// (whichever leaves smaller numbers), zlib-compressed
	/// </summary>
	public static class PngWriter
	{
		/// <param name="rgba">Pixels, top row first, 4 bytes each (R, G, B, A)</param>
		public static Byte[] Encode(ReadOnlySpan<Byte> rgba, Int32 width, Int32 height, Boolean opaque = false)
		{
			if (rgba.Length < width * height * 4) throw new ArgumentException("Too few pixels", nameof(rgba));

			var channels = opaque ? 3 : 4;
			var stride = width * channels;
			using var output = new MemoryStream();
			output.Write(stackalloc Byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

			Span<Byte> header = stackalloc Byte[13];
			BinaryPrimitives.WriteInt32BigEndian(header, width);
			BinaryPrimitives.WriteInt32BigEndian(header.Slice(4), height);
			header[8] = 8;                     // bits per channel
			header[9] = (Byte)(opaque ? 2 : 6); // RGB or RGBA
			WriteChunk(output, "IHDR"u8, header);

			using (var compressed = new MemoryStream())
			{
				using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
				{
					var row = new Byte[stride];
					var previous = new Byte[stride];
					var filtered = new Byte[stride + 1];

					for (var y = 0; y < height; y++)
					{
						var source = rgba.Slice(y * width * 4, width * 4);
						for (Int32 x = 0, o = 0; x < width; x++, o += channels) source.Slice(x * 4, channels).CopyTo(row.AsSpan(o));

						// Up (2) when it helps: texture rows are often alike
						Int64 none = 0, up = 0;
						for (var i = 0; i < stride; i++) { none += row[i]; up += (Byte)(row[i] - previous[i]); }

						var useUp = y > 0 && up < none;
						filtered[0] = (Byte)(useUp ? 2 : 0);
						for (var i = 0; i < stride; i++) filtered[i + 1] = useUp ? (Byte)(row[i] - previous[i]) : row[i];

						zlib.Write(filtered);
						(row, previous) = (previous, row);
					}
				}

				WriteChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (Int32)compressed.Length));
			}

			WriteChunk(output, "IEND"u8, ReadOnlySpan<Byte>.Empty);
			return output.ToArray();
		}

		private static void WriteChunk(Stream output, ReadOnlySpan<Byte> type, ReadOnlySpan<Byte> data)
		{
			Span<Byte> number = stackalloc Byte[4];
			BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
			output.Write(number);
			output.Write(type);
			output.Write(data);

			var crc = new Crc32();
			crc.Append(type);
			crc.Append(data);
			BinaryPrimitives.WriteUInt32BigEndian(number, crc.GetCurrentHashAsUInt32());
			output.Write(number);
		}
	}
}
