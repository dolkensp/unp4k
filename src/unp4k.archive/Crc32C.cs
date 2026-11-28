using System;
using System.Buffers.Binary;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace unp4k.archive
{
	/// <summary>
	/// CRC-32C (Castagnoli), which is what a .p4k's CRC field holds (of the decoded data, not the
	/// standard zip CRC-32). Uses the CPU's CRC instructions on x64 (SSE4.2) and ARM64, with a
	/// table fallback.
	/// </summary>
	public static class Crc32C
	{
		private const UInt32 Polynomial = 0x82F63B78; // reflected

		private static readonly UInt32[] Table = BuildTable();

		private static UInt32[] BuildTable()
		{
			var table = new UInt32[256];

			for (UInt32 n = 0; n < 256; n++)
			{
				var c = n;
				for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? Polynomial ^ (c >> 1) : c >> 1;
				table[n] = c;
			}

			return table;
		}

		public static UInt32 Compute(ReadOnlySpan<Byte> data) => ~Append(~0u, data);

		/// <summary>
		/// Continues a running CRC (start with ~0u and invert the result)
		/// </summary>
		public static UInt32 Append(UInt32 crc, ReadOnlySpan<Byte> data)
		{
			if (Crc32.Arm64.IsSupported)
			{
				while (data.Length >= 8)
				{
					crc = Crc32.Arm64.ComputeCrc32C(crc, BinaryPrimitives.ReadUInt64LittleEndian(data));
					data = data.Slice(8);
				}

				foreach (var b in data) crc = Crc32.ComputeCrc32C(crc, b);
				return crc;
			}

			if (Sse42.X64.IsSupported)
			{
				UInt64 wide = crc;

				while (data.Length >= 8)
				{
					wide = Sse42.X64.Crc32(wide, BinaryPrimitives.ReadUInt64LittleEndian(data));
					data = data.Slice(8);
				}

				crc = (UInt32)wide;
				foreach (var b in data) crc = Sse42.Crc32(crc, b);
				return crc;
			}

			if (Sse42.IsSupported)
			{
				while (data.Length >= 4)
				{
					crc = Sse42.Crc32(crc, BinaryPrimitives.ReadUInt32LittleEndian(data));
					data = data.Slice(4);
				}

				foreach (var b in data) crc = Sse42.Crc32(crc, b);
				return crc;
			}

			foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
			return crc;
		}
	}
}
