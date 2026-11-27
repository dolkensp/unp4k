using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using unforge;

namespace unp4k.archive.Vfs
{
	/// <summary>
	/// A folder of DataForge records. Each record path becomes a file whose contents are the
	/// record(s) as XML, generated when opened.
	/// </summary>
	public sealed class DataForgeFolder : VfsFolder
	{
		private readonly String _name;
		private readonly List<DataForgeFolder> _folders = new();
		private readonly List<String> _paths = new();
		private IReadOnlyList<VfsFolder>? _sortedFolders;
		private IReadOnlyList<VfsFile>? _files;

		public DataForge DataForge { get; }
		public override String Name => this._name;

		/// <summary>
		/// Opens a .dcb file from disk through a memory map
		/// </summary>
		public static DataForgeFolder OpenFile(String path) => CreateRoot(DataForge.Open(path), Path.GetFileName(path), null, null);

		internal static DataForgeFolder CreateRoot(DataForge dataForge, String name, VfsFolder? parent, VfsFile? mountedFrom)
		{
			var root = new DataForgeFolder(dataForge, name, parent) { MountedFrom = mountedFrom };
			var folders = new Dictionary<String, DataForgeFolder>(StringComparer.OrdinalIgnoreCase) { [String.Empty] = root };

			foreach (var path in dataForge.PathToRecordMap.Keys)
			{
				var separator = path.LastIndexOfAny(new[] { '/', '\\' });
				var folder = GetFolder(folders, separator < 0 ? String.Empty : path.Substring(0, separator).Replace('\\', '/'), dataForge);
				folder._paths.Add(path);
			}

			return root;
		}

		private static DataForgeFolder GetFolder(Dictionary<String, DataForgeFolder> folders, String path, DataForge dataForge)
		{
			if (folders.TryGetValue(path, out var folder)) return folder;

			var separator = path.LastIndexOf('/');
			var parent = GetFolder(folders, separator < 0 ? String.Empty : path.Substring(0, separator), dataForge);

			folder = new DataForgeFolder(dataForge, path.Substring(separator + 1), parent);
			parent._folders.Add(folder);
			folders[path] = folder;

			return folder;
		}

		private DataForgeFolder(DataForge dataForge, String name, VfsFolder? parent) : base(parent)
		{
			this.DataForge = dataForge;
			this._name = name;
		}

		public override Boolean HasFolders => this._folders.Count > 0;
		public override Int32 FileCount => this._paths.Count;

		public override IReadOnlyList<VfsFolder> Folders => this._sortedFolders ??= this._folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray<VfsFolder>();

		public override IReadOnlyList<VfsFile> Files => this._files ??= this._paths
			.Select(p => (VfsFile)new DataForgeRecordFile(this.DataForge, p, this))
			.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
			.ToArray();

		/// <summary>
		/// Record paths containing <paramref name="query"/> (case-insensitive)
		/// </summary>
		internal IEnumerable<String> SearchPaths(String query) => this.DataForge.PathToRecordMap.Keys.Where(p => p.Contains(query, StringComparison.OrdinalIgnoreCase));
	}

	public sealed class DataForgeRecordFile : VfsFile
	{
		private readonly String _name;

		public DataForge DataForge { get; }
		public String RecordPath { get; }
		public Int32 RecordCount => this.DataForge.PathToRecordMap[this.RecordPath].Count;

		internal DataForgeRecordFile(DataForge dataForge, String recordPath, VfsFolder parent) : base(parent)
		{
			this.DataForge = dataForge;
			this.RecordPath = recordPath;
			this._name = Path.GetFileName(recordPath.Replace('\\', '/'));
		}

		public override String Name => this._name;
		public override Int64 Size => -1;
		public override String Details => this.RecordCount == 1 ? "DataForge record" : $"DataForge, {this.RecordCount:N0} records";

		public override Stream Open()
		{
			var stream = new MemoryStream();
			this.DataForge.WriteRecordsByPath(this.RecordPath, stream);
			stream.Position = 0;
			return stream;
		}
	}
}
