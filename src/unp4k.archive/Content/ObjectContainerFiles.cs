using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using unp4k.archive.Vfs;

namespace unp4k.archive.Content
{
	/// <summary>
	/// Readable descriptions of binary files that have no text form of their own: object container
	/// entity lists (.brmp) and tables (.altg), and "BB" save slots (.dm damage maps, .chf
	/// character files). What is known is decoded; the rest is shown in hex. See
	/// docs/other-formats.md.
	/// </summary>
	public static partial class ObjectContainerFiles
	{
		public static Boolean CanDescribe(VfsFile file) => file.Extension.ToLowerInvariant() is ".brmp" or ".altg" or ".dm";

		public static String Describe(VfsFile file)
		{
			var data = file.ReadAllBytes(16 << 20);

			return file.Extension.ToLowerInvariant() switch
			{
				".brmp" => DescribeEntityList(file, data),
				".altg" => DescribeAltg(data),
				".dm" => DescribeSaveSlot("Damage map (.dm)", data),
				_ => Hex(data, "Data"),
			};
		}

		[GeneratedRegex(@"<Entity\s[^>]*?Name=""(?<name>[^""]*)""[^>]*?EntityCryGUID=""(?<guid>[^""]+)""[^>]*>")]
		private static partial Regex EntityElement();

		[GeneratedRegex(@"(\w+)=""([^""]*)""")]
		private static partial Regex XmlAttribute();

		/// <summary>
		/// .brmp: "BMRP", 4 bytes (vary; unknown), 12 zero bytes, the static and dynamic entity counts
		/// (the manifest's entityCountStatic and entityCountDynamic), then that many CryGUIDs. The
		/// static entities are the .soc's (named from it); the dynamic ones are not in the .soc.
		/// </summary>
		public static String DescribeEntityList(VfsFile file, ReadOnlySpan<Byte> data)
		{
			var text = new StringBuilder();
			if (data.Length < 28 || !data.StartsWith("BMRP"u8)) return Hex(data, "Not a BMRP file");

			var statics = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(20));
			var dynamics = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(24));
			text.AppendLine("Object container entity list (.brmp)");
			text.AppendLine($"  header: \"BMRP\", unknown 0x{BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4)):X8}, {statics:N0} static and {dynamics:N0} dynamic entities");

			if (28 + 16L * (statics + dynamics) > data.Length || statics < 0 || dynamics < 0) return text.AppendLine("  (the counts do not fit the file)").ToString();

			// Names, classes and positions from the .soc beside it
			var entities = new Dictionary<Guid, String>();
			var soc = file.Parent?.Files.FirstOrDefault(f => f.Name.EndsWith(".soc", StringComparison.OrdinalIgnoreCase));
			if (soc != null)
			{
				try
				{
					foreach (Match match in EntityElement().Matches(ContentInspector.ReadText(soc).Text))
					{
						if (!Guid.TryParse(match.Groups["guid"].Value, out var guid)) continue;

						var attributes = XmlAttribute().Matches(match.Value).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
						var details = String.Join("  ", new[] { attributes.GetValueOrDefault("EntityClass"), attributes.TryGetValue("Pos", out var pos) ? $"at {pos}" : null }.Where(s => s != null));
						entities[guid] = $"{match.Groups["name"].Value,-48} {details}";
					}
				}
				catch (Exception ex) when (ex is System.IO.InvalidDataException or System.Xml.XmlException)
				{
				}
			}

			text.AppendLine();
			text.AppendLine($"Static entities ({statics:N0}){(soc != null ? $", named from {soc.Name}" : String.Empty)}:");
			for (var i = 0; i < statics; i++)
			{
				var guid = CryGuid.Read(data.Slice(28 + 16 * i));
				text.AppendLine($"  {guid}  {entities.GetValueOrDefault(guid) ?? "(not in the .soc)"}");
			}

			text.AppendLine();
			text.AppendLine($"Dynamic entities ({dynamics:N0}):");
			for (var i = 0; i < dynamics; i++) text.AppendLine($"  {CryGuid.Read(data.Slice(28 + 16 * (statics + i)))}");

