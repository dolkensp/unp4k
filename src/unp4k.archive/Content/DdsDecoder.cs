using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using unp4k.archive.Vfs;

namespace unp4k.archive.Content
{
	public sealed record DdsImage(Int32 Width, Int32 Height, Byte[] Rgba, String Description);

	/// <summary>
	/// Decodes one mip level of a DDS texture for preview, including Star Citizen's split textures:
	/// name.dds holds the header and smallest mips, and name.dds.N files hold one larger mip each.
	/// Split parts are matched to mip levels by their size. The gloss/alpha companion name.dds.a
	/// (with parts name.dds.Na) is stored without the "DDS " magic.
	/// </summary>
	public static class DdsDecoder
	{
		private const Int32 HeaderSize = 128;
		private const Int32 Dx10HeaderSize = 20;

		/// <param name="SignedBlocks">BC4/BC5 SNORM: endpoints are signed and are converted before decoding</param>
		/// <param name="FloatChannels">For uncompressed float formats, the number of channels (else 0)</param>
		/// <param name="FloatBytes">Bytes per float channel (2 = half, 4 = single)</param>
		/// <param name="Masks">For other uncompressed formats, the red, green, blue and alpha bit masks</param>
		/// <param name="Grey">Show the first channel as grey (luminance, or a single red or alpha channel)</param>
		public sealed record DdsHeader(Int32 Width, Int32 Height, Int32 MipCount, Int32 Faces, String FormatName, CompressionFormat Format, Int32 BlockBytes, Int32 PixelBytes, Int32 DataOffset, Boolean SignedBlocks = false, Int32 FloatChannels = 0, Int32 FloatBytes = 0, UInt32[]? Masks = null, Boolean Grey = false)
		{
			public Boolean IsBlockCompressed => this.BlockBytes > 0;
			public Boolean IsHdr => this.Format == CompressionFormat.Bc6U || this.Format == CompressionFormat.Bc6S;
			public Boolean IsFloat => this.FloatChannels > 0;
			public Boolean IsMasked => this.Masks != null;
			public Boolean IsSupported => this.Format != CompressionFormat.Unknown || this.IsFloat || this.IsMasked;

			public Int32 LevelWidth(Int32 level) => Math.Max(1, this.Width >> level);
			public Int32 LevelHeight(Int32 level) => Math.Max(1, this.Height >> level);

			public Int64 LevelSize(Int32 level)
			{
				Int64 width = this.LevelWidth(level), height = this.LevelHeight(level);

				return this.IsBlockCompressed
					? Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * this.BlockBytes
					: width * height * this.PixelBytes;
			}
		}

		/// <summary>
		/// Whether the bytes start a DDS file, with or without the "DDS " magic
		/// </summary>
		public static Boolean IsDds(ReadOnlySpan<Byte> head) => head.StartsWith("DDS "u8) || (head.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(head) == 124);

		/// <summary>
		/// The file with the "DDS " magic in front, adding it if missing (.dds.a files omit it)
		/// </summary>
		private static Byte[] WithMagic(Byte[] data) => data.AsSpan().StartsWith("DDS "u8) ? data : "DDS "u8.ToArray().Concat(data).ToArray();

