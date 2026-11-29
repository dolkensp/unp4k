using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace unp4k.archive.Vfs
{
	public abstract class VfsNode
	{
		public abstract String Name { get; }

		public VfsFolder? Parent { get; }

		protected VfsNode(VfsFolder? parent)
		{
			this.Parent = parent;
		}

		/// <summary>
		/// Path from the root, using '/' separators. The root's path is its name.
		/// </summary>
		public String FullPath => this.Parent == null ? this.Name : this.Parent.FullPath + "/" + this.Name;

		/// <summary>
		/// Path below the root (empty for the root itself)
		/// </summary>
		public String RelativePath => this.Parent == null ? String.Empty : (this.Parent.Parent == null ? this.Name : this.Parent.RelativePath + "/" + this.Name);

		public override String ToString() => this.FullPath;
	}

	public abstract class VfsFolder : VfsNode
	{
		protected VfsFolder(VfsFolder? parent) : base(parent) { }

		/// <summary>
		/// Sub-folders, sorted by name. Built on first use.
		/// </summary>
		public abstract IReadOnlyList<VfsFolder> Folders { get; }

		/// <summary>
		/// Files, sorted by name. Built on first use.
		/// </summary>
		public abstract IReadOnlyList<VfsFile> Files { get; }

		/// <summary>
		/// Cheap check for whether the folder has sub-folders, without building them
		/// </summary>
		public virtual Boolean HasFolders => this.Folders.Count > 0;

		/// <summary>
		/// Number of files, without building them
		/// </summary>
		public virtual Int32 FileCount => this.Files.Count;

		/// <summary>
		/// Files in this folder that can be opened as folders (.dcb, nested archives)
		/// </summary>
		public virtual IEnumerable<VfsFile> Containers => this.Files.Where(f => f.IsContainer);

		/// <summary>
		/// The container file this folder is the mounted contents of, if any
		/// </summary>
		public VfsFile? MountedFrom { get; init; }

		public VfsFolder? FindFolder(String name) => this.Folders.FirstOrDefault(f => String.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

		public VfsFile? FindFile(String name) => this.Files.FirstOrDefault(f => String.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// Resolves a '/' or '\' separated path below this folder, mounting containers (such as a
		/// .dcb) on the way. Returns the folder or file it names, or null.
		/// </summary>
		public async Task<VfsNode?> ResolveAsync(String path, CancellationToken cancellationToken = default)
		{
			VfsNode current = this;

			foreach (var segment in path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
			{
				if (current is VfsFile containerFile)
				{
					if (!containerFile.IsContainer) return null;
					current = await containerFile.MountAsync(cancellationToken).ConfigureAwait(false);
				}

				var folder = (VfsFolder)current;
				current = (VfsNode?)folder.FindFolder(segment) ?? folder.FindFile(segment)!;

				if (current == null) return null;
			}

			return current;
		}
	}

	public abstract class VfsFile : VfsNode
	{
		private Task<VfsFolder>? _mount;

		protected VfsFile(VfsFolder? parent) : base(parent) { }

		public String Extension => Path.GetExtension(this.Name);

		/// <summary>
		/// Decoded size in bytes, or -1 when it is only known once generated (DataForge records)
		/// </summary>
		public abstract Int64 Size { get; }

		/// <summary>
		/// Stored size in the archive, if it differs from <see cref="Size"/>
		/// </summary>
		public virtual Int64? CompressedSize => null;

		public virtual DateTime? Modified => null;

		/// <summary>
		/// Short description of how the file is stored (compression, encryption, record count)
		/// </summary>
		public virtual String Details => String.Empty;

		/// <summary>
		/// Opens the decoded contents. The stream may not be seekable.
		/// </summary>
		public abstract Stream Open();

		/// <summary>
		/// Whether the file can be opened as a folder (a .dcb or a nested archive)
		/// </summary>
		public virtual Boolean IsContainer => false;

		/// <summary>
		/// Whether decoding is off for this file: it is presented exactly as stored
		/// </summary>
		public virtual Boolean IsRaw => false;

		/// <summary>
		/// Whether the contents are already mounted
		/// </summary>
		public Boolean IsMounted => this._mount?.IsCompletedSuccessfully == true;

		/// <summary>
		/// Opens a container file as a folder. Mounting runs once; later calls get the same folder.
		/// Cancelling stops waiting, not the mount: it is shared by every caller, so one caller giving
		/// up does not fail it for the others (and the next call finds it done).
		/// </summary>
		public Task<VfsFolder> MountAsync(CancellationToken cancellationToken = default)
		{
			if (!this.IsContainer) throw new InvalidOperationException($"{this.Name} is not a container");

			Task<VfsFolder> mount;
			lock (this)
			{
				// Retry after a failed mount
				if (this._mount == null || this._mount.IsFaulted || this._mount.IsCanceled)
				{
					this._mount = Task.Run(() => this.Mount(CancellationToken.None));
				}

				mount = this._mount;
			}

			return cancellationToken.CanBeCanceled ? mount.WaitAsync(cancellationToken) : mount;
		}

		protected virtual VfsFolder Mount(CancellationToken cancellationToken) => throw new NotSupportedException();

		/// <summary>
		/// Reads the whole file into memory, up to <paramref name="maxBytes"/>
		/// </summary>
		public Byte[] ReadAllBytes(Int64 maxBytes = Int32.MaxValue)
		{
			using var stream = this.Open();
			var capacity = this.Size >= 0 ? (Int32)Math.Min(this.Size, maxBytes) : 0;
			using var buffer = new MemoryStream(capacity);
			var chunk = new Byte[81920];

			while (buffer.Length < maxBytes)
			{
				var read = stream.Read(chunk, 0, (Int32)Math.Min(chunk.Length, maxBytes - buffer.Length));
				if (read == 0) break;
				buffer.Write(chunk, 0, read);
			}

			return buffer.ToArray();
		}
	}
}
