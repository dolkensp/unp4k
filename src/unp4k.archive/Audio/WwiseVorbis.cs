using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace unp4k.archive.Audio
{
	/// <summary>
	/// Converts Wwise Vorbis (.wem, codec 0xFFFF) to standard Ogg Vorbis. A port of ww2ogg
	/// (Copyright (c) 2002, Xiph.org Foundation; Copyright (c) 2009-2016, Adam Gashlin; BSD, see
	/// Audio/ww2ogg-LICENSE.txt), for the layouts Star Citizen uses: Wwise strips the Vorbis
	/// identification and comment headers, packs the setup header and replaces its codebooks with
	/// indexes into a shared library (aoTuV 6.03), and may drop the packet type and window bits
	/// from audio packets. All of that is rebuilt, bit for bit, into Ogg pages.
	/// </summary>
	public static class WwiseVorbis
	{
		private static readonly Lazy<CodebookLibrary> Codebooks = new(() =>
		{
			using var stream = typeof(WwiseVorbis).Assembly.GetManifestResourceStream("unp4k.archive.Audio.packed_codebooks_aoTuV_603.bin")
				?? throw new InvalidOperationException("The codebook library is missing");
			using var memory = new MemoryStream();
			stream.CopyTo(memory);
			return new CodebookLibrary(memory.ToArray());
		});

		public sealed record Info(Int32 Channels, Int32 SampleRate, Int32 SampleCount, Int32 LoopStart, Int32 LoopEnd);

		public static Boolean IsWwiseVorbis(ReadOnlySpan<Byte> data)
		{
			if (data.Length < 24 || !(data.StartsWith("RIFF"u8) || data.StartsWith("RIFX"u8)) || !data.Slice(8).StartsWith("WAVE"u8)) return false;

			var little = data.StartsWith("RIFF"u8);
			for (var offset = 12; offset + 10 <= data.Length;)
			{
				var size = (Int32)Read32(data.Slice(offset + 4), little);
				if (data.Slice(offset).StartsWith("fmt "u8)) return Read16(data.Slice(offset + 8), little) == 0xFFFF;
				if (size < 0) return false;
				offset += 8 + size;
			}

			return false;
		}

		/// <summary>
		/// The Ogg Vorbis stream for a Wwise Vorbis .wem
		/// </summary>
		public static Byte[] ToOgg(ReadOnlySpan<Byte> wem) => ToOgg(wem, out _);

		public static Byte[] ToOgg(ReadOnlySpan<Byte> wem, out Info info)
		{
			var file = new WemFile(wem);
			info = new Info(file.Channels, file.SampleRate, file.SampleCount, file.LoopStart, file.LoopEnd);

			using var output = new MemoryStream();
			var ogg = new OggWriter(output);
			var blockFlags = file.WriteHeaders(ogg, Codebooks.Value);
			file.WriteAudio(ogg, blockFlags);
			ogg.FlushPage();
			return output.ToArray();
		}

		internal static UInt32 Read32(ReadOnlySpan<Byte> data, Boolean little) => little ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);
		internal static UInt16 Read16(ReadOnlySpan<Byte> data, Boolean little) => little ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

		internal static Int32 ILog(UInt32 v)
		{
			var result = 0;
			while (v != 0) { result++; v >>= 1; }
			return result;
		}

		/// <summary>
		/// Tremor's lookup1_values: the number of values per dimension of a type 1 codebook
		/// </summary>
		internal static UInt32 QuantValues(UInt32 entries, UInt32 dimensions)
		{
			var bits = ILog(entries);
			var values = (Int64)(entries >> (Int32)((bits - 1) * (dimensions - 1) / dimensions));

			while (true)
			{
				UInt64 acc = 1, acc1 = 1;
				for (var i = 0; i < dimensions; i++) { acc *= (UInt64)values; acc1 *= (UInt64)(values + 1); }

				if (acc <= entries && acc1 > entries) return (UInt32)values;
				values += acc > entries ? -1 : 1;
			}
		}

		/// <summary>
		/// Reads bits least significant first, as Vorbis packs them
		/// </summary>
		internal sealed class BitReader
		{
			private readonly Byte[] _data;
			private Int32 _position;
			private Int32 _bit = 8;
			private Byte _current;

			public BitReader(Byte[] data, Int32 position) { this._data = data; this._position = position; }

			public Int64 TotalBits { get; private set; }

			public Boolean Bit()
			{
				if (this._bit == 8)
				{
					if (this._position >= this._data.Length) throw new InvalidDataException("Ran out of bits");
					this._current = this._data[this._position++];
					this._bit = 0;
				}

				this.TotalBits++;
				return (this._current >> this._bit++ & 1) != 0;
			}

			public UInt32 Read(Int32 bits)
			{
				UInt32 value = 0;
				for (var i = 0; i < bits; i++) if (this.Bit()) value |= 1u << i;
				return value;
			}
		}

		/// <summary>
		/// Writes bits least significant first into Ogg pages (one stream, serial 1)
		/// </summary>
		internal sealed class OggWriter
		{
			private const Int32 HeaderBytes = 27, MaxSegments = 255, SegmentSize = 255;

			private readonly Stream _output;
			private readonly Byte[] _payload = new Byte[SegmentSize * MaxSegments];
			private Int32 _payloadBytes;
			private Byte _bits;
			private Int32 _bitCount;
			private Boolean _first = true, _continued;
			private UInt32 _granule;
			private UInt32 _sequence;

			public OggWriter(Stream output) => this._output = output;

			public void Granule(UInt32 granule) => this._granule = granule;

			public void Write(UInt32 value, Int32 bits)
			{
				for (var i = 0; i < bits; i++) this.Bit((value >> i & 1) != 0);
			}

			public void Bit(Boolean bit)
			{
				if (bit) this._bits |= (Byte)(1 << this._bitCount);
				if (++this._bitCount == 8) this.FlushBits();
			}

			private void FlushBits()
			{
				if (this._bitCount == 0) return;
				if (this._payloadBytes == this._payload.Length) throw new InvalidDataException("Ran out of space in an Ogg packet");

				this._payload[this._payloadBytes++] = this._bits;
				this._bits = 0;
				this._bitCount = 0;
			}

			public void FlushPage(Boolean nextContinued = false, Boolean last = false)
			{
				if (this._payloadBytes != this._payload.Length) this.FlushBits();
				if (this._payloadBytes == 0) return;

				// Round up: a packet that fills whole segments ends with a 0 lacing value (except at the maximum)
				var segments = (this._payloadBytes + SegmentSize) / SegmentSize;
				if (segments == MaxSegments + 1) segments = MaxSegments;

				var page = new Byte[HeaderBytes + segments + this._payloadBytes];
				"OggS"u8.CopyTo(page);
				page[4] = 0;
				page[5] = (Byte)((this._continued ? 1 : 0) | (this._first ? 2 : 0) | (last ? 4 : 0));
				BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(6), this._granule);
				BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(10), this._granule == 0xFFFFFFFF ? 0xFFFFFFFF : 0);
				BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), 1);
				BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), this._sequence);
				page[26] = (Byte)segments;

				for (Int32 i = 0, left = this._payloadBytes; i < segments; i++)
				{
					page[HeaderBytes + i] = (Byte)(left >= SegmentSize ? SegmentSize : left);
					left -= Math.Min(left, SegmentSize);
				}

				this._payload.AsSpan(0, this._payloadBytes).CopyTo(page.AsSpan(HeaderBytes + segments));
				BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), OggCrc(page));
				this._output.Write(page);

				this._sequence++;
				this._first = false;
				this._continued = nextContinued;
				this._payloadBytes = 0;
			}

			private static readonly UInt32[] CrcTable = BuildCrcTable();

			private static UInt32[] BuildCrcTable()
			{
				var table = new UInt32[256];
				for (UInt32 i = 0; i < 256; i++)
				{
					var r = i << 24;
					for (var j = 0; j < 8; j++) r = (r & 0x80000000) != 0 ? r << 1 ^ 0x04C11DB7 : r << 1;
					table[i] = r;
				}

				return table;
			}

			private static UInt32 OggCrc(ReadOnlySpan<Byte> page)
			{
				UInt32 crc = 0;
				foreach (var b in page) crc = crc << 8 ^ CrcTable[(crc >> 24) ^ b];
				return crc;
			}
		}

		/// <summary>
		/// The packed codebooks Wwise refers to by index
		/// </summary>
		internal sealed class CodebookLibrary
		{
			private readonly Byte[] _data;
			private readonly Int32[] _offsets;

			public CodebookLibrary(Byte[] file)
			{
				var tableOffset = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(file.Length - 4));
				this._offsets = new Int32[(file.Length - tableOffset) / 4];
				for (var i = 0; i < this._offsets.Length; i++) this._offsets[i] = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(tableOffset + i * 4));
				this._data = file;
			}

			/// <summary>
			/// Writes codebook <paramref name="index"/> in full Vorbis form
			/// </summary>
			public void Rebuild(Int32 index, OggWriter output)
			{
				if (index < 0 || index >= this._offsets.Length - 1) throw new InvalidDataException($"Invalid codebook id {index}");

				var size = this._offsets[index + 1] - this._offsets[index];
				var book = this._data.AsSpan(this._offsets[index], size).ToArray();
				var reader = new BitReader(book, 0);
				Rebuild(reader, output);

				// Each packed codebook uses exactly its bytes (all bits of the last byte used gives one extra 0 byte)
				if (reader.TotalBits / 8 + 1 != size) throw new InvalidDataException($"Codebook {index} size mismatch");
			}

			/// <summary>
			/// A packed codebook (4-bit dimensions, 14-bit entries, short lengths) as a full one
			/// </summary>
			private static void Rebuild(BitReader input, OggWriter output)
			{
				var dimensions = input.Read(4);
				var entries = input.Read(14);
				output.Write(0x564342, 24); // "BCV"
				output.Write(dimensions, 16);
				output.Write(entries, 24);

				var ordered = input.Read(1);
				output.Write(ordered, 1);

				if (ordered != 0)
				{
					output.Write(input.Read(5), 5); // initial length

					UInt32 current = 0;
					while (current < entries)
					{
						var bits = ILog(entries - current);
						var number = input.Read(bits);
						output.Write(number, bits);
						current += number;
					}

					if (current > entries) throw new InvalidDataException("Codebook entry count out of range");
				}
				else
				{
					var lengthBits = (Int32)input.Read(3);
					var sparse = input.Read(1);
					if (lengthBits == 0 || lengthBits > 5) throw new InvalidDataException("Nonsense codeword length");

					output.Write(sparse, 1);

					for (var i = 0; i < entries; i++)
					{
						var present = true;
						if (sparse != 0)
						{
							var flag = input.Read(1);
							output.Write(flag, 1);
							present = flag != 0;
						}

						if (present) output.Write(input.Read(lengthBits), 5);
					}
				}

				// Lookup: 1 bit packed, 4 bits full
				var lookup = input.Read(1);
				output.Write(lookup, 4);

				if (lookup == 1)
				{
					output.Write(input.Read(32), 32); // minimum
					output.Write(input.Read(32), 32); // maximum
					var valueLength = input.Read(4);
					output.Write(valueLength, 4);
					output.Write(input.Read(1), 1); // sequence flag

					var values = QuantValues(entries, dimensions);
					for (var i = 0; i < values; i++) output.Write(input.Read((Int32)valueLength + 1), (Int32)valueLength + 1);
				}
			}
		}

		/// <summary>
		/// A Wwise RIFF: its chunks, the Vorbis settings in fmt/vorb, and the packets in data
		/// </summary>
		private sealed class WemFile
		{
			private readonly Byte[] _data;
			private readonly Boolean _little;
			private readonly Int32 _dataOffset, _dataSize;
			private readonly Int32 _setupOffset, _firstAudioOffset;
			private readonly Int32 _blocksize0, _blocksize1;
			private readonly Boolean _noGranule, _modPackets;
			private readonly Int32 _averageBytesPerSecond;

			public Int32 Channels { get; }
			public Int32 SampleRate { get; }
			public Int32 SampleCount { get; }
			public Int32 LoopStart { get; }
			public Int32 LoopEnd { get; }

			public WemFile(ReadOnlySpan<Byte> data)
			{
				this._data = data.ToArray();
				var d = this._data.AsSpan();

				if (d.Length < 12 || !d.Slice(8).StartsWith("WAVE"u8)) throw new InvalidDataException("Not a RIFF WAVE file");
				this._little = d.StartsWith("RIFF"u8);
				if (!this._little && !d.StartsWith("RIFX"u8)) throw new InvalidDataException("Missing RIFF");

				var riffSize = Math.Min(d.Length, (Int64)WwiseVorbis.Read32(d.Slice(4), this._little) + 8);
				Int32 fmtOffset = -1, fmtSize = -1, vorbOffset = -1, vorbSize = -1, smplOffset = -1;
				this._dataOffset = -1;

				for (var offset = 12; offset + 8 <= riffSize;)
				{
					var size = (Int32)WwiseVorbis.Read32(d.Slice(offset + 4), this._little);
					var type = Encoding.ASCII.GetString(d.Slice(offset, 4));

					switch (type)
					{
						case "fmt ": fmtOffset = offset + 8; fmtSize = size; break;
						case "vorb": vorbOffset = offset + 8; vorbSize = size; break;
						case "smpl": smplOffset = offset + 8; break;
						case "data": this._dataOffset = offset + 8; this._dataSize = size; break;
					}

					if (size < 0) break;
					offset += 8 + size;
				}

				if (fmtOffset < 0 || this._dataOffset < 0) throw new InvalidDataException("Expected fmt and data chunks");
				if (vorbOffset < 0 && fmtSize != 0x42) throw new InvalidDataException("Expected a 0x42 fmt when vorb is missing");
				if (vorbOffset >= 0 && fmtSize is not (0x28 or 0x18 or 0x12)) throw new InvalidDataException("Bad fmt size");

				// Modern files carry the vorb data inside fmt
				if (vorbOffset < 0) vorbOffset = fmtOffset + 0x18;

				if (this.R16(fmtOffset) != 0xFFFF) throw new InvalidDataException("Not Wwise Vorbis (codec is not 0xFFFF)");
				this.Channels = this.R16(fmtOffset + 2);
				this.SampleRate = (Int32)this.R32(fmtOffset + 4);
				this._averageBytesPerSecond = (Int32)this.R32(fmtOffset + 8);

				if (smplOffset >= 0 && this.R32(smplOffset + 0x1C) == 1)
				{
					this.LoopStart = (Int32)this.R32(smplOffset + 0x2C);
					this.LoopEnd = (Int32)this.R32(smplOffset + 0x30);
				}

				if (vorbSize is not (-1 or 0x2A or 0x32 or 0x34)) throw new NotSupportedException($"Unsupported Wwise Vorbis layout (vorb size 0x{vorbSize:X}); the old 8-byte packet format is not supported");

				this.SampleCount = (Int32)this.R32(vorbOffset);

				Int32 offsets;
				if (vorbSize is -1 or 0x2A)
				{
					this._noGranule = true;

					// Packets without type and window bits ("modified") are flagged here
					var modSignal = this.R32(vorbOffset + 4);
					this._modPackets = modSignal is not (0x4A or 0x4B or 0x69 or 0x70);
					offsets = vorbOffset + 0x10;
				}
				else
				{
					offsets = vorbOffset + 0x18;
				}

				this._setupOffset = (Int32)this.R32(offsets);
				this._firstAudioOffset = (Int32)this.R32(offsets + 4);

				var identity = vorbSize is -1 or 0x2A ? vorbOffset + 0x24 : vorbOffset + 0x2C;
				this._blocksize0 = this._data[identity + 4];
				this._blocksize1 = this._data[identity + 5];

				if (this.LoopEnd == 0 && this.LoopStart == 0) return;
				this.LoopEnd = this.LoopEnd == 0 ? this.SampleCount : this.LoopEnd + 1;
			}

			private UInt16 R16(Int32 at) => WwiseVorbis.Read16(this._data.AsSpan(at), this._little);
			private UInt32 R32(Int32 at) => WwiseVorbis.Read32(this._data.AsSpan(at), this._little);

			/// <summary>
			/// A packet header: 2-byte size (and 4-byte granule unless there is none)
			/// </summary>
			private (Int32 Payload, Int32 Size, UInt32 Granule, Int32 Next) Packet(Int32 offset)
			{
				var size = this.R16(offset);
				var granule = this._noGranule ? 0 : this.R32(offset + 2);
				var header = this._noGranule ? 2 : 6;
				return (offset + header, size, granule, offset + header + size);
			}

			private static void VorbisHeader(OggWriter output, Byte type)
			{
				output.Write(type, 8);
				foreach (var c in "vorbis"u8) output.Write(c, 8);
			}

			/// <summary>
			/// The identification, comment and setup headers; returns each mode's block flag
			/// </summary>
			public Boolean[] WriteHeaders(OggWriter output, CodebookLibrary codebooks)
			{
				// Identification
				VorbisHeader(output, 1);
				output.Write(0, 32); // version
				output.Write((UInt32)this.Channels, 8);
				output.Write((UInt32)this.SampleRate, 32);
				output.Write(0, 32); // maximum bitrate
				output.Write((UInt32)this._averageBytesPerSecond * 8, 32);
				output.Write(0, 32); // minimum bitrate
				output.Write((UInt32)this._blocksize0, 4);
				output.Write((UInt32)this._blocksize1, 4);
				output.Write(1, 1); // framing
				output.FlushPage();

				// Comment: vendor, and loop points if any
				VorbisHeader(output, 3);
				var vendor = Encoding.ASCII.GetBytes("converted from Audiokinetic Wwise by unp4k (ww2ogg)");
				output.Write((UInt32)vendor.Length, 32);
				foreach (var c in vendor) output.Write(c, 8);

				if (this.LoopStart == 0 && this.LoopEnd == 0)
				{
					output.Write(0, 32);
				}
				else
				{
					output.Write(2, 32);
					foreach (var comment in new[] { $"LoopStart={this.LoopStart}", $"LoopEnd={this.LoopEnd}" })
					{
						output.Write((UInt32)comment.Length, 32);
						foreach (var c in Encoding.ASCII.GetBytes(comment)) output.Write(c, 8);
					}
				}

				output.Write(1, 1);
				output.FlushPage();

				// Setup, rebuilt from Wwise's packed form
				VorbisHeader(output, 5);
				var setup = this.Packet(this._dataOffset + this._setupOffset);
				if (setup.Granule != 0) throw new InvalidDataException("Setup packet granule != 0");

				var input = new BitReader(this._data, setup.Payload);

				var codebookCount = input.Read(8) + 1;
				output.Write(codebookCount - 1, 8);
				for (var i = 0; i < codebookCount; i++) codebooks.Rebuild((Int32)input.Read(10), output);

				// Time domain transforms: one placeholder
				output.Write(0, 6);
				output.Write(0, 16);

				// Floors (always type 1)
				var floorCount = input.Read(6) + 1;
				output.Write(floorCount - 1, 6);

				for (var i = 0; i < floorCount; i++)
				{
					output.Write(1, 16);

					var partitions = (Int32)input.Read(5);
					output.Write((UInt32)partitions, 5);

					var classes = new UInt32[partitions];
					UInt32 maximumClass = 0;
					for (var j = 0; j < partitions; j++)
					{
						classes[j] = input.Read(4);
						output.Write(classes[j], 4);
						maximumClass = Math.Max(maximumClass, classes[j]);
					}

					var classDimensions = new UInt32[maximumClass + 1];
					for (var j = 0; j <= maximumClass; j++)
					{
						var dimensions = input.Read(3);
						output.Write(dimensions, 3);
						classDimensions[j] = dimensions + 1;

						var subclasses = input.Read(2);
						output.Write(subclasses, 2);

						if (subclasses != 0)
						{
							var masterbook = input.Read(8);
							output.Write(masterbook, 8);
							if (masterbook >= codebookCount) throw new InvalidDataException("Invalid floor1 masterbook");
						}

						for (var k = 0; k < 1 << (Int32)subclasses; k++)
						{
							var book = input.Read(8);
							output.Write(book, 8);
							if ((Int32)book - 1 >= 0 && book - 1 >= codebookCount) throw new InvalidDataException("Invalid floor1 subclass book");
						}
					}

					output.Write(input.Read(2), 2); // multiplier
					var rangeBits = (Int32)input.Read(4);
					output.Write((UInt32)rangeBits, 4);

					for (var j = 0; j < partitions; j++)
					{
						for (var k = 0; k < classDimensions[classes[j]]; k++) output.Write(input.Read(rangeBits), rangeBits);
					}
				}

				// Residues
				var residueCount = input.Read(6) + 1;
				output.Write(residueCount - 1, 6);

				for (var i = 0; i < residueCount; i++)
				{
					var type = input.Read(2);
					output.Write(type, 16);
					if (type > 2) throw new InvalidDataException("Invalid residue type");

					output.Write(input.Read(24), 24); // begin
					output.Write(input.Read(24), 24); // end
					output.Write(input.Read(24), 24); // partition size
					var classifications = input.Read(6) + 1;
					output.Write(classifications - 1, 6);
					var classbook = input.Read(8);
					output.Write(classbook, 8);
					if (classbook >= codebookCount) throw new InvalidDataException("Invalid residue classbook");

					var cascade = new UInt32[classifications];
					for (var j = 0; j < classifications; j++)
					{
						var low = input.Read(3);
						output.Write(low, 3);
						var flag = input.Read(1);
						output.Write(flag, 1);
						UInt32 high = 0;
						if (flag != 0) { high = input.Read(5); output.Write(high, 5); }
						cascade[j] = high * 8 + low;
					}

					for (var j = 0; j < classifications; j++)
					{
						for (var k = 0; k < 8; k++)
						{
							if ((cascade[j] & 1u << k) == 0) continue;
							var book = input.Read(8);
							output.Write(book, 8);
							if (book >= codebookCount) throw new InvalidDataException("Invalid residue book");
						}
					}
				}

				// Mappings (always type 0)
				var mappingCount = input.Read(6) + 1;
				output.Write(mappingCount - 1, 6);

				for (var i = 0; i < mappingCount; i++)
				{
					output.Write(0, 16);

					var submapsFlag = input.Read(1);
					output.Write(submapsFlag, 1);
					UInt32 submaps = 1;
					if (submapsFlag != 0)
					{
						submaps = input.Read(4) + 1;
						output.Write(submaps - 1, 4);
					}

					var squarePolar = input.Read(1);
					output.Write(squarePolar, 1);
					if (squarePolar != 0)
					{
						var steps = input.Read(8) + 1;
						output.Write(steps - 1, 8);
						var bits = ILog((UInt32)this.Channels - 1);

						for (var j = 0; j < steps; j++)
						{
							var magnitude = input.Read(bits);
							var angle = input.Read(bits);
							output.Write(magnitude, bits);
							output.Write(angle, bits);
							if (angle == magnitude || magnitude >= this.Channels || angle >= this.Channels) throw new InvalidDataException("Invalid coupling");
						}
					}

					var reserved = input.Read(2);
					output.Write(reserved, 2);
					if (reserved != 0) throw new InvalidDataException("Mapping reserved field nonzero");

					if (submaps > 1)
					{
						for (var j = 0; j < this.Channels; j++)
						{
							var mux = input.Read(4);
							output.Write(mux, 4);
							if (mux >= submaps) throw new InvalidDataException("mapping_mux >= submaps");
						}
					}

					for (var j = 0; j < submaps; j++)
					{
						output.Write(input.Read(8), 8); // time config
						var floor = input.Read(8);
						output.Write(floor, 8);
						if (floor >= floorCount) throw new InvalidDataException("Invalid floor mapping");
						var residue = input.Read(8);
						output.Write(residue, 8);
						if (residue >= residueCount) throw new InvalidDataException("Invalid residue mapping");
					}
				}

				// Modes
				var modeCount = input.Read(6) + 1;
				output.Write(modeCount - 1, 6);
				var blockFlags = new Boolean[modeCount];

				for (var i = 0; i < modeCount; i++)
				{
					var blockFlag = input.Read(1);
					output.Write(blockFlag, 1);
					blockFlags[i] = blockFlag != 0;

					output.Write(0, 16); // window type
					output.Write(0, 16); // transform type

					var mapping = input.Read(8);
					output.Write(mapping, 8);
					if (mapping >= mappingCount) throw new InvalidDataException("Invalid mode mapping");
				}

				output.Write(1, 1); // framing
				output.FlushPage();

				if ((input.TotalBits + 7) / 8 != setup.Size) throw new InvalidDataException("Did not read exactly the setup packet");
				if (setup.Next != this._dataOffset + this._firstAudioOffset) throw new InvalidDataException("The first audio packet does not follow the setup packet");

				return blockFlags;
			}

			/// <summary>
			/// The audio packets, each on its own page, with packet type and window bits restored
			/// </summary>
			public void WriteAudio(OggWriter output, Boolean[] blockFlags)
			{
				var modeBits = ILog((UInt32)blockFlags.Length - 1);
				var end = this._dataOffset + this._dataSize;
				var previousBlockFlag = false;

				// Granule positions (as revorb does; Wwise packets carry none): a packet yields
				// (previous block + this block) / 4 samples, the first none; the last page is clamped
				// to the sample count so the stream has its true length
				Int64 granule = 0;
				var previousBlock = -1;
				var blockSize0 = 1 << this._blocksize0;
				var blockSize1 = 1 << this._blocksize1;

				for (var offset = this._dataOffset + this._firstAudioOffset; offset < end;)
				{
					var headerSize = this._noGranule ? 2 : 6;
					if (offset + headerSize > end) throw new InvalidDataException("Packet header truncated");

					var packet = this.Packet(offset);
					if (packet.Payload + packet.Size > this._data.Length) throw new InvalidDataException("File truncated");

					// The mode (and so the block size) is in the first byte: after the packet type bit, unless Wwise dropped it
					var firstByte = new BitReader(this._data, packet.Payload);
					if (!this._modPackets) firstByte.Read(1);
					var packetMode = packet.Size > 0 ? firstByte.Read(modeBits) : 0;
					var block = packetMode < blockFlags.Length && blockFlags[packetMode] ? blockSize1 : blockSize0;

					if (previousBlock >= 0) granule += (previousBlock + block) / 4;
					previousBlock = block;

					var last = packet.Next >= end;
					var position = last && this.SampleCount > 0 ? this.SampleCount : Math.Min(granule, this.SampleCount > 0 ? this.SampleCount : Int64.MaxValue);
					output.Granule((UInt32)Math.Min(position, UInt32.MaxValue - 1));

					var start = 0;
					if (this._modPackets)
					{
						// Packet type 0 (audio), the mode number, and for long windows the previous and next window bits
						output.Write(0, 1);

						var first = new BitReader(this._data, packet.Payload);
						var mode = first.Read(modeBits);
						output.Write(mode, modeBits);
						var remainder = first.Read(8 - modeBits);

						if (mode >= blockFlags.Length) throw new InvalidDataException("Invalid mode in audio packet");

						if (blockFlags[mode])
						{
							var nextBlockFlag = false;
							if (packet.Next + headerSize <= end)
							{
								var next = this.Packet(packet.Next);
								if (next.Size > 0 && next.Payload < this._data.Length)
								{
									var nextMode = new BitReader(this._data, next.Payload).Read(modeBits);
									nextBlockFlag = nextMode < blockFlags.Length && blockFlags[nextMode];
								}
							}

							output.Write(previousBlockFlag ? 1u : 0u, 1);
							output.Write(nextBlockFlag ? 1u : 0u, 1);
						}

						previousBlockFlag = blockFlags[mode];
						output.Write(remainder, 8 - modeBits);
						start = 1;
					}

					for (var i = start; i < packet.Size; i++) output.Write(this._data[packet.Payload + i], 8);

					offset = packet.Next;
					output.FlushPage(false, offset == end);
				}
			}
		}
	}
}
