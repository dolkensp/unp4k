using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using unforge;
using unp4k.archive.Vfs;

namespace unp4k.archive.Content
{
	public enum ContentKind
	{
		Binary,
		Text,
		Xml,
		CryXml,
		Dds,
		DataForge,
		Archive,
		Model,

		/// <summary>Wwise audio: .wem media and .bnk soundbanks</summary>
		Audio,

		/// <summary>Flash (.swf) and Scaleform (.gfx) user interfaces</summary>
		Flash,

		/// <summary>Headerless planet grids (.r16, .r8, .raw)</summary>
		Raster,

		/// <summary>PNG, JPEG, GIF, BMP or WebP</summary>
		Picture,

		/// <summary>SVG vector art</summary>
		Svg,

		/// <summary>TrueType / OpenType fonts</summary>
		Font,

		/// <summary>JSON (.json, and planet/ecosystem data such as .dpl, .eco, .climasset, .geoasset, .opr)</summary>
		Json,

		/// <summary>The sky's star catalogue (stars.dat)</summary>
		Stars,

		/// <summary>Face rigs (.dna, .RigLogic)</summary>
		FaceRig,
	}

	public static class ContentInspector
	{
		private static readonly HashSet<String> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
		{
			".txt", ".cfg", ".ini", ".json", ".lua", ".log", ".csv", ".ext", ".id", ".cdf", ".chrparams", ".adb",
			".mtl", ".xml", ".entxml", ".animevents", ".bspace", ".comb", ".dlg", ".mesh", ".lyr", ".rmp", ".veg",
			".sdf", ".shader", ".cfx", ".cfi", ".fxh", ".hlsl", ".cfr", ".mfx", ".agl", ".rpm", ".layout",
			".bat", ".py", ".md", ".html", ".htm", ".css", ".js", ".svg", ".yml", ".yaml", ".toml",
		};

		/// <summary>
		/// Writer settings matching unforge's XML output
		/// </summary>
		public static readonly XmlWriterSettings XmlSettings = new()
		{
			OmitXmlDeclaration = true,
			Encoding = new UTF8Encoding(false),
			Indent = true,
			IndentChars = "  ",
			NewLineChars = "\r\n",
			NewLineHandling = NewLineHandling.Replace,
			CheckCharacters = false,
		};

		/// <summary>
		/// Works out what a file holds from its extension and first bytes
		/// </summary>
		public static ContentKind Detect(VfsFile file)
		{
			if (file is DataForgeRecordFile) return ContentKind.Xml;

			if (file.IsContainer)
			{
				switch (ContainerKinds.Get(file.Name))
				{
					case ContainerKind.DataForge: return ContentKind.DataForge;
					case ContainerKind.Archive: return ContentKind.Archive;
				}
			}

			Span<Byte> head = stackalloc Byte[16];
			Int32 read;

			try
			{
				using var stream = file.Open();
				read = ReadAtMost(stream, head);
			}
			catch
			{
				return ContentKind.Binary;
			}

			var kind = Detect(file.Name, head.Slice(0, read));

			// Without decoding, CryXML is just binary data
			return kind == ContentKind.CryXml && file.IsRaw ? ContentKind.Binary : kind;
		}

