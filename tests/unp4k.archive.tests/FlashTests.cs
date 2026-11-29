using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

public sealed class FlashTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-flash-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ReadsScaleformFiles(Boolean compressed)
	{
		var flash = FlashFile.Read(FlashBuilder.Gfx("../textures/red_diff", compressed));

		Assert.Equal(compressed ? "CFX" : "GFX", flash.Signature);
		Assert.Equal((320, 240, 30.0, 1), (flash.Width, flash.Height, flash.FrameRate, flash.FrameCount));
		Assert.StartsWith("Scaleform exporter 3.111", flash.Exporter);
		Assert.Equal((3, "Logo"), Assert.Single(flash.Exports));
		Assert.Equal("Intro", Assert.Single(flash.Labels));
		Assert.Equal("Title: Hello & welcome", Assert.Single(flash.Texts));

		// The lossless image, un-premultiplied: red, green, blue, half-transparent white
		var bitmap = flash.Images.Single(i => i.CharacterId == 3);
		Assert.Equal(new Byte[] { 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 128 }, bitmap.Rgba);

		var external = flash.Images.Single(i => i.CharacterId == 4);
		Assert.Equal("../textures/red_diff", external.ExternalFile);
		Assert.Contains("1 × Scaleform DefineExternalImage2", flash.Describe());
	}

	[Fact]
	public void FindsTheTexturesScaleformRefersTo()
	{
		var path = Path.Combine(this._directory, "Ui.p4k");
		IvoBuilder.CubeArchive().Add("Data/Objects/test/screens/menu.gfx", FlashBuilder.Gfx("../textures/red_diff")).Write(path);
		var root = P4kFolder.OpenFile(path);

		try
		{
			var gfx = (VfsFile)root.ResolveAsync("Data/Objects/test/screens/menu.gfx").Result!;
			Assert.Equal(ContentKind.Flash, ContentInspector.Detect(gfx));
			Assert.Equal("Data/Objects/test/textures/red_diff.dds", FlashFile.ResolveExternal(gfx, "../textures/red_diff")!.RelativePath);
			Assert.Null(FlashFile.ResolveExternal(gfx, "../textures/missing"));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}
}
