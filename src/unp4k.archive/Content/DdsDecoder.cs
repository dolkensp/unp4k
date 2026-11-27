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
	/// Split parts are matched to mip levels by their size.
	/// </summary>
	public static class DdsDecoder
	{
		private const Int32 HeaderSize = 128;
		private const Int32 Dx10HeaderSize = 20;

		public sealed record DdsHeader(Int32 Width, Int32 Height, Int32 MipCount, Int32 Faces, String FormatName, CompressionFormat Format, Int32 BlockBytes, Int32 PixelBytes, Int32 DataOffset)
		{
			public Boolean IsBlockCompressed => this.BlockBytes > 0;
			public Boolean IsHdr => this.Format == CompressionFormat.Bc6U || this.Format == CompressionFormat.Bc6S;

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

		public static DdsHeader ReadHeader(ReadOnlySpan<Byte> data)
		{
			if (data.Length < HeaderSize || !data.StartsWith("DDS "u8)) throw new InvalidDataException("Not a DDS file");

			var height = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12));
			var width = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(16));
			var mipCount = Math.Max(1, BinaryPrimitives.ReadInt32LittleEndian(data.Slice(28)));
			var pixelFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(80));
			var fourCc = Encoding.ASCII.GetString(data.Slice(84, 4)).TrimEnd('\0');
			var bitCount = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(88));
			var redMask = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(92));
			var caps2 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(112));
			var faces = (caps2 & 0x200) != 0 ? 6 : 1;

			var offset = HeaderSize;
			String name;
			CompressionFormat format;
			Int32 blockBytes = 0, pixelBytes = 0;

			if ((pixelFlags & 0x4) != 0 && fourCc == "DX10")
			{
				if (data.Length < HeaderSize + Dx10HeaderSize) throw new InvalidDataException("Truncated DX10 header");

				var dxgi = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(HeaderSize));
				var arraySize = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(HeaderSize + 12));
				var miscFlag = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(HeaderSize + 8));
				if ((miscFlag & 0x4) != 0) faces = 6 * Math.Max(1, arraySize);

				offset += Dx10HeaderSize;
				(name, format, blockBytes, pixelBytes) = FromDxgi(dxgi);
			}
			else if ((pixelFlags & 0x4) != 0)
			{
				(name, format, blockBytes) = fourCc switch
				{
					"DXT1" => ("BC1", CompressionFormat.Bc1WithAlpha, 8),
					"DXT2" or "DXT3" => ("BC2", CompressionFormat.Bc2, 16),
					"DXT4" or "DXT5" => ("BC3", CompressionFormat.Bc3, 16),
					"ATI1" or "BC4U" or "BC4S" => ("BC4", CompressionFormat.Bc4, 8),
					"ATI2" or "BC5U" or "BC5S" => ("BC5", CompressionFormat.Bc5, 16),
					_ => ($"FourCC {fourCc}", CompressionFormat.Unknown, 0),
				};
			}
			else if (bitCount == 32)
			{
				// Uncompressed: tell RGBA from BGRA by where red lives
				(name, format, pixelBytes) = redMask == 0x00FF0000 ? ("B8G8R8A8", CompressionFormat.Bgra, 4) : ("R8G8B8A8", CompressionFormat.Rgba, 4);
			}
			else
			{
				(name, format) = ($"{bitCount}-bit uncompressed", CompressionFormat.Unknown);
			}

			return new DdsHeader(width, height, mipCount, faces, name, format, blockBytes, pixelBytes, offset);
		}

		private static (String, CompressionFormat, Int32, Int32) FromDxgi(Int32 dxgi) => dxgi switch
		{
			28 or 29 => ("R8G8B8A8", CompressionFormat.Rgba, 0, 4),
			87 or 91 => ("B8G8R8A8", CompressionFormat.Bgra, 0, 4),
			71 or 72 => ("BC1", CompressionFormat.Bc1WithAlpha, 8, 0),
			74 or 75 => ("BC2", CompressionFormat.Bc2, 16, 0),
			77 or 78 => ("BC3", CompressionFormat.Bc3, 16, 0),
			80 or 81 => ("BC4", CompressionFormat.Bc4, 8, 0),
			83 or 84 => ("BC5", CompressionFormat.Bc5, 16, 0),
			95 => ("BC6H UF16", CompressionFormat.Bc6U, 16, 0),
			96 => ("BC6H SF16", CompressionFormat.Bc6S, 16, 0),
			98 or 99 => ("BC7", CompressionFormat.Bc7, 16, 0),
			_ => ($"DXGI format {dxgi}", CompressionFormat.Unknown, 0, 0),
		};

		/// <summary>
		/// Decodes the largest mip level no bigger than <paramref name="maxDimension"/> on either side.
		/// <paramref name="file"/> is the base .dds (or .dds.a); split parts are found next to it.
		/// </summary>
		public static DdsImage Decode(VfsFile file, Int32 maxDimension = 2048)
		{
			var baseBytes = file.ReadAllBytes();
			var header = ReadHeader(baseBytes);

			if (header.Format == CompressionFormat.Unknown) throw new NotSupportedException($"Unsupported texture format: {header.FormatName}");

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

			return new DdsImage(width, height, rgba, $"{header.FormatName}, {header.Width}×{header.Height}, {header.MipCount} mips{split}{faces}; showing mip {level} ({width}×{height})");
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
			var available = baseLength;

			for (var level = 0; level < header.MipCount; level++)
			{
				if (used.Contains(level)) continue;

				var size = header.LevelSize(level);
				if (offset + size > available) break;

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

		private static Byte ToneMap(Single value)
		{
			var v = Math.Max(0, value);
			return (Byte)Math.Clamp(Math.Pow(v / (1 + v), 1 / 2.2) * 255, 0, 255);
		}
	}
}
