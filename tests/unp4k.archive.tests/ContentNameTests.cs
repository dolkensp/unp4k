using unforge;
using unp4k.archive.Content;

namespace unp4k.archive.tests;

public sealed class ContentNameTests
{
	/// <summary>
	/// CryXML can name elements "0", "1"… (Libs/CIGAudio/CIGAudioData.bin); the DOM accepts that
	/// but an XmlWriter does not, so such names are made readable as for DataForge
	/// </summary>
	[Theory]
	[InlineData("0", "_0")]
	[InlineData("12", "_12")]
	[InlineData("Genmod Seeds", "Genmod_Seeds")]
	[InlineData("objects", "objects")]
	public void MakesInvalidXmlNamesReadable(String name, String expected) => Assert.Equal(expected, DataForgeElement.ElementName(name));

	[Fact]
	public void UnpacksCharacterHeadFiles()
	{
		var payload = Enumerable.Range(0, 1800).Select(i => (Byte)(i % 7)).ToArray();
		using var zstd = new ZstdSharp.Compressor();
		var frame = zstd.Wrap(payload).ToArray();

		// "BB", two unknown fields, the sizes, the frame, then 0xDEADBEEF fill to 4 KB
		var file = new Byte[4096];
		for (var i = 16 + frame.Length; i + 4 <= file.Length; i += 4) BitConverter.TryWriteBytes(file.AsSpan(i), 0xDEADBEEFu);
		file[0] = (Byte)'B'; file[1] = (Byte)'B';
		BitConverter.TryWriteBytes(file.AsSpan(8), frame.Length);
		BitConverter.TryWriteBytes(file.AsSpan(12), payload.Length);
		frame.CopyTo(file, 16);

		Assert.Equal(payload, CharacterHeadFile.Unpack(file));
		Assert.Null(CharacterHeadFile.Unpack(new Byte[4096]));
	}
}
