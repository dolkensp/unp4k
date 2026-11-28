using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace unp4k.archive
{
	public sealed partial class P4kArchive
	{
		private readonly DirectoryTable _directories;

		public P4kDirectory Root => this._directories.Directories[0];

		/// <summary>
		/// The directory at a '/' or '\' separated path (case-insensitive), or null
		/// </summary>
		public P4kDirectory? FindDirectory(String path)
		{
			var bytes = Encoding.UTF8.GetBytes(path.Trim('/', '\\'));
			var index = this._directories.Find(bytes);
			return index < 0 ? null : this._directories.Directories[index];
		}

		/// <summary>
		/// The directory holding an entry (no allocation)
		/// </summary>
		public P4kDirectory GetDirectory(Int32 index)
		{
			var folder = FolderOf(this.GetNameBytes(index));
			return this._directories.Directories[this._directories.Find(folder)];
		}

		/// <summary>
		/// The folder part of an entry name (without the trailing separator)
		/// </summary>
		private static ReadOnlySpan<Byte> FolderOf(ReadOnlySpan<Byte> name)
		{
			var separator = name.LastIndexOfAny((Byte)'/', (Byte)'\\');
			return separator < 0 ? ReadOnlySpan<Byte>.Empty : name.Slice(0, separator);
		}

		/// <summary>
		/// The folder tree. Folders are found by hashing the folder part of each entry name straight
		/// from the memory map (case-insensitive, '\' and '/' alike), so building it allocates only per
		/// folder, never per entry. Folder contents are stored as two flat index arrays.
		/// </summary>
		private sealed class DirectoryTable
		{
			private readonly P4kArchive _archive;

			// Per folder: parent, name, and where its full path can be read (a prefix of an entry name)
			private Int32[] _parent = new Int32[1024];
			private Int32[] _keyEntry = new Int32[1024];
			private Int32[] _keyLength = new Int32[1024];
			private String[] _names = new String[1024];
			private Int32 _count;

			// Open addressing: slot holds folder index + 1 (0 = empty)
			private Int32[] _slots = new Int32[2048];
			private UInt32[] _hashes = new UInt32[1024];

			public P4kDirectory[] Directories { get; }

			public DirectoryTable(P4kArchive archive)
			{
				this._archive = archive;

				// Folder 0 is the root
				this.Add(-1, -1, 0, String.Empty, 0);

				var entryCount = archive.Count;
				var entryFolder = new Int32[entryCount];

				// Consecutive entries often share a folder; skip the lookup when they do
				var lastFolder = 0;
				var lastEntry = -1;
				var lastLength = 0;

				for (var index = 0; index < entryCount; index++)
				{
					var name = archive.GetNameBytes(index);
					var separator = name.LastIndexOfAny((Byte)'/', (Byte)'\\');

					// Names ending in a separator are folder entries: make sure the folder exists
					if (separator == name.Length - 1)
					{
						this.GetOrAdd(name.Slice(0, separator), index);
						entryFolder[index] = -1;
						continue;
					}

					var folder = separator < 0 ? ReadOnlySpan<Byte>.Empty : name.Slice(0, separator);

					if (lastEntry >= 0 && folder.Length == lastLength && folder.SequenceEqual(archive.GetNameBytes(lastEntry).Slice(0, lastLength)))
					{
						entryFolder[index] = lastFolder;
						continue;
					}

					lastFolder = entryFolder[index] = this.GetOrAdd(folder, index);
					lastEntry = index;
					lastLength = folder.Length;
				}

				this.Directories = this.Build(entryFolder);
			}

			/// <summary>
			/// Index of the folder with this path, or -1
			/// </summary>
			public Int32 Find(ReadOnlySpan<Byte> path)
			{
				if (path.IsEmpty) return 0;

				var hash = Hash(path);
				var mask = this._slots.Length - 1;

				for (var slot = (Int32)hash & mask; ; slot = (slot + 1) & mask)
				{
					var value = this._slots[slot];
					if (value == 0) return -1;

					var folder = value - 1;
					if (this._hashes[folder] == hash && this.KeyEquals(folder, path)) return folder;
				}
			}

			private Int32 GetOrAdd(ReadOnlySpan<Byte> path, Int32 entry)
			{
				var existing = this.Find(path);
				if (existing >= 0) return existing;

				// Make sure the parent exists first
				var separator = path.LastIndexOfAny((Byte)'/', (Byte)'\\');
				var parent = separator < 0 ? 0 : this.GetOrAdd(path.Slice(0, separator), entry);
				var name = Encoding.UTF8.GetString(path.Slice(separator + 1));

				return this.Add(parent, entry, path.Length, name, Hash(path));
			}

			private Int32 Add(Int32 parent, Int32 keyEntry, Int32 keyLength, String name, UInt32 hash)
			{
				var folder = this._count++;

				if (folder == this._parent.Length)
				{
					var size = folder * 2;
					Array.Resize(ref this._parent, size);
					Array.Resize(ref this._keyEntry, size);
					Array.Resize(ref this._keyLength, size);
					Array.Resize(ref this._names, size);
					Array.Resize(ref this._hashes, size);
				}

				this._parent[folder] = parent;
				this._keyEntry[folder] = keyEntry;
				this._keyLength[folder] = keyLength;
				this._names[folder] = name;
				this._hashes[folder] = hash;

				if (folder == 0) return folder;

				// Keep the table at most half full
				if (this._count * 2 > this._slots.Length) this.Rehash();
				else this.Insert(folder);

				return folder;
			}

			private void Insert(Int32 folder)
			{
				var mask = this._slots.Length - 1;
				var slot = (Int32)this._hashes[folder] & mask;

				while (this._slots[slot] != 0) slot = (slot + 1) & mask;

				this._slots[slot] = folder + 1;
			}

			private void Rehash()
			{
				this._slots = new Int32[this._slots.Length * 2];
				for (var folder = 1; folder < this._count; folder++) this.Insert(folder);
			}

			private Boolean KeyEquals(Int32 folder, ReadOnlySpan<Byte> path)
			{
				if (this._keyLength[folder] != path.Length) return false;

				var key = this._archive.GetNameBytes(this._keyEntry[folder]).Slice(0, path.Length);

				// Vectorised; paths in one archive normally use the same separator
				if (Ascii.EqualsIgnoreCase(key, path)) return true;

				// Different separators (or non-ASCII bytes): compare slowly
				for (var i = 0; i < path.Length; i++)
				{
					if (Normalise(key[i]) != Normalise(path[i])) return false;
				}

				return true;
			}

			/// <summary>
			/// Hash of the path ignoring ASCII case and treating '\' as '/': normalised into a stack
			/// buffer with vectorised operations, then hashed in bulk
			/// </summary>
			[SkipLocalsInit]
			private static UInt32 Hash(ReadOnlySpan<Byte> path)
			{
				Span<Byte> buffer = path.Length <= 512 ? stackalloc Byte[path.Length] : new Byte[path.Length];

				if (Ascii.ToLower(path, buffer, out _) == System.Buffers.OperationStatus.Done)
				{
					buffer.Replace((Byte)'\\', (Byte)'/');
				}
				else
				{
					// ToLower stops at the first non-ASCII byte; normalise the whole path one byte at a time
					for (var i = 0; i < path.Length; i++) buffer[i] = Normalise(path[i]);
				}

				return (UInt32)System.IO.Hashing.XxHash3.HashToUInt64(buffer);
			}

			private static Byte Normalise(Byte b) => b == (Byte)'\\' ? (Byte)'/' : b >= (Byte)'A' && b <= (Byte)'Z' ? (Byte)(b | 0x20) : b;

			/// <summary>
			/// Builds the folder objects, with children and files as views over two flat arrays
			/// </summary>
			private P4kDirectory[] Build(Int32[] entryFolder)
			{
				var count = this._count;

				// Files per folder, in entry order
				var fileStart = new Int32[count + 1];
				foreach (var folder in entryFolder) if (folder >= 0) fileStart[folder + 1]++;
				for (var i = 0; i < count; i++) fileStart[i + 1] += fileStart[i];

				var files = new Int32[fileStart[count]];
				var fill = (Int32[])fileStart.Clone();
				for (var entry = 0; entry < entryFolder.Length; entry++) if (entryFolder[entry] >= 0) files[fill[entryFolder[entry]]++] = entry;

				// Children per folder
				var childStart = new Int32[count + 1];
				for (var folder = 1; folder < count; folder++) childStart[this._parent[folder] + 1]++;
				for (var i = 0; i < count; i++) childStart[i + 1] += childStart[i];

				var children = new P4kDirectory[Math.Max(0, count - 1)];
				var directories = new P4kDirectory[count];

				for (var folder = 0; folder < count; folder++)
				{
					var parent = folder == 0 ? null : directories[this._parent[folder]];
					directories[folder] = new P4kDirectory(this._names[folder], parent,
						new ArraySegment<P4kDirectory>(children, childStart[folder], childStart[folder + 1] - childStart[folder]),
						new ArraySegment<Int32>(files, fileStart[folder], fileStart[folder + 1] - fileStart[folder]));
				}

				var childFill = (Int32[])childStart.Clone();
				for (var folder = 1; folder < count; folder++) children[childFill[this._parent[folder]]++] = directories[folder];

				// Keep only what lookups need (trimmed to size); the rest was build-time only
				Array.Resize(ref this._keyEntry, count);
				Array.Resize(ref this._keyLength, count);
				Array.Resize(ref this._hashes, count);
				this._parent = Array.Empty<Int32>();
				this._names = Array.Empty<String>();

				return directories;
			}
		}
	}

	public sealed class P4kDirectory
	{
		public String Name { get; }
		public P4kDirectory? Parent { get; }

		/// <summary>
		/// Sub-folders, in the order they first appear in the archive
		/// </summary>
		public IReadOnlyList<P4kDirectory> Directories { get; }

		/// <summary>
		/// Indexes of the files directly in this folder, in archive order
		/// </summary>
		public ArraySegment<Int32> FileIndexes { get; }

		/// <summary>
		/// Cached wrapper used by the virtual file system
		/// </summary>
		internal Object? Tag { get; set; }

		internal P4kDirectory(String name, P4kDirectory? parent, IReadOnlyList<P4kDirectory> directories, ArraySegment<Int32> fileIndexes)
		{
			this.Name = name;
			this.Parent = parent;
			this.Directories = directories;
			this.FileIndexes = fileIndexes;
		}

		public override String ToString() => this.Name;
	}
}