		public static ContentKind Detect(String name, ReadOnlySpan<Byte> head)
		{
			if (head.StartsWith("CryXml"u8) || head.StartsWith("CRY3SDK"u8)) return ContentKind.CryXml;

			// Object container scenes (.soc): a chunk file whose entities are CryXML; read as XML
			if (SocFile.IsSoc(head)) return ContentKind.CryXml;
			if (head.StartsWith("DDS "u8)) return ContentKind.Dds;

			// Wwise media (RIFF/RIFX WAVE) and soundbanks (BKHD first)
			if ((head.StartsWith("RIFF"u8) || head.StartsWith("RIFX"u8)) && head.Length >= 12 && head.Slice(8).StartsWith("WAVE"u8)) return ContentKind.Audio;
			if (head.StartsWith("BKHD"u8)) return ContentKind.Audio;
			if (FlashFile.IsFlash(head) && (name.EndsWith(".gfx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".swf", StringComparison.OrdinalIgnoreCase))) return ContentKind.Flash;

			// Ogg (music in mods/JukeboxMusic): played like Wwise sounds
			if (head.StartsWith("OggS"u8)) return ContentKind.Audio;

			if (head.StartsWith(new Byte[] { 0x89, 0x50, 0x4E, 0x47 }) || head.StartsWith(new Byte[] { 0xFF, 0xD8, 0xFF }) || head.StartsWith("GIF8"u8) || (head.StartsWith("BM"u8) && name.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))) return ContentKind.Picture;
			if (head.StartsWith("RIFF"u8) && head.Length >= 12 && head.Slice(8).StartsWith("WEBP"u8)) return ContentKind.Picture;

			if (StarCatalogue.IsCatalogue(head)) return ContentKind.Stars;
			if (FaceRigFiles.IsFaceRig(head)) return ContentKind.FaceRig;
			if (Models.ObjModel.IsObj(name, head)) return ContentKind.Model;

			var extension = Path.GetExtension(name).ToLowerInvariant();
			if (extension is ".ttf" or ".otf" && (head.StartsWith(new Byte[] { 0, 1, 0, 0 }) || head.StartsWith("OTTO"u8) || head.StartsWith("true"u8))) return ContentKind.Font;

			// Headerless grids would pass for text (any byte can be an elevation)
			if (RasterImage.IsRaster(name)) return ContentKind.Raster;

			if (extension == ".svg") return ContentKind.Svg;

			var json = SkipBom(head).TrimStart(" \t\r\n"u8);
			if (json.Length > 0 && (json[0] == '{' || json[0] == '[') && extension is ".json" or ".dpl" or ".eco" or ".climasset" or ".geoasset" or ".opr" or ".geojson") return ContentKind.Json;
			if (head.StartsWith("#ivo"u8) && Models.IvoModel.IsModelFile(name)) return ContentKind.Model;
			if (IsSplitDdsPart(name)) return ContentKind.Binary;

			// The gloss/alpha companion (name.dds.a) is a DDS without the "DDS " magic
			if (name.EndsWith(".dds.a", StringComparison.OrdinalIgnoreCase) && DdsDecoder.IsDds(head)) return ContentKind.Dds;

			var text = SkipBom(head);
			if (text.Length > 0 && text[0] == '<') return ContentKind.Xml;

			if (TextExtensions.Contains(Path.GetExtension(name))) return ContentKind.Text;

			return LooksLikeText(head) ? ContentKind.Text : ContentKind.Binary;
		}

		/// <summary>
		/// Mip files that belong to a split DDS texture (name.dds.1, name.dds.2a, ...)
		/// </summary>
		public static Boolean IsSplitDdsPart(String name)
		{
			var index = name.LastIndexOf(".dds.", StringComparison.OrdinalIgnoreCase);
			if (index < 0) return false;

			var suffix = name.AsSpan(index + 5);
			return suffix.Length > 0 && Char.IsDigit(suffix[0]);
		}

		/// <summary>
		/// Reads a text-like file as a string, converting CryXML to XML. At most
		/// <paramref name="maxBytes"/> of the source are read.
		/// </summary>
		public static (String Text, Boolean Truncated) ReadText(VfsFile file, Int32 maxBytes = 32 << 20)
		{
			var bytes = file.ReadAllBytes(maxBytes + 1L);
			var truncated = bytes.Length > maxBytes;

			if (truncated) Array.Resize(ref bytes, maxBytes);

			if (!truncated && SocFile.IsSoc(bytes))
			{
				try { return (SocFile.ToXml(bytes), false); }
				catch (InvalidDataException) { }
			}

			if (!truncated && Detect(file.Name, bytes.AsSpan(0, Math.Min(bytes.Length, 16))) == ContentKind.CryXml)
			{
				return (CryXmlToString(bytes), false);
			}

			return (DecodeText(bytes), truncated);
		}

		public static String CryXmlToString(Byte[] bytes)
		{
			var document = CryXmlSerializer.ReadStream(new MemoryStream(bytes), ByteOrderEnum.AutoDetect, writeLog: false);

			if (document == null) return DecodeText(bytes);

			var builder = new StringBuilder(bytes.Length * 2);

			using (var writer = XmlWriter.Create(builder, XmlSettings))
			{
				document.WriteTo(writer);
			}

			return builder.ToString();
		}

		/// <summary>
		/// Converts CryXML to XML bytes; returns the input unchanged if it is not CryXML
		/// </summary>
		public static Byte[] ConvertCryXml(Byte[] bytes)
		{
			if (Detect(String.Empty, bytes.AsSpan(0, Math.Min(bytes.Length, 16))) != ContentKind.CryXml) return bytes;

			var document = CryXmlSerializer.ReadStream(new MemoryStream(bytes), ByteOrderEnum.AutoDetect, writeLog: false);
			if (document == null) return bytes;

			using var output = new MemoryStream(bytes.Length * 2);

			using (var writer = XmlWriter.Create(output, XmlSettings))
			{
				document.WriteTo(writer);
			}

			return output.ToArray();
		}

		public static String DecodeText(ReadOnlySpan<Byte> bytes)
		{
			if (bytes.StartsWith(new Byte[] { 0xFF, 0xFE })) return Encoding.Unicode.GetString(bytes.Slice(2));
			if (bytes.StartsWith(new Byte[] { 0xFE, 0xFF })) return Encoding.BigEndianUnicode.GetString(bytes.Slice(2));

			return Encoding.UTF8.GetString(SkipBom(bytes));
		}

		private static ReadOnlySpan<Byte> SkipBom(ReadOnlySpan<Byte> bytes) => bytes.StartsWith(new Byte[] { 0xEF, 0xBB, 0xBF }) ? bytes.Slice(3) : bytes;

		private static Boolean LooksLikeText(ReadOnlySpan<Byte> head)
		{
			if (head.Length == 0) return false;

			foreach (var b in head)
			{
				if (b == 0) return false;
				if (b < 0x09 || (b > 0x0D && b < 0x20 && b != 0x1B)) return false;
			}

			return true;
		}

		private static Int32 ReadAtMost(Stream stream, Span<Byte> buffer)
		{
			var total = 0;

			while (total < buffer.Length)
			{
				var read = stream.Read(buffer.Slice(total));
				if (read == 0) break;
				total += read;
			}

			return total;
		}
	}
}
