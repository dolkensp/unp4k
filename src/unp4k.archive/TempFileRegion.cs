using System;
using System.IO;
using System.Threading;

namespace unp4k.archive
{
	/// <summary>
	/// Decompresses a stream to a temporary file and maps it, so large compressed entries (such as a
	/// .dcb inside a .p4k) get random access without being held in memory.
	/// </summary>
	internal static class TempFileRegion
	{
		public static String Directory { get; } = Path.Combine(Path.GetTempPath(), "unp4k");

		public static MemoryRegion Create(Stream source, CancellationToken cancellationToken)
		{
			System.IO.Directory.CreateDirectory(Directory);

			var path = Path.Combine(Directory, Path.GetRandomFileName());

			try
			{
				using (source)
				using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
				{
					source.CopyToAsync(file, 1 << 20, cancellationToken).GetAwaiter().GetResult();
				}

				return MemoryRegion.MapFile(path, deleteOnDispose: true);
			}
			catch
			{
				MemoryRegion.TryDelete(path);
				throw;
			}
		}
	}
}
