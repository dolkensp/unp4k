using System;
using System.IO;

namespace unp4k.archive
{
	/// <summary>
	/// An entry's decoded contents with random access, from <see cref="DecodedCache"/>
	/// </summary>
	public interface IDecodedContent : IDisposable
	{
		Int64 Length { get; }

		/// <summary>
		/// The cache file behind it
		/// </summary>
		String Path { get; }

		/// <summary>
		/// A new seekable, read-only stream (one per thread)
		/// </summary>
		Stream CreateStream();
	}

	/// <summary>
	/// A decoded file read through a memory map: reads run at memory speed from file-backed pages,
	/// which the OS can drop under memory pressure
	/// </summary>
	public sealed class MappedDecodedFile : IDecodedContent
	{
		private readonly MemoryRegion _region;

		public Int64 Length => this._region.Length;
		public String Path { get; }

		private MappedDecodedFile(String path, MemoryRegion region)
		{
			this.Path = path;
			this._region = region;
		}

		/// <summary>
		/// Opens a decoded file, or returns null if it is missing or not <paramref name="expectedLength"/> long
		/// </summary>
		public static MappedDecodedFile? TryOpen(String path, Int64 expectedLength)
		{
			try
			{
				if (!File.Exists(path) || new FileInfo(path).Length != expectedLength) return null;
				return new MappedDecodedFile(path, MemoryRegion.MapFile(path));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return null;
			}
		}

		public Stream CreateStream() => this._region.OpenStream(0, this._region.Length);

		public void Dispose() => this._region.Dispose();
	}
}
