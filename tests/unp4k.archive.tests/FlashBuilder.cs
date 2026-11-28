using System.IO.Compression;
using System.Text;

namespace unp4k.archive.tests;

/// <summary>
/// Small Flash/Scaleform files for tests
/// </summary>
public static class FlashBuilder
{
	/// <summary>
	/// A 320×240 Scaleform file: a 2×2 lossless image with alpha (#3), an external texture (#4)
	/// named <paramref name="externalTexture"/>, an export, a frame label and a text field
	/// </summary>
	public static Byte[] Gfx(String externalTexture, Boolean compressed = false)
	{
		using var tags = new MemoryStream();
		var w = new BinaryWriter(tags);

		void Tag(Int32 code, Byte[] body)
		{
			if (body.Length < 0x3F) w.Write((UInt16)(code << 6 | body.Length));
			else { w.Write((UInt16)(code << 6 | 0x3F)); w.Write(body.Length); }
			w.Write(body);
		}

		Byte[] Body(Action<BinaryWriter> write) { using var m = new MemoryStream(); write(new BinaryWriter(m)); return m.ToArray(); }

		Tag(1000, Body(b => { b.Write((UInt16)0x036F); b.Write(0u); b.Write((UInt16)0); }));

		// DefineBitsLossless2, format 5: premultiplied ARGB, zlib; red, green, blue, half-transparent white
		var argb = new Byte[] { 255, 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 128, 128, 128, 128 };
		using (var pixels = new MemoryStream())
		{
			using (var z = new ZLibStream(pixels, CompressionLevel.Fastest, true)) z.Write(argb);
			Tag(36, Body(b => { b.Write((UInt16)3); b.Write((Byte)5); b.Write((UInt16)2); b.Write((UInt16)2); b.Write(pixels.ToArray()); }));
		}

		// Scaleform DefineExternalImage2: id (32), format, width, height, export name, file name
		var name = Encoding.ASCII.GetBytes(externalTexture);
		Tag(1009, Body(b => { b.Write(4); b.Write((UInt16)0x13); b.Write((UInt16)64); b.Write((UInt16)64); b.Write((Byte)name.Length); b.Write(name); b.Write((Byte)name.Length); b.Write(name); }));

		Tag(56, Body(b => { b.Write((UInt16)1); b.Write((UInt16)3); b.Write(Encoding.ASCII.GetBytes("Logo\0")); }));
		Tag(43, Encoding.ASCII.GetBytes("Intro\0"));

		// DefineEditText: id, bounds (5-bit size 0: one byte), flags HasText, variable, text
		Tag(37, Body(b => { b.Write((UInt16)5); b.Write((Byte)0); b.Write((Byte)0x80); b.Write((Byte)0x00); b.Write(Encoding.ASCII.GetBytes("Title\0<p>Hello &amp; welcome</p>\0")); }));

		Tag(1, Array.Empty<Byte>());
		Tag(0, Array.Empty<Byte>());

		// Header: frame rectangle 0..6400 × 0..4800 twips (15-bit fields), 30 fps, 1 frame
		using var body = new MemoryStream();
		var rect = new BitWriter();
		rect.Write(15, 5); rect.Write(0, 15); rect.Write(6400, 15); rect.Write(0, 15); rect.Write(4800, 15);
		body.Write(rect.ToArray());
		body.Write(new Byte[] { 0, 30, 1, 0 });
		body.Write(tags.ToArray());

		var payload = body.ToArray();
		using var file = new MemoryStream();
		file.Write(Encoding.ASCII.GetBytes(compressed ? "CFX" : "GFX"));
		file.WriteByte(10);
		file.Write(BitConverter.GetBytes(8 + payload.Length));
		if (compressed) { using var z = new ZLibStream(file, CompressionLevel.Fastest, true); z.Write(payload); }
		else file.Write(payload);
		return file.ToArray();
	}

	private sealed class BitWriter
	{
		private readonly List<Byte> _bytes = new();
		private Int32 _bit;

		public void Write(Int32 value, Int32 bits)
		{
			for (var i = bits - 1; i >= 0; i--)
			{
				if (this._bit % 8 == 0) this._bytes.Add(0);
				if ((value >> i & 1) != 0) this._bytes[^1] |= (Byte)(0x80 >> (this._bit % 8));
				this._bit++;
			}
		}

		public Byte[] ToArray() => this._bytes.ToArray();
	}
}
