using System;
using System.Buffers;

namespace unp4k.archive
{
	/// <summary>
	/// Shared byte buffers that stay small: arrays over 16 MB are not kept after use (the shared
	/// ArrayPool would hold on to them, keeping hundreds of MB alive after a large read)
	/// </summary>
	internal static class Buffers
	{
		public const Int32 MaxPooled = 16 << 20;

		private static readonly ArrayPool<Byte> Pool = ArrayPool<Byte>.Create(MaxPooled, 4 * Environment.ProcessorCount);

		public static Byte[] Rent(Int32 length) => Pool.Rent(length);

		public static void Return(Byte[] buffer) => Pool.Return(buffer);
	}
}
