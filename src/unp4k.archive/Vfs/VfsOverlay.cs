using System;
using System.Collections.Generic;
using System.Linq;

namespace unp4k.archive.Vfs
{
	/// <summary>
	/// Two folder trees shown as one: the game reads Data.p4k's Data folder and the game database
	/// (Game2.dcb) as a single file system whose paths overlap (libs/foundry/records/… is in both),
	/// so the database's folders and records are blended into Data. Folders with the same name are
	/// merged; a file in both comes from the primary tree. Files are the trees' own (their
	/// <see cref="VfsNode.Parent"/> is their real folder); folders are overlay folders so the path
	/// from the root stays in the overlay.
	/// </summary>
	public sealed class OverlayFolder : VfsFolder
	{
		private IReadOnlyList<VfsFolder>? _folders;
		private IReadOnlyList<VfsFile>? _files;
		private readonly IReadOnlyDictionary<String, VfsFolder>? _mounts;

		/// <summary>
		/// The folder from the main tree (the archive), if it has one here
		/// </summary>
		public VfsFolder? Primary { get; }

		/// <summary>
		/// The folder from the blended-in tree (the game database), if it has one here
		/// </summary>
		public VfsFolder? Secondary { get; }

		/// <summary>
		/// Only in the blended-in tree (the game database)
		/// </summary>
		public Boolean IsSecondaryOnly => this.Primary == null;

		/// <summary>
		/// In both trees
		/// </summary>
		public Boolean IsMerged => this.Primary != null && this.Secondary != null;

		public override String Name => this.Primary?.Name ?? this.Secondary!.Name;

		private OverlayFolder(VfsFolder? parent, VfsFolder? primary, VfsFolder? secondary, IReadOnlyDictionary<String, VfsFolder>? mounts) : base(parent)
		{
			this.Primary = primary;
			this.Secondary = secondary;
			this._mounts = mounts;
		}

		/// <summary>
		/// The root of a blended tree: <paramref name="root"/>, with each folder in
		/// <paramref name="mounts"/> (a path below the root, such as "Data") blended into the folder at
		/// that path
		/// </summary>
		public static OverlayFolder Create(VfsFolder root, IReadOnlyDictionary<String, VfsFolder> mounts) => new(null, root, null, Normalise(mounts));

		private static IReadOnlyDictionary<String, VfsFolder> Normalise(IReadOnlyDictionary<String, VfsFolder> mounts) =>
			mounts.ToDictionary(m => m.Key.Replace('\\', '/').Trim('/'), m => m.Value, StringComparer.OrdinalIgnoreCase);

		public override IReadOnlyList<VfsFolder> Folders => this._folders ??= this.BuildFolders();

		public override IReadOnlyList<VfsFile> Files => this._files ??= this.BuildFiles();

		public override Boolean HasFolders => (this.Primary?.HasFolders ?? false) || (this.Secondary?.HasFolders ?? false);

		public override Int32 FileCount => this._files?.Count ?? (this.Primary?.FileCount ?? 0) + (this.Secondary?.FileCount ?? 0);

		private IReadOnlyList<VfsFolder> BuildFolders()
		{
			var byName = new Dictionary<String, (VfsFolder? Primary, VfsFolder? Secondary)>(StringComparer.OrdinalIgnoreCase);

			if (this.Primary != null) foreach (var folder in this.Primary.Folders) byName[folder.Name] = (folder, null);
			if (this.Secondary != null)
			{
				foreach (var folder in this.Secondary.Folders)
				{
					byName[folder.Name] = byName.TryGetValue(folder.Name, out var existing) ? (existing.Primary, folder) : (null, folder);
				}
			}

			// A tree blended in at a child of this folder
			var here = this.OverlayPath;
			if (this._mounts != null)
			{
				foreach (var (path, mounted) in this._mounts)
				{
					var slash = path.LastIndexOf('/');
					var parent = slash < 0 ? String.Empty : path.Substring(0, slash);
					var name = slash < 0 ? path : path.Substring(slash + 1);
					if (!String.Equals(parent, here, StringComparison.OrdinalIgnoreCase)) continue;

					byName[name] = byName.TryGetValue(name, out var existing) ? (existing.Primary, mounted) : (null, mounted);
				}
			}

			return byName.Values
				.Select(pair => (VfsFolder)new OverlayFolder(this, pair.Primary, pair.Secondary, this._mounts) { })
				.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
				.ToArray();
		}

		private IReadOnlyList<VfsFile> BuildFiles()
		{
			if (this.Secondary == null) return this.Primary?.Files ?? Array.Empty<VfsFile>();
			if (this.Primary == null) return this.Secondary.Files;

			var names = new HashSet<String>(this.Primary.Files.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
			return this.Primary.Files.Concat(this.Secondary.Files.Where(f => !names.Contains(f.Name)))
				.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
				.ToArray();
		}

		/// <summary>
		/// This folder's path below the overlay root ("" for the root)
		/// </summary>
		private String OverlayPath => this.Parent is OverlayFolder parent ? (parent.Parent == null ? this.Name : parent.OverlayPath + "/" + this.Name) : String.Empty;

		/// <summary>
		/// The overlay folder showing a real folder of either tree (to go to it in the blended view)
		/// </summary>
		public OverlayFolder? Find(VfsFolder folder)
		{
			if (folder is OverlayFolder overlay) return overlay;

			// The real folder's path below its tree's root, then below the mount point for the blended tree
			String? path = null;
			if (this._mounts != null)
			{
				foreach (var (mount, mounted) in this._mounts)
				{
					if (IsBelow(folder, mounted, out var relative)) { path = relative.Length == 0 ? mount : mount + "/" + relative; break; }
				}
			}

			if (path == null && this.Primary != null && IsBelow(folder, this.Primary, out var below)) path = below;
			if (path == null) return null;

			OverlayFolder current = this;
			foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
			{
				if (current.FindFolder(segment) is not OverlayFolder next) return null;
				current = next;
			}

			return current;
		}

		private static Boolean IsBelow(VfsFolder folder, VfsFolder root, out String relative)
		{
			var segments = new List<String>();
			for (var f = folder; f != null; f = f.Parent)
			{
				if (f == root)
				{
					segments.Reverse();
					relative = String.Join("/", segments);
					return true;
				}

				segments.Add(f.Name);
			}

			relative = String.Empty;
			return false;
		}
	}
}
