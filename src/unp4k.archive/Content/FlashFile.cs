using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace unp4k.archive.Content
{
	/// <summary>
	/// An image in a Flash/Scaleform file: decoded pixels (lossless bitmaps), encoded bytes for the
	/// caller to decode (JPEG, PNG, GIF), or a texture the file refers to (Scaleform external images)
	/// </summary>
	public sealed record FlashImage(Int32 CharacterId, String Kind, Int32 Width, Int32 Height, Byte[]? Rgba = null, Byte[]? Encoded = null, String? ExternalFile = null, String? ExportName = null)
	{
		public override String ToString() => this.ExternalFile != null
			? $"#{this.CharacterId} external {Path.GetFileName(this.ExternalFile)} ({this.Width}×{this.Height})"
			: $"#{this.CharacterId} {this.Kind}{(this.Width > 0 ? $" {this.Width}×{this.Height}" : String.Empty)}";
	}

	/// <summary>
	/// Flash (.swf) and Scaleform (.gfx) files: "FWS"/"GFX" uncompressed, "CWS"/"CFX" zlib from byte
	/// 8; a frame rectangle, rate and count; then tags ([code:10][length:6], 0x3F meaning a 32-bit
	/// length follows). What is read: the tags (Scaleform's 1000+ included), exported symbols and
	/// ActionScript classes, imports, frame labels, fonts, text fields, embedded bitmaps and the
	/// textures Scaleform refers to. Shapes and ActionScript are listed, not interpreted.
	/// </summary>
	public sealed class FlashFile
	{
		public String Signature { get; private init; } = String.Empty;
		public Int32 Version { get; private init; }
		public Int32 Width { get; private set; }
		public Int32 Height { get; private set; }
		public Double FrameRate { get; private set; }
		public Int32 FrameCount { get; private set; }

		public List<(Int32 Code, Int32 Length)> Tags { get; } = new();
		public List<(Int32 Id, String Name)> Exports { get; } = new();
		public List<(Int32 Id, String Name)> Classes { get; } = new();
		public List<String> Imports { get; } = new();
		public List<String> Labels { get; } = new();
		public List<String> Fonts { get; } = new();
		public List<String> Texts { get; } = new();
		public List<String> ScriptNames { get; } = new();
		public List<FlashImage> Images { get; } = new();
		public String? Exporter { get; private set; }

		private static readonly Byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47 };

		/// <summary>
		/// The archive file a Scaleform external image names (a path relative to the .gfx, with or
		/// without an extension; the textures are .dds)
		/// </summary>
		public static Vfs.VfsFile? ResolveExternal(Vfs.VfsFile gfx, String name)
		{
			if (gfx.Parent == null) return null;

			var folder = gfx.Parent.RelativePath;
			var relative = name.Replace('\\', '/');
			var path = System.IO.Path.GetFullPath(System.IO.Path.Combine("/", folder, relative)).Replace('\\', '/').TrimStart('/');
			if (System.IO.Path.GetPathRoot(path) is { Length: > 0 } drive) path = path[drive.Length..].Replace('\\', '/');

			var root = gfx.Parent;
			while (root.Parent != null) root = root.Parent;

			foreach (var candidate in new[] { path, path + ".dds", System.IO.Path.ChangeExtension(path, ".dds") })
			{
				if (root.ResolveAsync(candidate).GetAwaiter().GetResult() is Vfs.VfsFile file) return file;
			}

			return null;
		}

		public static Boolean IsFlash(ReadOnlySpan<Byte> head) =>
			head.Length >= 4 && (head.StartsWith("FWS"u8) || head.StartsWith("CWS"u8) || head.StartsWith("GFX"u8) || head.StartsWith("CFX"u8));

		public static FlashFile Read(ReadOnlySpan<Byte> data)
		{
			if (!IsFlash(data) || data.Length < 8) throw new InvalidDataException("Not a Flash or Scaleform file");

			var signature = Encoding.ASCII.GetString(data.Slice(0, 3));
			var body = signature is "CWS" or "CFX" ? Inflate(data.Slice(8)) : data.Slice(8).ToArray();
			var file = new FlashFile { Signature = signature, Version = data[3] };
			file.Parse(body);
			return file;
		}

		private static Byte[] Inflate(ReadOnlySpan<Byte> data)
		{
			using var input = new ZLibStream(new MemoryStream(data.ToArray()), CompressionMode.Decompress);
			using var output = new MemoryStream();
			input.CopyTo(output);
			return output.ToArray();
		}

		private void Parse(Byte[] body)
		{
			// Frame rectangle: 5-bit field size, then four signed fields in twips
			var bits = body[0] >> 3;
			var reader = new BitReader(body);
			reader.Read(5);
			Int32 xMin = reader.Signed(bits), xMax = reader.Signed(bits), yMin = reader.Signed(bits), yMax = reader.Signed(bits);
			this.Width = (xMax - xMin) / 20;
			this.Height = (yMax - yMin) / 20;

			var offset = (5 + bits * 4 + 7) / 8;
			this.FrameRate = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset)) / 256.0;
			this.FrameCount = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset + 2));
			offset += 4;

			while (offset + 2 <= body.Length)
			{
				var header = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset));
				var code = header >> 6;
				var length = header & 0x3F;
				offset += 2;

				if (length == 0x3F)
				{
					if (offset + 4 > body.Length) break;
					length = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset));
					offset += 4;
				}

				if (length < 0 || offset + (Int64)length > body.Length) break;

				this.Tags.Add((code, length));
				try { this.ReadTag(code, body.AsSpan(offset, length)); }
				catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or InvalidDataException) { }

				if (code == 0) break;
				offset += length;
			}
		}

		private void ReadTag(Int32 code, ReadOnlySpan<Byte> tag)
		{
			switch (code)
			{
				case 56: // ExportAssets: count, then (id, name)
				case 76: // SymbolClass: the same, for ActionScript classes
				{
					var count = BinaryPrimitives.ReadUInt16LittleEndian(tag);
					var at = 2;
					for (var i = 0; i < count && at + 2 < tag.Length; i++)
					{
						var id = BinaryPrimitives.ReadUInt16LittleEndian(tag.Slice(at));
						var name = CString(tag, at + 2, out at);
						(code == 56 ? this.Exports : this.Classes).Add((id, name));
					}

					break;
				}

				case 57: // ImportAssets: url, count, (id, name)
				case 71: // ImportAssets2
				{
					var url = CString(tag, 0, out var at);
					if (code == 71) at += 2;
					var count = BinaryPrimitives.ReadUInt16LittleEndian(tag.Slice(at));
					at += 2;
					var names = new List<String>();
					for (var i = 0; i < count && at + 2 < tag.Length; i++) names.Add(CString(tag, at + 2, out at));
					this.Imports.Add($"{url}: {String.Join(", ", names)}");
					break;
				}

				case 43: // FrameLabel
					this.Labels.Add(CString(tag, 0, out _));
					break;

				case 48: // DefineFont2
				case 75: // DefineFont3
				{
					var flags = tag[2];
					var name = Encoding.UTF8.GetString(tag.Slice(5, tag[4]));
					var glyphs = BinaryPrimitives.ReadUInt16LittleEndian(tag.Slice(5 + tag[4]));
					this.Fonts.Add($"{name.TrimEnd('\0')} ({glyphs:N0} glyphs{((flags & 1) != 0 ? ", bold" : "")}{((flags & 2) != 0 ? ", italic" : "")})");
					break;
				}

				case 88: // DefineFontName: font id, name, copyright
				{
					var fontName = CString(tag, 2, out var copyrightAt);
					var copyright = CString(tag, copyrightAt, out _);
					this.Fonts.Add($"name: {fontName}{(copyright.Length > 0 ? $" ({copyright})" : String.Empty)}");
					break;
				}

				case 37: // DefineEditText: variable name and initial text
					this.ReadEditText(tag);
					break;

				case 82: // DoABC: flags, name, then bytecode
					this.ScriptNames.Add(CString(tag, 4, out _) is { Length: > 0 } abc ? abc : "(unnamed ActionScript 3 block)");
					break;

				case 20: // DefineBitsLossless
				case 36: // DefineBitsLossless2 (with alpha)
					this.Images.Add(Lossless(tag, alpha: code == 36));
					break;

				case 6:  // DefineBits (shares JPEGTables)
				case 21: // DefineBitsJPEG2
				case 35: // DefineBitsJPEG3 (+ zlib alpha)
				case 90: // DefineBitsJPEG4
				{
					var id = BinaryPrimitives.ReadUInt16LittleEndian(tag);
					var start = 2;
					var length = tag.Length - 2;
					if (code is 35 or 90) { length = BinaryPrimitives.ReadInt32LittleEndian(tag.Slice(2)); start = code == 90 ? 8 : 6; }

					var image = tag.Slice(start, Math.Min(length, tag.Length - start)).ToArray();

					// Old exporters put an extra EOI/SOI pair (FF D9 FF D8) in front
					if (image.Length > 4 && image[0] == 0xFF && image[1] == 0xD9 && image[2] == 0xFF && image[3] == 0xD8) image = image[4..];

					var kind = image.AsSpan().StartsWith(PngMagic) ? "PNG" : image.AsSpan().StartsWith("GIF"u8) ? "GIF" : "JPEG";
					this.Images.Add(new FlashImage(id, kind + (code is 35 or 90 ? " (alpha not applied)" : String.Empty), 0, 0, Encoded: image));
					break;
				}

				case 1000: // Scaleform ExporterInfo: version, flags, bitmap format, prefix, swf name
				{
					var version = BinaryPrimitives.ReadUInt16LittleEndian(tag);
					this.Exporter = $"Scaleform exporter {version >> 8}.{version & 0xFF}";
					break;
				}

				case 1001: // Scaleform DefineExternalImage: id (16), format, width, height, export name, file name
				case 1009: // DefineExternalImage2: id (32), format, width, height, export name, file name
				{
					var at = code == 1009 ? 4 : 2;
					var id = code == 1009 ? BinaryPrimitives.ReadInt32LittleEndian(tag) : BinaryPrimitives.ReadUInt16LittleEndian(tag);
					var width = BinaryPrimitives.ReadUInt16LittleEndian(tag.Slice(at + 2));
					var height = BinaryPrimitives.ReadUInt16LittleEndian(tag.Slice(at + 4));
					var export = String8(tag, at + 6, out var next);
					var fileName = String8(tag, next, out _);
					this.Images.Add(new FlashImage(id, "external texture", width, height, ExternalFile: fileName.Length > 0 ? fileName : export, ExportName: export));
					break;
				}
			}
		}

		private void ReadEditText(ReadOnlySpan<Byte> tag)
		{
			var reader = new BitReader(tag.Slice(2).ToArray());
			var bits = (Int32)reader.Read(5);
			for (var i = 0; i < 4; i++) reader.Signed(bits);
			var at = 2 + (Int32)((5 + bits * 4 + 7) / 8);

			var flags = BinaryPrimitives.ReadUInt16BigEndian(tag.Slice(at));
			at += 2;
			Boolean hasText = (flags & 0x8000) != 0, hasColor = (flags & 0x0400) != 0, hasMaxLength = (flags & 0x0200) != 0;
			Boolean hasFont = (flags & 0x0100) != 0, hasFontClass = (flags & 0x0080) != 0, hasLayout = (flags & 0x0020) != 0;

			if (hasFont) at += 2;
			if (hasFontClass) CString(tag, at, out at);
			if (hasFont || hasFontClass) at += 2;
			if (hasColor) at += 4;
			if (hasMaxLength) at += 2;
			if (hasLayout) at += 9;

			var variable = CString(tag, at, out at);
			var text = hasText ? CString(tag, at, out _) : String.Empty;
			if (variable.Length > 0 || text.Length > 0) this.Texts.Add($"{(variable.Length > 0 ? variable : "(text)")}: {Plain(text)}");
		}

		/// <summary>
		/// Text fields hold HTML; this keeps the words
		/// </summary>
		private static String Plain(String html)
		{
			var text = new StringBuilder(html.Length);
			var inTag = false;
			foreach (var c in html)
			{
				if (c == '<') inTag = true;
				else if (c == '>') inTag = false;
				else if (!inTag) text.Append(c);
			}

			var plain = System.Net.WebUtility.HtmlDecode(text.ToString()).Replace("\r", " ").Replace("\n", " ").Trim();
			return plain.Length > 160 ? plain[..160] + "…" : plain;
		}

		/// <summary>
		/// DefineBitsLossless(2): id, format (3 colour-mapped, 4 15-bit, 5 32-bit), width, height,
		/// [colour count - 1], zlib pixels (rows padded to 4 bytes); with alpha the colours are
		/// premultiplied ARGB, without it RGB / xRGB
		/// </summary>
		private static FlashImage Lossless(ReadOnlySpan<Byte> tag, Boolean alpha)
		{
			var id = BinaryPrimitives.ReadUInt16LittleEndian(tag);
			var format = tag[2];
			var width = BinaryPrimitives.ReadUInt16LittleEndian(tag.Slice(3));
			var height = BinaryPrimitives.ReadUInt16LittleEndian(tag.Slice(5));
			var kind = alpha ? "lossless with alpha" : "lossless";

			try
			{
				var colors = format == 3 ? tag[7] + 1 : 0;
				var pixels = Inflate(tag.Slice(format == 3 ? 8 : 7));
				var rgba = new Byte[width * height * 4];

				if (format == 5)
				{
					for (var i = 0; i < width * height && i * 4 + 3 < pixels.Length; i++)
					{
						Byte a = alpha ? pixels[i * 4] : (Byte)255, r = pixels[i * 4 + 1], g = pixels[i * 4 + 2], b = pixels[i * 4 + 3];
						if (alpha && a != 0 && a != 255) { r = (Byte)Math.Min(255, r * 255 / a); g = (Byte)Math.Min(255, g * 255 / a); b = (Byte)Math.Min(255, b * 255 / a); }
						rgba[i * 4] = r; rgba[i * 4 + 1] = g; rgba[i * 4 + 2] = b; rgba[i * 4 + 3] = a;
					}
				}
				else if (format == 3)
				{
					var entry = alpha ? 4 : 3;
					var stride = (width + 3) & ~3;
					var table = colors * entry;

					for (var y = 0; y < height; y++)
					{
						for (var x = 0; x < width; x++)
						{
							var index = table + y * stride + x;
							if (index >= pixels.Length) continue;
							var c = pixels[index] * entry;
							if (c + entry > table) continue;

							var o = (y * width + x) * 4;
							rgba[o] = pixels[c]; rgba[o + 1] = pixels[c + 1]; rgba[o + 2] = pixels[c + 2];
							rgba[o + 3] = alpha ? pixels[c + 3] : (Byte)255;
						}
					}
				}
				else
				{
					return new FlashImage(id, $"{kind} (format {format}, not decoded)", width, height);
				}

				return new FlashImage(id, kind, width, height, Rgba: rgba);
			}
			catch (InvalidDataException)
			{
				return new FlashImage(id, $"{kind} (damaged)", width, height);
			}
		}

		private static String CString(ReadOnlySpan<Byte> data, Int32 start, out Int32 next)
		{
			var end = data.Slice(start).IndexOf((Byte)0);
			if (end < 0) end = data.Length - start;
			next = start + end + 1;
			return Encoding.UTF8.GetString(data.Slice(start, end));
		}

		private static String String8(ReadOnlySpan<Byte> data, Int32 start, out Int32 next)
		{
			var length = data[start];
			next = start + 1 + length;
			return Encoding.UTF8.GetString(data.Slice(start + 1, length)).TrimEnd('\0');
		}

		private sealed class BitReader(Byte[] data)
		{
			private Int64 _bit;

			public UInt32 Read(Int32 count)
			{
				UInt32 value = 0;
				for (var i = 0; i < count; i++, this._bit++) value = value << 1 | (UInt32)(data[this._bit / 8] >> (7 - (Int32)(this._bit % 8)) & 1);
				return value;
			}

			public Int32 Signed(Int32 count)
			{
				if (count == 0) return 0;
				var value = this.Read(count);
				return (value & 1u << (count - 1)) != 0 ? (Int32)(value | ~0u << count) : (Int32)value;
			}
		}

		/// <summary>
		/// Tag names, Flash and Scaleform
		/// </summary>
		public static String TagName(Int32 code) => code switch
		{
			0 => "End", 1 => "ShowFrame", 2 => "DefineShape", 4 => "PlaceObject", 5 => "RemoveObject", 6 => "DefineBits",
			7 => "DefineButton", 8 => "JPEGTables", 9 => "SetBackgroundColor", 10 => "DefineFont", 11 => "DefineText",
			12 => "DoAction", 13 => "DefineFontInfo", 14 => "DefineSound", 15 => "StartSound", 18 => "SoundStreamHead",
			19 => "SoundStreamBlock", 20 => "DefineBitsLossless", 21 => "DefineBitsJPEG2", 22 => "DefineShape2",
			24 => "Protect", 26 => "PlaceObject2", 28 => "RemoveObject2", 32 => "DefineShape3", 33 => "DefineText2",
			34 => "DefineButton2", 35 => "DefineBitsJPEG3", 36 => "DefineBitsLossless2", 37 => "DefineEditText",
			39 => "DefineSprite", 43 => "FrameLabel", 45 => "SoundStreamHead2", 46 => "DefineMorphShape", 48 => "DefineFont2",
			56 => "ExportAssets", 57 => "ImportAssets", 58 => "EnableDebugger", 59 => "DoInitAction", 60 => "DefineVideoStream",
			62 => "DefineFontInfo2", 64 => "EnableDebugger2", 65 => "ScriptLimits", 66 => "SetTabIndex", 69 => "FileAttributes",
			70 => "PlaceObject3", 71 => "ImportAssets2", 73 => "DefineFontAlignZones", 74 => "CSMTextSettings", 75 => "DefineFont3",
			76 => "SymbolClass", 77 => "Metadata", 78 => "DefineScalingGrid", 82 => "DoABC", 83 => "DefineShape4",
			84 => "DefineMorphShape2", 86 => "DefineSceneAndFrameLabelData", 87 => "DefineBinaryData", 88 => "DefineFontName",
			90 => "DefineBitsJPEG4", 91 => "DefineFont4",
			1000 => "Scaleform ExporterInfo", 1001 => "Scaleform DefineExternalImage", 1002 => "Scaleform FontTextureInfo",
			1003 => "Scaleform DefineExternalGradient", 1004 => "Scaleform DefineGradientMap", 1005 => "Scaleform DefineCompactedFont",
			1006 => "Scaleform DefineExternalSound", 1007 => "Scaleform DefineExternalStreamSound", 1008 => "Scaleform DefineSubImage",
			1009 => "Scaleform DefineExternalImage2",
			_ => $"Tag {code}",
		};

		/// <summary>
		/// A readable summary: header, tag counts, and everything named
		/// </summary>
		public String Describe(Func<String, String?>? resolve = null)
		{
			var text = new StringBuilder();
			var kind = this.Signature is "GFX" or "CFX" ? "Scaleform" : "Flash";
			text.AppendLine($"{kind} file ({this.Signature}, version {this.Version}{(this.Signature is "CFX" or "CWS" ? ", zlib-compressed" : String.Empty)})");
			text.AppendLine($"  stage {this.Width}×{this.Height}, {this.FrameRate.ToString("0.##", CultureInfo.InvariantCulture)} fps, {this.FrameCount:N0} frame{(this.FrameCount == 1 ? "" : "s")}{(this.Exporter != null ? $", {this.Exporter}" : String.Empty)}");
			text.AppendLine();

			text.AppendLine($"Tags ({this.Tags.Count:N0}):");
			foreach (var group in this.Tags.GroupBy(t => t.Code).OrderByDescending(g => g.Count()))
			{
				text.AppendLine($"  {group.Count(),6:N0} × {TagName(group.Key)} ({group.Sum(t => (Int64)t.Length):N0} bytes)");
			}

			void Section(String title, IEnumerable<String> items, Int32 limit = 500)
			{
				var list = items.ToList();
				if (list.Count == 0) return;
				text.AppendLine();
				text.AppendLine($"{title} ({list.Count:N0}):");
				foreach (var item in list.Take(limit)) text.AppendLine("  " + item);
				if (list.Count > limit) text.AppendLine($"  … {list.Count - limit:N0} more");
			}

			Section("Images", this.Images.Select(i => i.ExternalFile != null && resolve?.Invoke(i.ExternalFile) is { } found ? $"{i}  → {found}" : i.ToString()));
			Section("Exported symbols", this.Exports.Select(e => $"#{e.Id} {e.Name}"));
			Section("ActionScript classes", this.Classes.Select(c => $"#{c.Id} {c.Name}"));
			Section("ActionScript blocks", this.ScriptNames);
			Section("Imports", this.Imports);
			Section("Frame labels", this.Labels);
			Section("Fonts", this.Fonts);
			Section("Text fields", this.Texts);
			return text.ToString();
		}
	}
}
