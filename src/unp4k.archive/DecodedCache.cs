using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace unp4k.archive
{
	/// <summary>
	/// Random access to large compressed entries (such as Game.dcb) without a full decoded copy.
	/// The first open decodes the entry once into anonymous memory, writes it as a
	/// <see cref="SeekableZstdFile"/> (independent chunks, about a tenth of the decoded size),
	/// releases the memory and reads from the cache. Later opens use the cache directly. Caches
	/// are named by the SHA-256 of the entry's stored bytes, so a patched archive never reuses a
	/// stale one.
	/// </summary>
	public static class DecodedCache
	{
		/// <summary>
		/// Where cache files go (per user). Shared with unp4k.fs.
		/// </summary>
		public static String Directory { get; set; } = System.IO.Path.Combine(DefaultRoot(), "decoded");

		/// <summary>
		/// Decoded data kept in memory per open file, shared by its streams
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
		/// Opens an entry's decoded contents for random access through the cache, building the
		/// cache first if needed
		/// </summary>
		/// <param name="built">Set to whether this call had to build the cache</param>
		public static SeekableZstdFile Open(P4kArchive archive, Int32 index, out Boolean built, CancellationToken cancellationToken = default)
		{
			var entry = archive.GetEntry(index);
			var path = PathFor(archive, entry);

			var existing = SeekableZstdFile.TryOpen(path, entry.Size, MemoryPerFile);

			if (existing != null)
			{
				built = false;
				Touch(path);
				return existing;
			}

			// Decode once into anonymous memory (needed: a single zstd frame may refer back across the
			// whole entry), write the chunked cache, and release the memory straight away
			using (var decoded = DecodeToMemory(archive, entry, cancellationToken))
			{
				SeekableZstdFile.Write(path, decoded, cancellationToken: cancellationToken);
			}

			built = true;
			return SeekableZstdFile.TryOpen(path, entry.Size, MemoryPerFile) ?? throw new IOException($"Could not open the cache just written at {path}");
		}

		public static SeekableZstdFile Open(P4kArchive archive, Int32 index, CancellationToken cancellationToken = default) => Open(archive, index, out _, cancellationToken);

		/// <summary>
		/// The entry decoded into anonymous memory (pageable, outside the .NET heap)
		/// </summary>
		public static unsafe MemoryRegion DecodeToMemory(P4kArchive archive, in P4kEntry entry, CancellationToken cancellationToken = default)
		{
			var copy = entry;

			return MemoryRegion.CreateAnonymous(entry.Size, (pointer, length) =>
			{
				if (length <= Int32.MaxValue)
				{
					var written = archive.Read(copy, new Span<Byte>((Byte*)pointer, (Int32)length));
					if (written != length) throw new InvalidDataException($"Entry {copy.Index} decoded to {written:N0} bytes, expected {length:N0}");
					return;
				}

				// Over 2 GB: stream into the mapping
				using var source = archive.Open(copy);
				using var target = new UnmanagedMemoryStream((Byte*)pointer, length, length, FileAccess.Write);
				source.CopyToAsync(target, 1 << 20, cancellationToken).GetAwaiter().GetResult();
			});
		}

		private static String PathFor(P4kArchive archive, in P4kEntry entry)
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

			return System.IO.Path.Combine(Directory, name + ".szc");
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
