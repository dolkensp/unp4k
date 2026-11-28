using System.Buffers.Binary;
using System.Text;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;

namespace unp4k.archive.tests;

public static class Fixtures
{
	/// <summary>
	/// A minimal little-endian CryXmlB document: &lt;Root version="1"&gt;&lt;Child name="two" /&gt;&lt;/Root&gt;
	/// </summary>
	/// <summary>
	/// CryXML of a chain of elements (each the child of the one before) with their attributes
	/// </summary>
	public static Byte[] CryXml(params (String Name, (String Name, String Value)[] Attributes)[] nodes)
	{
		var strings = new List<Byte>();
		var offsets = new Dictionary<String, Int32>();
		Int32 Str(String s)
		{
			if (offsets.TryGetValue(s, out var existing)) return existing;
			var offset = offsets[s] = strings.Count;
			strings.AddRange(Encoding.UTF8.GetBytes(s));
			strings.Add(0);
			return offset;
		}

		var empty = Str("");
		var attributeCount = nodes.Sum(n => n.Attributes.Length);
		const Int32 headerLength = 8 + 9 * 4;
		var nodeOffset = headerLength;
		var attributeOffset = nodeOffset + nodes.Length * 28;
		var childOffset = attributeOffset + attributeCount * 8;
		var childCount = Math.Max(0, nodes.Length - 1);
		var stringOffset = childOffset + childCount * 4;

		var nodeBytes = new Byte[stringOffset - headerLength];
		void Int(Int32 at, Int32 value) => BinaryPrimitives.WriteInt32LittleEndian(nodeBytes.AsSpan(at - headerLength), value);
		void Short(Int32 at, Int16 value) => BinaryPrimitives.WriteInt16LittleEndian(nodeBytes.AsSpan(at - headerLength), value);

		var attribute = 0;
		for (var i = 0; i < nodes.Length; i++)
		{
			var at = nodeOffset + i * 28;
			Int(at, Str(nodes[i].Name)); Int(at + 4, empty);
			Short(at + 8, (Int16)nodes[i].Attributes.Length); Short(at + 10, (Int16)(i + 1 < nodes.Length ? 1 : 0));
			Int(at + 12, i - 1); Int(at + 16, attribute); Int(at + 20, i + 1 < nodes.Length ? i : -1);

			foreach (var (name, value) in nodes[i].Attributes)
			{
				Int(attributeOffset + attribute * 8, Str(name));
				Int(attributeOffset + attribute * 8 + 4, Str(value));
				attribute++;
			}

			if (i + 1 < nodes.Length) Int(childOffset + i * 4, i + 1);
		}

		var length = stringOffset + strings.Count;
		var data = new Byte[length];
		Encoding.ASCII.GetBytes("CryXmlB").CopyTo(data, 0);
		void Header(Int32 at, Int32 value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
		Header(8, length);
		Header(12, nodeOffset); Header(16, nodes.Length);
		Header(20, attributeOffset); Header(24, attributeCount);
		Header(28, childOffset); Header(32, childCount);
		Header(36, stringOffset); Header(40, strings.Count);
		nodeBytes.CopyTo(data, headerLength);
		strings.ToArray().CopyTo(data, stringOffset);
		return data;
	}

	public static Byte[] CryXml()
	{
		// String table: offsets are relative to its start
		var strings = new List<Byte>();
		Int32 Str(String s)
		{
			var offset = strings.Count;
			strings.AddRange(Encoding.ASCII.GetBytes(s));
			strings.Add(0);
			return offset;
		}

		var root = Str("Root");
		var version = Str("version");
		var one = Str("1");
		var child = Str("Child");
		var name = Str("name");
		var two = Str("two");
		var empty = Str("");

		const Int32 headerLength = 8 + 9 * 4; // "CryXmlB\0" + 9 ints
		var nodeOffset = headerLength;
		var attributeOffset = nodeOffset + 2 * 28;
		var childOffset = attributeOffset + 2 * 8;
		var stringOffset = childOffset + 1 * 4;
		var length = stringOffset + strings.Count;

		var data = new Byte[length];
		var span = data.AsSpan();
		Encoding.ASCII.GetBytes("CryXmlB").CopyTo(span);

		void Int(Int32 at, Int32 value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
		void Short(Int32 at, Int16 value) => BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(at), value);

		Int(8, length);
		Int(12, nodeOffset); Int(16, 2);
		Int(20, attributeOffset); Int(24, 2);
		Int(28, childOffset); Int(32, 1);
		Int(36, stringOffset); Int(40, strings.Count);

		// Node: name, content, attribute count, child count, parent, first attribute, first child, reserved
		Int(nodeOffset + 0, root); Int(nodeOffset + 4, empty); Short(nodeOffset + 8, 1); Short(nodeOffset + 10, 1); Int(nodeOffset + 12, -1); Int(nodeOffset + 16, 0); Int(nodeOffset + 20, 0);
		Int(nodeOffset + 28, child); Int(nodeOffset + 32, empty); Short(nodeOffset + 36, 1); Short(nodeOffset + 38, 0); Int(nodeOffset + 40, 0); Int(nodeOffset + 44, 1); Int(nodeOffset + 48, -1);

		Int(attributeOffset + 0, version); Int(attributeOffset + 4, one);
		Int(attributeOffset + 8, name); Int(attributeOffset + 12, two);

		Int(childOffset, 1);

		strings.ToArray().CopyTo(span.Slice(stringOffset));
		return data;
	}

	/// <summary>
	/// A BC1 DDS texture with a full mip chain. Each level is filled with a different solid colour
	/// so a test can tell which level was decoded.
	/// </summary>
	public static (Byte[] Header, List<Byte[]> Levels) Bc1Texture(Int32 size)
	{
		var levels = new List<Byte[]>();
		var encoder = new BcEncoder(CompressionFormat.Bc1);

		var mipCount = 0;
		for (var s = size; s >= 1; s >>= 1)
		{
			var pixels = new Byte[s * s * 4];
			var colour = LevelColour(mipCount);
			for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = colour.R; pixels[i + 1] = colour.G; pixels[i + 2] = colour.B; pixels[i + 3] = 255; }

			levels.Add(encoder.EncodeToRawBytes(pixels, s, s, PixelFormat.Rgba32, 0, out _, out _));
			mipCount++;
		}

		var header = new Byte[128];
		var h = header.AsSpan();
		Encoding.ASCII.GetBytes("DDS ").CopyTo(h);
		BinaryPrimitives.WriteInt32LittleEndian(h.Slice(4), 124);
		BinaryPrimitives.WriteInt32LittleEndian(h.Slice(8), 0x000A1007);
		BinaryPrimitives.WriteInt32LittleEndian(h.Slice(12), size);
		BinaryPrimitives.WriteInt32LittleEndian(h.Slice(16), size);
		BinaryPrimitives.WriteInt32LittleEndian(h.Slice(28), mipCount);
		BinaryPrimitives.WriteInt32LittleEndian(h.Slice(76), 32);
		BinaryPrimitives.WriteInt32LittleEndian(h.Slice(80), 0x4);
		Encoding.ASCII.GetBytes("DXT1").CopyTo(h.Slice(84));
		BinaryPrimitives.WriteInt32LittleEndian(h.Slice(108), 0x401008);

		return (header, levels);
	}

	public static (Byte R, Byte G, Byte B) LevelColour(Int32 level) => level switch
	{
		0 => (255, 0, 0),
		1 => (0, 255, 0),
		2 => (0, 0, 255),
		3 => (255, 255, 0),
		_ => (255, 0, 255),
	};
}
