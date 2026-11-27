using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using unforge;

namespace unp4k.fs
{
	/// <summary>
	/// Persists the lengths of generated files across mounts, so directory listings don't have to regenerate content.
	/// The cache file is keyed on the source file's identity, the DataForge output settings, and the unforge build,
	/// so a patched game file, changed settings, or a new converter all start from an empty cache.
	/// </summary>
	internal sealed class SizeCache
	{
		private const Int32 FormatVersion = 2;

		private readonly ConcurrentDictionary<String, Int64> _sizes = new(StringComparer.OrdinalIgnoreCase);
		private readonly String _cacheFile;
		private readonly String _stalePattern;
		private readonly Object _saveLock = new();
		private Int32 _dirty;

		private SizeCache(String cacheFile, String stalePattern = null)
		{
			this._cacheFile = cacheFile;
			this._stalePattern = stalePattern;
		}

		public Int32 Count => this._sizes.Count;

		/// <summary>
		/// Set once every generated file has been indexed. Files missing from a complete cache are known not to be
		/// converted, so only converted lengths need storing.
		/// </summary>
		public Boolean Complete
		{
			get => Volatile.Read(ref this._complete) != 0;
			set
			{
				if (Interlocked.Exchange(ref this._complete, value ? 1 : 0) != (value ? 1 : 0)) Volatile.Write(ref this._dirty, 1);
			}
		}

		private Int32 _complete;

		public static SizeCache Open(String sourcePath)
		{
			var (cacheFile, stalePattern) = GetCacheFile(sourcePath);
			var cache = new SizeCache(cacheFile, stalePattern);
			cache.Load();
			return cache;
		}

		/// <summary>An in-memory cache that never touches disk.</summary>
		public static SizeCache InMemory() => new SizeCache(null);

		public Boolean TryGet(String path, out Int64 length) => this._sizes.TryGetValue(path, out length);

		public void Set(String path, Int64 length)
		{
			this._sizes[path] = length;
			Volatile.Write(ref this._dirty, 1);
		}

		public void Save()
		{
			if (this._cacheFile == null || Interlocked.Exchange(ref this._dirty, 0) == 0) return;

			lock (this._saveLock)
			{
				try
				{
					Directory.CreateDirectory(Path.GetDirectoryName(this._cacheFile));

					var tempFile = this._cacheFile + ".tmp";

					using (var writer = new BinaryWriter(File.Create(tempFile), Encoding.UTF8))
					{
						var snapshot = this._sizes.ToArray();

						writer.Write(FormatVersion);
						writer.Write(this.Complete);
						writer.Write(snapshot.Length);

						foreach (var (path, length) in snapshot)
						{
							writer.Write(path);
							writer.Write(length);
						}
					}

					File.Move(tempFile, this._cacheFile, overwrite: true);
					this.DeleteStaleCaches();
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					Volatile.Write(ref this._dirty, 1);
					Console.Error.WriteLine($"Unable to save size cache {this._cacheFile}: {ex.Message}");
				}
			}
		}

		/// <summary>
		/// Removes caches for the same source file made under other settings or unforge builds, which would
		/// otherwise accumulate with every update. Only the most recently saved cache per source file is kept.
		/// </summary>
		private void DeleteStaleCaches()
		{
			foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(this._cacheFile), this._stalePattern))
			{
				if (file == this._cacheFile) continue;

				try { File.Delete(file); }
				catch (IOException) { }
			}
		}

		private void Load()
		{
			if (this._cacheFile == null || !File.Exists(this._cacheFile)) return;

			try
			{
				using var reader = new BinaryReader(File.OpenRead(this._cacheFile), Encoding.UTF8);

				if (reader.ReadInt32() != FormatVersion) return;

				var complete = reader.ReadBoolean();
				var count = reader.ReadInt32();

				for (var i = 0; i < count; i++)
				{
					var path = reader.ReadString();
					this._sizes[path] = reader.ReadInt64();
				}

				this._complete = complete ? 1 : 0;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException)
			{
				// A truncated or unreadable cache is just a cold cache
				this._sizes.Clear();
			}
		}

		/// <summary>
		/// The cache file is "&lt;name&gt;.&lt;source path hash&gt;.&lt;settings hash&gt;.bin", so caches for the same source
		/// (and only that source; LIVE and PTU both have a Data.p4k) share the stale-cache pattern.
		/// </summary>
		private static (String CacheFile, String StalePattern) GetCacheFile(String sourcePath)
		{
			var info = new FileInfo(sourcePath);

			var key = String.Join("|",
				info.FullName,
				info.Length,
				info.LastWriteTimeUtc.Ticks,
				DataForge.MaxReferenceDepth,
				DataForge.MaxPointerDepth,
				DataForge.MaxNodes,
				typeof(DataForge).Assembly.ManifestModule.ModuleVersionId);

			var sourceHash = Hash(info.FullName, 12);
			var prefix = $"{info.Name}.{sourceHash}.";

			return (Path.Combine(GetCacheRoot(), "sizes", $"{prefix}{Hash(key, 32)}.bin"), $"{prefix}*.bin");
		}

		private static String Hash(String value, Int32 length)
		{
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..length].ToLowerInvariant();
		}

		private static String GetCacheRoot()
		{
			if (OperatingSystem.IsMacOS())
				return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "unp4k");

			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "unp4k", "cache");
		}
	}
}
