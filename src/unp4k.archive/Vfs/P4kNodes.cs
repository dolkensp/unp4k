using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using unforge;

namespace unp4k.archive.Vfs
{
	public sealed class P4kFolder : VfsFolder
	{
		private readonly String _name;
		private IReadOnlyList<VfsFolder>? _folders;
		private IReadOnlyList<VfsFile>? _files;

		public P4kArchive Archive { get; }
		public P4kDirectory Directory { get; }

		public override String Name => this._name;

		/// <summary>
		/// Opens a .p4k/.zip file from disk through a memory map
		/// </summary>
		public static P4kFolder OpenFile(String path)
		{
			var archive = P4kArchive.Open(path);
			return CreateRoot(archive, Path.GetFileName(path), null, null);
		}

		internal static P4kFolder CreateRoot(P4kArchive archive, String name, VfsFolder? parent, VfsFile? mountedFrom)
		{
			var root = new P4kFolder(archive, archive.Root, name, parent) { MountedFrom = mountedFrom };
			archive.Root.Tag = root;
			return root;
		}

		private P4kFolder(P4kArchive archive, P4kDirectory directory, String name, VfsFolder? parent) : base(parent)
		{
			this.Archive = archive;
			this.Directory = directory;
			this._name = name;
		}

		/// <summary>
		/// Whether <see cref="Files"/> has been built (lets callers avoid building it)
		/// </summary>
		public Boolean HasBuiltFiles => this._files != null;

		public override Boolean HasFolders => this.Directory.Directories.Count > 0;

		/// <summary>
		/// Finds containers by the extension of each entry's name, without building the file list
		/// </summary>
		public override IEnumerable<VfsFile> Containers
		{
			get
			{
				if (!this.Archive.Options.Decode) yield break;

				foreach (var index in this.Directory.FileIndexes)
				{
					if (ContainerKinds.IsContainerName(this.Archive.GetNameBytes(index))) yield return this.GetFile(index);
				}
			}
		}
		public override Int32 FileCount => this.Directory.FileIndexes.Count;

		public override IReadOnlyList<VfsFolder> Folders => this._folders ??= this.Directory.Directories
			.Select(d => (VfsFolder)(d.Tag as P4kFolder ?? (P4kFolder)(d.Tag = new P4kFolder(this.Archive, d, d.Name, this))))
			.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
			.ToArray();

		public override IReadOnlyList<VfsFile> Files => this._files ??= this.Directory.FileIndexes
			.Select(i => (VfsFile)this.GetFile(i))
			.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
			.ToArray();

		/// <summary>
		/// The wrapper for one of this folder's entries, without building the whole file list
		/// </summary>
		internal P4kFile GetFile(Int32 index) => this.Archive.Files.GetOrAdd(index, i => new P4kFile(this.Archive, i, this));

		/// <summary>
		/// The wrapper for a directory of this folder's archive, creating wrappers up from the root
		/// </summary>
		internal static P4kFolder ForDirectory(P4kDirectory directory)
		{
			if (directory.Tag is P4kFolder folder) return folder;

			var parent = ForDirectory(directory.Parent!);
			_ = parent.Folders;
			return (P4kFolder)directory.Tag!;
		}
	}

	public sealed class P4kFile : VfsFile
	{
		private readonly P4kEntry _entry;
		private readonly String _name;

		public P4kArchive Archive { get; }
		public Int32 Index => this._entry.Index;
		public P4kEntry Entry => this._entry;

		internal P4kFile(P4kArchive archive, Int32 index, VfsFolder parent) : base(parent)
		{
			this.Archive = archive;
			this._entry = archive.GetEntry(index);

			var fullName = archive.GetName(index);
			var separator = fullName.LastIndexOfAny(new[] { '/', '\\' });
			this._name = separator < 0 ? fullName : fullName.Substring(separator + 1);
		}

		public override String Name => this._name;
		public override Int64 Size => this._entry.Size;
		public override Int64? CompressedSize => this._entry.CompressedSize;
		public override DateTime? Modified => this._entry.Modified;
		public override String Details => this._entry.IsEncrypted ? this._entry.MethodName + ", encrypted" : this._entry.MethodName;

		public override Stream Open() => this.Archive.Open(this._entry);

		/// <summary>
		/// Containers are only opened as folders while decoding is on
		/// </summary>
		public override Boolean IsContainer => this.Archive.Options.Decode && ContainerKinds.Get(this.Name) != ContainerKind.None;

		public override Boolean IsRaw => !this.Archive.Options.Decode;

		/// <summary>
		/// Whether opening this container had to build its decoded cache (the slow first open)
		/// </summary>
		public Boolean BuiltCache { get; private set; }

		protected override VfsFolder Mount(CancellationToken cancellationToken)
		{
			switch (ContainerKinds.Get(this.Name))
			{
				case ContainerKind.DataForge:
					// DataForge needs random access: a stored entry is read from the map directly; a
					// compressed one through the decoded cache (no full decoded copy kept)
					Stream stream;

					if (this.Entry.Method == P4kArchive.MethodStored && !this.Entry.IsEncrypted)
					{
						stream = this.Archive.Open(this.Entry);
					}
					else
					{
						var cache = DecodedCache.Open(this.Archive, this.Index, out var built, cancellationToken);
						this.Archive.Own(cache);
						this.BuiltCache = built;
						stream = cache.CreateStream();
					}

					var dataForge = new DataForge(stream);
					this.Archive.Own(dataForge);
					return DataForgeFolder.CreateRoot(dataForge, this.Name, this.Parent, this);

				case ContainerKind.Archive:
					// Archives are read in place, so they need contiguous memory
					var region = this.Archive.OpenRegion(this.Index, cancellationToken);
					var nested = new P4kArchive(region) { Options = this.Archive.Options };
					this.Archive.Own(nested);
					return P4kFolder.CreateRoot(nested, this.Name, this.Parent, this);

				default:
					throw new NotSupportedException();
			}
		}
	}

	public enum ContainerKind { None, DataForge, Archive }

	public static class ContainerKinds
	{
		/// <summary>
		/// Whether a name (UTF-8 bytes) ends in a container extension, ignoring ASCII case
		/// </summary>
		public static Boolean IsContainerName(ReadOnlySpan<Byte> name) =>
			EndsWith(name, ".dcb"u8) || EndsWith(name, ".p4k"u8) || EndsWith(name, ".pak"u8) || EndsWith(name, ".zip"u8) || EndsWith(name, ".socpak"u8);

		private static Boolean EndsWith(ReadOnlySpan<Byte> name, ReadOnlySpan<Byte> suffix) =>
			name.Length >= suffix.Length && System.Text.Ascii.EqualsIgnoreCase(name.Slice(name.Length - suffix.Length), suffix);

		public static ContainerKind Get(String name) => Path.GetExtension(name).ToLowerInvariant() switch
		{
			".dcb" => ContainerKind.DataForge,
			".p4k" or ".pak" or ".zip" or ".socpak" => ContainerKind.Archive,
			_ => ContainerKind.None,
		};
	}
}
