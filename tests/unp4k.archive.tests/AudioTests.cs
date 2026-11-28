using System.Buffers.Binary;
using unp4k.archive.Audio;
using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

public sealed class AudioTests
{
	[Fact]
	public void DecodesPcmAndWritesWav()
	{
		var wem = AudioBuilder.PcmWem();
		Assert.Equal(ContentKind.Audio, ContentInspector.Detect("x.wem", wem.AsSpan(0, 16)));

		var clip = WwiseAudio.Decode(wem);
		Assert.Equal(2, clip.Channels);
		Assert.Equal(48000, clip.SampleRate);
		Assert.Equal(4800, clip.Frames);
		Assert.Equal(0.1, clip.Duration.TotalSeconds, 3);

		var peaks = clip.Peaks(10);
		Assert.All(peaks, p => Assert.True(p.Max > 0.4f && p.Min < -0.4f));

		// The WAV reads back the same
		Assert.Equal(clip.Frames, WwiseAudio.Decode(clip.ToWav()).Frames);
	}

	[Fact]
	public void ReadsSoundbanksAndTheirMedia()
	{
		var media = AudioBuilder.PcmWem(frames: 960);
		var bank = WwiseAudio.ReadBank(AudioBuilder.Bank(media));

		Assert.Equal(154u, bank.Version);
		Assert.Equal(3, bank.HierarchyObjects);
		var entry = Assert.Single(bank.Media);
		Assert.Equal(12345u, entry.Id);
		Assert.Equal(media, AudioBuilder.Bank(media).AsSpan(entry.Offset, entry.Size).ToArray());
		Assert.Equal(ContentKind.Audio, ContentInspector.Detect("x.bnk", AudioBuilder.Bank(media).AsSpan(0, 16)));
	}

	/// <summary>
	/// Wwise Vorbis from the game (UNP4K_LARGE_ARCHIVE: a Data.p4k): rebuilt to Ogg and decoded to
	/// exactly the sample count the file gives
	/// </summary>
	[Fact]
	public void DecodesWwiseVorbisFromTheGame()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var root = P4kFolder.OpenFile(path);
		try
		{
			var archive = ((P4kFolder)root).Archive;
			var wems = Enumerable.Range(0, archive.Count).Where(i => archive.GetName(i).EndsWith(".wem", StringComparison.OrdinalIgnoreCase)).Take(20).ToList();
			Assert.NotEmpty(wems);

			foreach (var i in wems)
			{
				var wem = ((VfsFile)root.ResolveAsync(archive.GetName(i)).Result!).ReadAllBytes();
				Assert.True(WwiseVorbis.IsWwiseVorbis(wem));

				var ogg = WwiseVorbis.ToOgg(wem, out var info);
				Assert.True(ogg.AsSpan().StartsWith("OggS"u8));

				var clip = WwiseAudio.DecodeOgg(ogg);
				Assert.Equal(info.SampleCount, clip.Frames);
				Assert.Equal(info.Channels, clip.Channels);
			}
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}
}
