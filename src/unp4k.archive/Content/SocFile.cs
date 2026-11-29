using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using unforge;

namespace unp4k.archive.Content
{
	/// <summary>
	/// Object container scene files (.soc, inside .socpak): a CryEngine chunk file. "CrChF", a
	/// version (0x746), the chunk count and the chunk table offset; each table entry is 16 bytes:
	/// type (u16), version (u16), id, size, offset. Chunk 0x0004 is CryXML (the container's entities);
	/// the others are binary. The .socpak's manifest (.xml) gives the .soc's CRC-32C as crcSOC.
	/// </summary>
	public static partial class SocFile
	{
		public static Boolean IsSoc(ReadOnlySpan<Byte> head) => head.StartsWith("CrChF"u8);

		public sealed record Chunk(UInt16 Type, UInt16 Version, Int32 Id, Int32 Offset, Int32 Size);

		public static Chunk[] ReadChunks(ReadOnlySpan<Byte> data)
		{
			if (!IsSoc(data) || data.Length < 16) throw new InvalidDataException("Not a chunk file");

			var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8));
			var table = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12));
			if (count < 0 || table < 16 || table + (Int64)count * 16 > data.Length) throw new InvalidDataException("Bad chunk table");

			var chunks = new Chunk[count];
			for (var c = 0; c < count; c++)
			{
				var e = data.Slice(table + c * 16);
				chunks[c] = new Chunk(BinaryPrimitives.ReadUInt16LittleEndian(e), BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(2)),
					BinaryPrimitives.ReadInt32LittleEndian(e.Slice(4)), BinaryPrimitives.ReadInt32LittleEndian(e.Slice(12)), BinaryPrimitives.ReadInt32LittleEndian(e.Slice(8)));
			}

			return chunks;
		}

		/// <summary>
		/// What a chunk holds, as far as is known
		/// </summary>
		public static String Describe(UInt16 type) => type switch
		{
			0x0002 => "header",
			0x0004 => "entities (CryXML)",
			0x0008 => "binary records keyed by GUID (not decoded)",
			0x0009 => "binary records keyed by GUID (not decoded)",
			0x000E => "visibility areas",
			0x0010 => "static geometry: models placed in the container (see ObjectContainer)",
			_ => "unknown",
		};

		// Name-like runs: file paths and identifiers (binary data rarely makes six of these in a row)
		[GeneratedRegex(@"[A-Za-z0-9_./\\-]{6,}")]
		private static partial Regex Printable();

		/// <summary>
		/// The file as XML for reading: each chunk with what it holds; the entities chunk converted
		/// from CryXML, and the names found in binary chunks listed
		/// </summary>
		public static String ToXml(Byte[] data)
		{
			var version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
			var chunks = ReadChunks(data);
			var document = new XmlDocument();
			var root = document.CreateElement("ChunkFile");
			root.SetAttribute("version", $"0x{version:X}");
			root.SetAttribute("chunks", chunks.Length.ToString());
			document.AppendChild(document.CreateComment(" CryEngine chunk file (CrChF: .soc scenes, older .cgf models), shown by unp4k as XML "));
			document.AppendChild(root);

			foreach (var chunk in chunks)
			{
				var element = document.CreateElement("Chunk");
				element.SetAttribute("type", $"0x{chunk.Type:X4}");
				element.SetAttribute("version", chunk.Version.ToString());
				element.SetAttribute("id", chunk.Id.ToString());
				element.SetAttribute("size", chunk.Size.ToString());
				element.SetAttribute("holds", Describe(chunk.Type));
				root.AppendChild(element);

				if (chunk.Offset < 0 || chunk.Size < 0 || (Int64)chunk.Offset + chunk.Size > data.Length) { element.SetAttribute("error", "outside the file"); continue; }
				var bytes = data.AsSpan(chunk.Offset, chunk.Size);

				if (bytes.StartsWith("CryXml"u8) && CryXmlSerializer.ReadStream(new MemoryStream(bytes.ToArray()), ByteOrderEnum.AutoDetect, writeLog: false) is { DocumentElement: { } xml })
				{
					element.AppendChild(document.ImportNode(xml, deep: true));
					continue;
				}

				// Names inside binary chunks (geometry paths, area names)
				// Latin-1 keeps one character per byte, so bytes above 127 cannot pass as '?'
				var names = Printable().Matches(Encoding.Latin1.GetString(bytes)).Select(m => m.Value).Where(n => n.Any(Char.IsLetter)).Distinct().ToList();
				foreach (var name in names.Take(2000))
				{
					var item = document.CreateElement("Name");
					item.InnerText = name;
					element.AppendChild(item);
				}

				if (names.Count > 2000) element.SetAttribute("namesShown", "2000");
			}

			var builder = new StringBuilder(data.Length * 2);
			using (var writer = XmlWriter.Create(builder, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = true }))
			{
				document.WriteTo(writer);
			}

			return builder.ToString();
		}
	}

	/// <summary>
	/// CryEngine's GUID layout: two little-endian 64-bit halves (high, low), written as
	/// hhhhhhhh-hhhh-hhhh-llll-llllllllllll. Used by .brmp entity lists and .chf item references.
	/// </summary>
	public static class CryGuid
	{
		public static Guid Read(ReadOnlySpan<Byte> data)
		{
			var high = BinaryPrimitives.ReadUInt64LittleEndian(data);
			var low = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(8));

			Span<Byte> bytes = stackalloc Byte[16];
			BinaryPrimitives.WriteUInt64BigEndian(bytes, high);
			BinaryPrimitives.WriteUInt64BigEndian(bytes.Slice(8), low);
			return new Guid(bytes, bigEndian: true);
		}
	}
}