		public static DdsHeader ReadHeader(ReadOnlySpan<Byte> data)
		{
			if (data.Length < HeaderSize || !data.StartsWith("DDS "u8)) throw new InvalidDataException("Not a DDS file");

			var height = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12));
			var width = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(16));
			var mipCount = Math.Max(1, BinaryPrimitives.ReadInt32LittleEndian(data.Slice(28)));
			var pixelFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(80));
			var fourCcValue = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(84));
			var fourCc = Encoding.ASCII.GetString(data.Slice(84, 4)).TrimEnd('\0');
			var bitCount = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(88));
			var redMask = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(92));
			var caps2 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(112));
			var faces = (caps2 & 0x200) != 0 ? 6 : 1;

			DdsHeader Make(String name, CompressionFormat format, Int32 blockBytes = 0, Int32 pixelBytes = 0, Int32 offset = HeaderSize, Boolean signed = false, Int32 floatChannels = 0, Int32 floatBytes = 0) =>
				new(width, height, mipCount, faces, name, format, blockBytes, pixelBytes, offset, signed, floatChannels, floatBytes);

			DdsHeader Masked(String name, Int32 pixelBytes, UInt32 r, UInt32 g, UInt32 b, UInt32 a, Boolean grey, Int32 offset = HeaderSize) =>
				new(width, height, mipCount, faces, name, CompressionFormat.Unknown, 0, pixelBytes, offset, Masks: new[] { r, g, b, a }, Grey: grey);

			if ((pixelFlags & 0x4) != 0 && fourCc == "DX10")
			{
				if (data.Length < HeaderSize + Dx10HeaderSize) throw new InvalidDataException("Truncated DX10 header");

				var dxgi = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(HeaderSize));
				var arraySize = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(HeaderSize + 12));
				var miscFlag = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(HeaderSize + 8));
				if ((miscFlag & 0x4) != 0) faces = 6 * Math.Max(1, arraySize);

				const Int32 offset = HeaderSize + Dx10HeaderSize;

				return dxgi switch
				{
					28 or 29 => Make("R8G8B8A8", CompressionFormat.Rgba, pixelBytes: 4, offset: offset),
					87 or 91 => Make("B8G8R8A8", CompressionFormat.Bgra, pixelBytes: 4, offset: offset),
					71 or 72 => Make("BC1", CompressionFormat.Bc1WithAlpha, 8, offset: offset),
					74 or 75 => Make("BC2", CompressionFormat.Bc2, 16, offset: offset),
					77 or 78 => Make("BC3", CompressionFormat.Bc3, 16, offset: offset),
					80 => Make("BC4", CompressionFormat.Bc4, 8, offset: offset),
					81 => Make("BC4 signed", CompressionFormat.Bc4, 8, offset: offset, signed: true),
					83 => Make("BC5", CompressionFormat.Bc5, 16, offset: offset),
					84 => Make("BC5 signed", CompressionFormat.Bc5, 16, offset: offset, signed: true),
					95 => Make("BC6H UF16", CompressionFormat.Bc6U, 16, offset: offset),
					96 => Make("BC6H SF16", CompressionFormat.Bc6S, 16, offset: offset),
					98 or 99 => Make("BC7", CompressionFormat.Bc7, 16, offset: offset),
					10 => Make("R16G16B16A16 float", CompressionFormat.Unknown, pixelBytes: 8, offset: offset, floatChannels: 4, floatBytes: 2),
					34 => Make("R16G16 float", CompressionFormat.Unknown, pixelBytes: 4, offset: offset, floatChannels: 2, floatBytes: 2),
					54 => Make("R16 float", CompressionFormat.Unknown, pixelBytes: 2, offset: offset, floatChannels: 1, floatBytes: 2),
					2 => Make("R32G32B32A32 float", CompressionFormat.Unknown, pixelBytes: 16, offset: offset, floatChannels: 4, floatBytes: 4),
					16 => Make("R32G32 float", CompressionFormat.Unknown, pixelBytes: 8, offset: offset, floatChannels: 2, floatBytes: 4),
					41 => Make("R32 float", CompressionFormat.Unknown, pixelBytes: 4, offset: offset, floatChannels: 1, floatBytes: 4),
					61 or 63 => Masked("R8", 1, 0xFF, 0, 0, 0, grey: true, offset: offset),
					65 => Masked("A8", 1, 0, 0, 0, 0xFF, grey: true, offset: offset),
					49 or 51 => Masked("R8G8", 2, 0xFF, 0xFF00, 0, 0, grey: false, offset: offset),
					88 or 93 => Masked("B8G8R8X8", 4, 0xFF0000, 0xFF00, 0xFF, 0, grey: false, offset: offset),
					_ => Make($"DXGI format {dxgi}", CompressionFormat.Unknown, offset: offset),
				};
			}

			if ((pixelFlags & 0x4) != 0)
			{
				// Legacy formats: a FourCC, or a numeric D3DFORMAT for float formats
				return fourCcValue switch
				{
					111 => Make("R16 float", CompressionFormat.Unknown, pixelBytes: 2, floatChannels: 1, floatBytes: 2),
					112 => Make("G16R16 float", CompressionFormat.Unknown, pixelBytes: 4, floatChannels: 2, floatBytes: 2),
					113 => Make("A16B16G16R16 float", CompressionFormat.Unknown, pixelBytes: 8, floatChannels: 4, floatBytes: 2),
					114 => Make("R32 float", CompressionFormat.Unknown, pixelBytes: 4, floatChannels: 1, floatBytes: 4),
					115 => Make("G32R32 float", CompressionFormat.Unknown, pixelBytes: 8, floatChannels: 2, floatBytes: 4),
					116 => Make("A32B32G32R32 float", CompressionFormat.Unknown, pixelBytes: 16, floatChannels: 4, floatBytes: 4),
					_ => fourCc switch
					{
						"DXT1" => Make("BC1", CompressionFormat.Bc1WithAlpha, 8),
						"DXT2" or "DXT3" => Make("BC2", CompressionFormat.Bc2, 16),
						"DXT4" or "DXT5" => Make("BC3", CompressionFormat.Bc3, 16),
						"ATI1" or "BC4U" => Make("BC4", CompressionFormat.Bc4, 8),
						"BC4S" => Make("BC4 signed", CompressionFormat.Bc4, 8, signed: true),
						"ATI2" or "BC5U" => Make("BC5", CompressionFormat.Bc5, 16),
						"BC5S" => Make("BC5 signed", CompressionFormat.Bc5, 16, signed: true),
						_ => Make(fourCcValue < 256 ? $"D3D format {fourCcValue}" : $"FourCC {fourCc}", CompressionFormat.Unknown),
					},
				};
			}

			// Other uncompressed formats are described by bit masks
			var masks = new[] { redMask, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(96)), BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(100)), BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(104)) };
			var luminance = (pixelFlags & 0x20000) != 0;
			var alphaOnly = (pixelFlags & 0x2) != 0 && (pixelFlags & 0x40) == 0 && !luminance;
			if ((pixelFlags & 0x1) == 0 && !alphaOnly) masks[3] = 0;

			if (bitCount is 8 or 16 or 24 or 32 && masks.Any(m => m != 0))
			{
				var kind = luminance ? "luminance" : alphaOnly ? "alpha" : "RGB";
				return Masked($"{bitCount}-bit {kind}", bitCount / 8, masks[0], masks[1], masks[2], masks[3], grey: luminance || alphaOnly);
			}

			return Make($"{bitCount}-bit uncompressed", CompressionFormat.Unknown);
		}

		/// <summary>
		/// Decodes the largest mip level no bigger than <paramref name="maxDimension"/> on either side.
		/// <paramref name="file"/> is the base .dds (or .dds.a); split parts are found next to it.
		/// </summary>
		public static DdsImage Decode(VfsFile file, Int32 maxDimension = 2048)
		{
			var baseBytes = WithMagic(file.ReadAllBytes());
			var header = ReadHeader(baseBytes);

			if (!header.IsSupported) throw new NotSupportedException($"Unsupported texture format: {header.FormatName}");

			var parts = FindSplitParts(file);
			var levels = LocateLevels(header, baseBytes.Length, parts.Select(p => p.Size).ToArray());

			// The largest level we have data for that fits; if none fit, the smallest we have
			var available = Enumerable.Range(0, header.MipCount).Where(l => levels[l] != null).ToList();
			var fitting = available.Where(l => Math.Max(header.LevelWidth(l), header.LevelHeight(l)) <= maxDimension).ToList();
			var level = fitting.Count > 0 ? fitting.Min() : available.DefaultIfEmpty(-1).Max();

			if (level < 0) throw new InvalidDataException("No mip level data found");

			var location = levels[level]!.Value;
			var size = (Int32)header.LevelSize(level);
			var data = location.Part < 0
				? baseBytes.AsSpan((Int32)location.Offset, size).ToArray()
				: parts[location.Part].ReadAllBytes(size);

			var width = header.LevelWidth(level);
			var height = header.LevelHeight(level);
			var rgba = DecodeLevel(header, data, width, height);

			var split = parts.Count > 0 ? $", split into {parts.Count + 1} files" : String.Empty;
			var faces = header.Faces > 1 ? $", {header.Faces} faces (showing first)" : String.Empty;
			var normalised = header.IsFloat ? ", channels scaled to their range" : String.Empty;

			return new DdsImage(width, height, rgba, $"{header.FormatName}, {header.Width}×{header.Height}, {header.MipCount} mips{split}{faces}; showing mip {level} ({width}×{height}){normalised}");
		}

		/// <summary>
		/// Where each mip level's data is: in the base file at an offset, or a whole split part
		/// </summary>
		internal static (Int32 Part, Int64 Offset)?[] LocateLevels(DdsHeader header, Int64 baseLength, IReadOnlyList<Int64> partSizes)
		{
			var levels = new (Int32 Part, Int64 Offset)?[header.MipCount];

			// Match each split part to the (largest) level with exactly its size
			var used = new HashSet<Int32>();

			for (var part = 0; part < partSizes.Count; part++)
			{
				for (var level = 0; level < header.MipCount; level++)
				{
					if (!used.Contains(level) && header.LevelSize(level) * header.Faces == partSizes[part])
					{
						levels[level] = (part, 0);
						used.Add(level);
						break;
					}
				}
			}

			// The base file holds the remaining levels in order, largest first
			var offset = (Int64)header.DataOffset;

			for (var level = 0; level < header.MipCount; level++)
			{
				if (used.Contains(level)) continue;

				var size = header.LevelSize(level);
				if (offset + size > baseLength) break;

				levels[level] = (-1, offset);
				offset += size;
			}

			return levels;
		}

		private static List<VfsFile> FindSplitParts(VfsFile file)
		{
			var parts = new List<VfsFile>();
			if (file.Parent == null) return parts;

			// name.dds -> name.dds.1, name.dds.2 ...; name.dds.a -> name.dds.1a, name.dds.2a ...
			var name = file.Name;
			var alpha = name.EndsWith(".a", StringComparison.OrdinalIgnoreCase);
			var stem = alpha ? name.Substring(0, name.Length - 2) : name;

			for (var i = 1; i < 32; i++)
			{
				var part = file.Parent.FindFile($"{stem}.{i}{(alpha ? "a" : String.Empty)}");
				if (part == null) break;
				parts.Add(part);
			}

			return parts;
		}

		private static Byte[] DecodeLevel(DdsHeader header, Byte[] data, Int32 width, Int32 height)
		{
			if (header.IsFloat) return DecodeFloat(header, data, width, height);
			if (header.IsMasked) return DecodeMasked(header, data, width, height);

			if (header.SignedBlocks) MakeUnsigned(data, header.BlockBytes);

			var decoder = new BcDecoder();
			decoder.Options.IsParallel = true;

			var rgba = new Byte[width * height * 4];

			if (header.IsHdr)
			{
				var pixels = decoder.DecodeRawHdr(data, width, height, header.Format);

				for (var i = 0; i < pixels.Length; i++)
				{
					// Simple Reinhard tone map for display
					rgba[i * 4 + 0] = ToneMap(pixels[i].r);
					rgba[i * 4 + 1] = ToneMap(pixels[i].g);
					rgba[i * 4 + 2] = ToneMap(pixels[i].b);
					rgba[i * 4 + 3] = 255;
				}

				return rgba;
			}

			var colours = decoder.DecodeRaw(data, width, height, header.Format);

			for (var i = 0; i < colours.Length; i++)
			{
				var c = colours[i];
				Byte r = c.r, g = c.g, b = c.b, a = c.a;

				switch (header.Format)
				{
					case CompressionFormat.Bc4:
						// Single channel: show as greyscale
						g = b = r;
						a = 255;
						break;

					case CompressionFormat.Bc5:
						// Two-channel normal map: rebuild Z so it looks like a normal map
						var x = r / 127.5 - 1;
						var y = g / 127.5 - 1;
						b = (Byte)Math.Clamp((Math.Sqrt(Math.Max(0, 1 - x * x - y * y)) + 1) * 127.5, 0, 255);
						a = 255;
						break;
				}

				rgba[i * 4 + 0] = r;
				rgba[i * 4 + 1] = g;
				rgba[i * 4 + 2] = b;
				rgba[i * 4 + 3] = a;
			}

			return rgba;
		}

		/// <summary>
		/// Converts signed BC4/BC5 blocks to unsigned in place. Each 8-byte channel block starts with
		/// two signed endpoints; flipping their sign bit maps -128..127 onto 0..255 in the same order,
		/// so the block mode and the interpolation are unchanged. Indices stay as they are.
		/// </summary>
		internal static void MakeUnsigned(Byte[] data, Int32 blockBytes)
		{
			for (var block = 0; block + blockBytes <= data.Length; block += blockBytes)
			{
				for (var channel = block; channel < block + blockBytes; channel += 8)
				{
					data[channel] ^= 0x80;
					data[channel + 1] ^= 0x80;
				}
			}
		}

		/// <summary>
		/// Float textures hold arbitrary values (vectors, heights), so each channel is scaled from its
		/// own minimum to maximum for display. One channel shows as greyscale.
		/// </summary>
		private static Byte[] DecodeFloat(DdsHeader header, Byte[] data, Int32 width, Int32 height)
		{
			var channels = header.FloatChannels;
			var pixels = width * height;
			var values = new Single[pixels * channels];

			for (var i = 0; i < values.Length; i++)
			{
				var at = i * header.FloatBytes;
				if (at + header.FloatBytes > data.Length) break;

				var value = header.FloatBytes == 2
					? (Single)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)))
					: BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at));

				values[i] = Single.IsFinite(value) ? value : 0;
			}

			var min = new Single[channels];
			var max = new Single[channels];
			Array.Fill(min, Single.MaxValue);
			Array.Fill(max, Single.MinValue);

			for (var i = 0; i < values.Length; i++)
			{
				var c = i % channels;
				if (values[i] < min[c]) min[c] = values[i];
				if (values[i] > max[c]) max[c] = values[i];
			}

			Byte Scale(Int32 pixel, Int32 channel)
			{
				if (channel >= channels) return 0;
				var range = max[channel] - min[channel];
				return range <= 0 ? (Byte)128 : (Byte)Math.Clamp((values[pixel * channels + channel] - min[channel]) / range * 255, 0, 255);
			}

			var rgba = new Byte[pixels * 4];

			for (var p = 0; p < pixels; p++)
			{
				var r = Scale(p, 0);
				rgba[p * 4 + 0] = r;
				rgba[p * 4 + 1] = channels == 1 ? r : Scale(p, 1);
				rgba[p * 4 + 2] = channels == 1 ? r : Scale(p, 2);
				rgba[p * 4 + 3] = 255;
			}

			return rgba;
		}

		/// <summary>
		/// Uncompressed pixels described by channel bit masks (any of 8/16/24/32 bits per pixel)
		/// </summary>
		private static Byte[] DecodeMasked(DdsHeader header, Byte[] data, Int32 width, Int32 height)
		{
			var masks = header.Masks!;
			var shifts = masks.Select(m => m == 0 ? 0 : System.Numerics.BitOperations.TrailingZeroCount(m)).ToArray();
			var maxima = masks.Select((m, i) => m == 0 ? 0u : m >> shifts[i]).ToArray();
			var bytes = header.PixelBytes;
			var pixels = width * height;
			var rgba = new Byte[pixels * 4];

			Byte Channel(UInt32 value, Int32 c) => masks[c] == 0 ? (Byte)0 : (Byte)(((value & masks[c]) >> shifts[c]) * 255 / maxima[c]);

			for (var p = 0; p < pixels; p++)
			{
				var at = p * bytes;
				if (at + bytes > data.Length) break;

				UInt32 value = 0;
				for (var b = 0; b < bytes; b++) value |= (UInt32)data[at + b] << (8 * b);

				if (header.Grey)
				{
					// Luminance or a single channel: whichever mask is set
					var c = Array.FindIndex(masks, m => m != 0);
					var grey = Channel(value, c);
					rgba[p * 4 + 0] = rgba[p * 4 + 1] = rgba[p * 4 + 2] = grey;
					rgba[p * 4 + 3] = c != 3 && masks[3] != 0 ? Channel(value, 3) : (Byte)255;
				}
				else
				{
					rgba[p * 4 + 0] = Channel(value, 0);
					rgba[p * 4 + 1] = Channel(value, 1);
					rgba[p * 4 + 2] = Channel(value, 2);
					rgba[p * 4 + 3] = masks[3] != 0 ? Channel(value, 3) : (Byte)255;
				}
			}

			return rgba;
		}

		private static Byte ToneMap(Single value)
		{
			var v = Math.Max(0, value);
			return (Byte)Math.Clamp(Math.Pow(v / (1 + v), 1 / 2.2) * 255, 0, 255);
		}
	}
}
