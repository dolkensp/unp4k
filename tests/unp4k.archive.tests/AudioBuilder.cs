using unp4k.archive.Audio;

namespace unp4k.archive.tests;

/// <summary>
/// Sounds and soundbanks for tests
/// </summary>
public static class AudioBuilder
{
	/// <summary>
	/// A 16-bit PCM RIFF WAVE: a sine wave
	/// </summary>
	public static Byte[] PcmWem(Int32 frames = 4800, Int32 channels = 2, Int32 rate = 48000)
	{
		var samples = new Int16[frames * channels];
		for (var i = 0; i < frames; i++) for (var c = 0; c < channels; c++) samples[i * channels + c] = (Int16)(Math.Sin(i * 2 * Math.PI * 440 / rate) * 16000);

		var clip = new AudioClip(channels, rate, samples.Select(s => s / 32768f).ToArray());
		return clip.ToWav();
	}

	/// <summary>
	/// A soundbank: BKHD, DIDX (one entry), DATA (the media)
	/// </summary>
	public static Byte[] Bank(Byte[] media, UInt32 id = 12345)
	{
		using var stream = new MemoryStream();
		var w = new BinaryWriter(stream);
		w.Write("BKHD"u8); w.Write(8); w.Write(154u); w.Write(777u);
		w.Write("DIDX"u8); w.Write(12); w.Write(id); w.Write(0); w.Write(media.Length);
		w.Write("DATA"u8); w.Write(media.Length); w.Write(media);
		w.Write("HIRC"u8); w.Write(4); w.Write(3);
		return stream.ToArray();
	}
}
