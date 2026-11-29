using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace unp4k.archive.Audio
{
	/// <summary>
	/// Decoded audio: interleaved samples in [-1, 1]
	/// </summary>
	public sealed record AudioClip(Int32 Channels, Int32 SampleRate, Single[] Samples)
	{
		public Int32 Frames => this.Channels == 0 ? 0 : this.Samples.Length / this.Channels;
		public TimeSpan Duration => TimeSpan.FromSeconds(this.SampleRate == 0 ? 0 : this.Frames / (Double)this.SampleRate);

		/// <summary>
		/// 16-bit PCM WAV
		/// </summary>
		public Byte[] ToWav() => this.ToWav(0);

		/// <summary>
		/// 16-bit PCM WAV of the clip from <paramref name="fromFrame"/> to the end (to play from a point)
		/// </summary>
		public Byte[] ToWav(Int32 fromFrame)
		{
			var skip = Math.Clamp(fromFrame, 0, this.Frames) * this.Channels;
			var samples = this.Samples.AsSpan(skip);
			var dataBytes = samples.Length * 2;
			var wav = new Byte[44 + dataBytes];
			var w = wav.AsSpan();

			"RIFF"u8.CopyTo(w);
			BinaryPrimitives.WriteInt32LittleEndian(w.Slice(4), 36 + dataBytes);
			"WAVEfmt "u8.CopyTo(w.Slice(8));
			BinaryPrimitives.WriteInt32LittleEndian(w.Slice(16), 16);
			BinaryPrimitives.WriteInt16LittleEndian(w.Slice(20), 1); // PCM
			BinaryPrimitives.WriteInt16LittleEndian(w.Slice(22), (Int16)this.Channels);
			BinaryPrimitives.WriteInt32LittleEndian(w.Slice(24), this.SampleRate);
			BinaryPrimitives.WriteInt32LittleEndian(w.Slice(28), this.SampleRate * this.Channels * 2);
			BinaryPrimitives.WriteInt16LittleEndian(w.Slice(32), (Int16)(this.Channels * 2));
			BinaryPrimitives.WriteInt16LittleEndian(w.Slice(34), 16);
			"data"u8.CopyTo(w.Slice(36));
			BinaryPrimitives.WriteInt32LittleEndian(w.Slice(40), dataBytes);

			for (var i = 0; i < samples.Length; i++)
			{
				BinaryPrimitives.WriteInt16LittleEndian(w.Slice(44 + i * 2), (Int16)Math.Clamp(MathF.Round(samples[i] * 32767), -32768, 32767));
			}

			return wav;
		}

		/// <summary>
		/// Peak levels for a waveform: for each of <paramref name="columns"/>, the minimum and maximum
		/// over all channels
		/// </summary>
		public (Single Min, Single Max)[] Peaks(Int32 columns)
		{
			var peaks = new (Single, Single)[Math.Max(1, columns)];
			if (this.Frames == 0) return peaks;

			for (var c = 0; c < peaks.Length; c++)
			{
				var from = (Int64)this.Frames * c / peaks.Length * this.Channels;
				var to = Math.Max(from + this.Channels, (Int64)this.Frames * (c + 1) / peaks.Length * this.Channels);
				Single min = 0, max = 0;
				for (var i = from; i < to && i < this.Samples.Length; i++) { min = Math.Min(min, this.Samples[i]); max = Math.Max(max, this.Samples[i]); }
				peaks[c] = (min, max);
			}

			return peaks;
		}
	}

	/// <summary>
	/// Wwise audio: .wem media (Wwise Vorbis, or PCM) and .bnk soundbanks
	/// </summary>
	public static class WwiseAudio
	{
		/// <summary>
		/// Decodes a .wem (Wwise Vorbis through Ogg Vorbis, or plain PCM)
		/// </summary>
		public static AudioClip Decode(ReadOnlySpan<Byte> wem)
		{
			if (WwiseVorbis.IsWwiseVorbis(wem)) return DecodeOgg(WwiseVorbis.ToOgg(wem));
			if (Pcm(wem) is { } pcm) return pcm;

			throw new NotSupportedException("Not Wwise Vorbis or PCM audio");
		}

		public static AudioClip DecodeOgg(Byte[] ogg)
		{
			using var reader = new NVorbis.VorbisReader(new MemoryStream(ogg), closeOnDispose: true);
			var channels = reader.Channels;

			// At most an hour of audio, so a malformed stream cannot run away
			var limit = (Int64)reader.SampleRate * 3600 * channels;
			var samples = new Single[(Int32)Math.Clamp(reader.TotalSamples * channels, channels * 4096L, limit)];
			var count = 0;
			var buffer = new Single[channels * 4096];

			while (count < limit)
			{
				var read = reader.ReadSamples(buffer, 0, buffer.Length);
				if (read <= 0) break;

				if (count + read > samples.Length) Array.Resize(ref samples, (Int32)Math.Min(limit, Math.Max(samples.Length * 2L, count + read)));
				buffer.AsSpan(0, Math.Min(read, samples.Length - count)).CopyTo(samples.AsSpan(count));
				count += Math.Min(read, samples.Length - count);
			}

			Array.Resize(ref samples, count);
			return new AudioClip(channels, reader.SampleRate, samples);
		}

		/// <summary>
		/// 16-bit PCM in a RIFF (codec 1 or 0xFFFE)
		/// </summary>
		private static AudioClip? Pcm(ReadOnlySpan<Byte> data)
		{
			if (data.Length < 12 || !data.StartsWith("RIFF"u8)) return null;

			Int32 channels = 0, rate = 0, bits = 0;
			for (var offset = 12; offset + 8 <= data.Length;)
			{
				var size = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4));
				if (size < 0) return null;

				if (data.Slice(offset).StartsWith("fmt "u8))
				{
					var codec = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + 8));
					if (codec is not (1 or 0xFFFE)) return null;
					channels = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + 10));
					rate = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 12));
					bits = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + 22));
				}
				else if (data.Slice(offset).StartsWith("data"u8) && channels > 0 && bits == 16)
				{
					var pcm = data.Slice(offset + 8, Math.Min(size, data.Length - offset - 8));
					var samples = new Single[pcm.Length / 2];
					for (var i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i * 2)) / 32768f;
					return new AudioClip(channels, rate, samples);
				}

				offset += 8 + size + (size & 1);
			}

			return null;
		}

		/// <summary>
		/// Media embedded in a soundbank: its id (the .wem name) and where it is in the file
		/// </summary>
		public sealed record BankMedia(UInt32 Id, Int32 Offset, Int32 Size);

		public sealed record SoundBank(UInt32 Version, UInt32 Id, IReadOnlyList<BankMedia> Media, IReadOnlyDictionary<String, Int32> Sections, Int32 HierarchyObjects);

		/// <summary>
		/// A .bnk's sections: BKHD (version, id), DIDX (media index: id, offset, size), DATA (the
		/// media), HIRC (events, sounds and the rest of the mixing hierarchy)
		/// </summary>
		public static SoundBank ReadBank(ReadOnlySpan<Byte> data)
		{
			UInt32 version = 0, id = 0;
			var media = new List<BankMedia>();
			var sections = new Dictionary<String, Int32>();
			Int32 dataOffset = -1, hierarchy = 0;

			for (var offset = 0; offset + 8 <= data.Length;)
			{
				var name = Encoding.ASCII.GetString(data.Slice(offset, 4));
				var size = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4));
				if (size < 0 || offset + 8L + size > data.Length) break;

				var body = data.Slice(offset + 8, size);
				sections[name] = size;

				switch (name)
				{
					case "BKHD" when size >= 8:
						version = BinaryPrimitives.ReadUInt32LittleEndian(body);
						id = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4));
						break;

					case "DIDX":
						for (var i = 0; i + 12 <= size; i += 12)
						{
							media.Add(new BankMedia(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(i)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(i + 4)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(i + 8))));
						}

						break;

					case "DATA":
						dataOffset = offset + 8;
						break;

					case "HIRC" when size >= 4:
						hierarchy = BinaryPrimitives.ReadInt32LittleEndian(body);
						break;
				}

				offset += 8 + size;
			}

			// Media offsets are relative to DATA
			var placed = dataOffset < 0 ? new List<BankMedia>() : media.ConvertAll(m => m with { Offset = dataOffset + m.Offset });
			return new SoundBank(version, id, placed, sections, hierarchy);
		}
	}
}
