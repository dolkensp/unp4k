using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace unp4k.archive
{
	public enum DecodedCacheMode
	{
		/// <summary>
		/// Keep the decoded entry as a file and memory-map it: fastest to open and read, uses the
		/// entry's full decoded size on disk (354 MB for Game2.dcb)
		/// </summary>
		Mapped,

		/// <summary>
		/// Keep it as independent zstd chunks (about a tenth of the size) read through a small chunk
		/// cache: least disk, slower first open (it re-compresses) and reads
		/// </summary>
		Compact,
	}

	/// <summary>
	/// Random access to large compressed entries (such as Game.dcb, a single 354 MB zstd frame that
	/// must be decoded as a whole). The first open decodes the entry into a cache file; later opens
	/// use it directly. Caches are named by the SHA-256 of the entry's stored bytes, so a patched
	/// archive never reuses a stale one, and are written under a temporary name then renamed.
	/// </summary>
	public static class DecodedCache
	{
		/// <summary>
		/// Where cache files go (per user). Shared with unp4k.fs.
		/// </summary>
		public static String Directory { get; set; } = System.IO.Path.Combine(DefaultRoot(), "decoded");

		public static DecodedCacheMode Mode { get; set; } = DecodedCacheMode.Mapped;

		/// <summary>
		/// For <see cref="DecodedCacheMode.Compact"/>: decoded data kept in memory per open file
		/// </summary>
		public static Int64 MemoryPerFile { get; set; } = 32 << 20;

		public static String DefaultRoot()
		{
			if (OperatingSystem.IsMacOS()) return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "unp4k");

			var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
			if (OperatingSystem.IsLinux()) return System.IO.Path.Combine(String.IsNullOrEmpty(xdg) ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache") : xdg, "unp4k");

			return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "unp4k", "cache");
		}

		/// <summary>
		/// Opens an entry's decoded contents for random access, building the cache first if needed
		/// </summary>
		/// <param name="built">Set to whether this call had to build the cache</param>
		public static IDecodedContent Open(P4kArchive archive, Int32 index, out Boolean built, CancellationToken cancellationToken = default)
		{
			var entry = archive.GetEntry(index);
			var stem = StemFor(archive, entry);
			var mode = Mode;
			var path = stem + (mode == DecodedCacheMode.Mapped ? ".raw" : ".szc");

			var existing = TryOpen(mode, path, entry.Size);

			if (existing != null)
			{
				built = false;
				Touch(path);
				return existing;
			}

			System.IO.Directory.CreateDirectory(Directory);

			if (mode == DecodedCacheMode.Mapped)
			{
				// Decode straight into the mapped cache file
				var temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
				var copy = entry;

				try
				{
					MemoryRegion.WriteFile(temporary, entry.Size, (pointer, length) => DecodeInto(archive, copy, pointer, length, cancellationToken));
					File.Move(temporary, path, overwrite: true);
				}
				catch
				{
					MemoryRegion.TryDelete(temporary);
					throw;
				}
			}
			else
			{
				// Decode once into anonymous memory, write the chunked cache, release the memory
				using var decoded = DecodeToMemory(archive, entry, cancellationToken);
				SeekableZstdFile.Write(path, decoded, cancellationToken: cancellationToken);
			}

			built = true;
			return TryOpen(mode, path, entry.Size) ?? throw new IOException($"Could not open the cache just written at {path}");
		}

		public static IDecodedContent Open(P4kArchive archive, Int32 index, CancellationToken cancellationToken = default) => Open(archive, index, out _, cancellationToken);

		private static IDecodedContent? TryOpen(DecodedCacheMode mode, String path, Int64 length) => mode == DecodedCacheMode.Mapped
			? MappedDecodedFile.TryOpen(path, length)
			: SeekableZstdFile.TryOpen(path, length, MemoryPerFile);

		/// <summary>
		/// The entry decoded into anonymous memory (pageable, outside the .NET heap)
		/// </summary>
		public static unsafe MemoryRegion DecodeToMemory(P4kArchive archive, in P4kEntry entry, CancellationToken cancellationToken = default)
		{
			var copy = entry;
			return MemoryRegion.CreateAnonymous(entry.Size, (pointer, length) => DecodeInto(archive, copy, pointer, length, cancellationToken));
		}

		private static unsafe void DecodeInto(P4kArchive archive, P4kEntry entry, IntPtr pointer, Int64 length, CancellationToken cancellationToken)
		{
			if (length <= Int32.MaxValue)
			{
				var written = archive.Read(entry, new Span<Byte>((Byte*)pointer, (Int32)length));
				if (written != length) throw new InvalidDataException($"Entry {entry.Index} decoded to {written:N0} bytes, expected {length:N0}");
				return;
			}

			// Over 2 GB: stream into the mapping
			using var source = archive.Open(entry);
			using var target = new UnmanagedMemoryStream((Byte*)pointer, length, length, FileAccess.Write);
			source.CopyToAsync(target, 1 << 20, cancellationToken).GetAwaiter().GetResult();
		}

		private static String StemFor(P4kArchive archive, in P4kEntry entry)
		{
			var recorded = archive.GetStoredSha256(entry.Index);
			String name;

			if (!recorded.IsEmpty)
			{
				name = Convert.ToHexStringLower(recorded);
			}
			else
			{
				// Ordinary zips have no recorded hash; hash the stored bytes instead
				Span<Byte> computed = stackalloc Byte[32];
				SHA256.HashData(archive.GetStoredBytes(entry), computed);
				name = Convert.ToHexStringLower(computed);
			}

			return System.IO.Path.Combine(Directory, name);
		}

		private static void Touch(String path)
		{
			try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}

		/// <summary>
		/// Deletes every cache file, returning the bytes freed
		/// </summary>
		public static Int64 Clear()
		{
			if (!System.IO.Directory.Exists(Directory)) return 0;

			Int64 freed = 0;

			foreach (var file in System.IO.Directory.EnumerateFiles(Directory))
			{
				try
				{
					var length = new FileInfo(file).Length;
					File.Delete(file);
					freed += length;
				}
				catch (IOException) { }
				catch (UnauthorizedAccessException) { }
			}

			return freed;
		}
	}
}