			return text.ToString();
		}

		/// <summary>
		/// .altg: "ALTG", 4 zero bytes, a version (6), 16 zero bytes, a count at 28, then variable-
		/// length entries (floats, including bounding boxes, and 32-bit values; not decoded)
		/// </summary>
		public static String DescribeAltg(ReadOnlySpan<Byte> data)
		{
			if (data.Length < 32 || !data.StartsWith("ALTG"u8)) return Hex(data, "Not an ALTG file");

			var text = new StringBuilder();
			text.AppendLine("Object container table (.altg)");
			text.AppendLine($"  header: \"ALTG\", version {BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8))}, {BinaryPrimitives.ReadInt32LittleEndian(data.Slice(28)):N0} entries of varying size (layout not decoded)");

			// Bounding boxes (min ≤ max, sizes under 100 km) stand out among the floats
			var boxes = new List<String>();
			Span<Single> f = stackalloc Single[6]; // once, outside the loop (stackalloc is not freed per iteration)
			for (var o = 32; o + 24 <= data.Length && boxes.Count < 2000; o += 4)
			{
				for (var i = 0; i < 6; i++) f[i] = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(o + i * 4));
				var plausible = true;
				var nonZero = 0;
				foreach (var x in f)
				{
					plausible &= Single.IsFinite(x) && Math.Abs(x) < 1e5 && (x == 0 || Math.Abs(x) > 1e-3);
					if (x != 0) nonZero++;
				}

				if (plausible && f[0] < f[3] && f[1] < f[4] && f[2] < f[5] && nonZero >= 4)
				{
					boxes.Add($"  @0x{o:X5}  ({f[0]:0.###}, {f[1]:0.###}, {f[2]:0.###}) .. ({f[3]:0.###}, {f[4]:0.###}, {f[5]:0.###})");
					o += 20;
				}
			}

			if (boxes.Count > 0)
			{
				text.AppendLine();
				text.AppendLine($"Bounding boxes found ({boxes.Distinct().Count():N0} at {boxes.Count:N0} places; likely, not certain):");
				foreach (var box in boxes.Take(200)) text.AppendLine(box);
			}

			text.AppendLine();
			return text.Append(Hex(data, "Data")).ToString();
		}

		/// <summary>
		/// "BB" save slots (.dm, .chf): the header fields, then the decompressed data in hex
		/// </summary>
		public static String DescribeSaveSlot(String title, ReadOnlySpan<Byte> data)
		{
			var payload = CharacterHeadFile.Unpack(data);
			if (payload == null) return Hex(data, $"{title}: not a BB + zstd slot");

			var text = new StringBuilder();
			text.AppendLine(title);
			text.AppendLine($"  header: \"BB\", unknown 0x{BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2)):X4}, unknown 0x{BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4)):X8}, {BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8)):N0} bytes compressed, {payload.Length:N0} bytes of data in a {data.Length:N0}-byte slot");
			text.AppendLine($"  data starts with {BinaryPrimitives.ReadInt32LittleEndian(payload)} and {(payload.Length >= 8 ? BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4)) : 0)} (layout not decoded)");
			text.AppendLine();
			return text.Append(Hex(payload, "Data (decompressed)")).ToString();
		}

		public static String Hex(ReadOnlySpan<Byte> data, String title)
		{
			var text = new StringBuilder(data.Length * 4);
			text.AppendLine($"{title}:");

			for (var row = 0; row < data.Length; row += 16)
			{
				var line = data.Slice(row, Math.Min(16, data.Length - row));
				text.Append("  ").Append(row.ToString("X6", CultureInfo.InvariantCulture)).Append("  ");
				for (var i = 0; i < 16; i++) text.Append(i < line.Length ? line[i].ToString("X2", CultureInfo.InvariantCulture) + " " : "   ");
				text.Append(' ');
				foreach (var b in line) text.Append(b is >= 32 and < 127 ? (Char)b : '.');
				text.AppendLine();
			}

			return text.ToString();
		}
	}
}
