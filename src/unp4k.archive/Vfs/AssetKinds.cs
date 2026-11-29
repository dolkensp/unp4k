using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace unp4k.archive.Vfs
{
	/// <summary>
	/// Kinds of asset, to narrow a folder tree to the paths that hold them
	/// </summary>
	[Flags]
	public enum AssetKinds
	{
		None = 0,
		Models = 1,
		Textures = 2,
		Materials = 4,
		Animations = 8,
		Audio = 16,
		Video = 32,
		Data = 64,
	}

	/// <summary>
	/// What kinds of asset a file is, and a folder holds (anywhere beneath it). A folder's kinds are
	/// worked out for a whole archive at once, from its entry names (no file objects are made), the
	/// first time one is asked for, and kept while the archive is open.
	/// </summary>
	public static class AssetIndex
	{
		private static readonly ConditionalWeakTable<P4kArchive, Dictionary<P4kDirectory, AssetKinds>> Archives = new();

		/// <summary>
		/// The kind of a file, by its name (companion parts such as ".dds.1" or ".cgfm" are none: they
		/// go with the file they belong to). Object containers (.socpak) count as models, the game
		/// database (.dcb) as data.
		/// </summary>
		public static AssetKinds Of(VfsFile file) => file is DataForgeRecordFile ? AssetKinds.Data : Of(Encoding.UTF8.GetBytes(file.Name));

		public static AssetKinds Of(ReadOnlySpan<Byte> name)
		{
			// Entry names are paths: the extension is the file name's
			var slash = name.LastIndexOfAny((Byte)'/', (Byte)'\\');
			if (slash >= 0) name = name[(slash + 1)..];

			var dot = name.LastIndexOf((Byte)'.');
			if (dot < 0 || name.Length - dot > 12) return AssetKinds.None;

			Span<Char> extension = stackalloc Char[name.Length - dot];
			for (var i = 0; i < extension.Length; i++) extension[i] = (Char)(name[dot + i] | (name[dot + i] is >= (Byte)'A' and <= (Byte)'Z' ? 0x20 : 0));

			return extension switch
			{
				".cgf" or ".cga" or ".chr" or ".skin" or ".cdf" or ".socpak" => AssetKinds.Models,
				".dds" or ".png" or ".jpg" or ".jpeg" or ".tif" or ".tga" or ".gif" or ".svg" => AssetKinds.Textures,
				".mtl" => AssetKinds.Materials,
				".caf" or ".dba" or ".chrparams" or ".adb" or ".animevents" or ".bspace" or ".comb" or ".aim" => AssetKinds.Animations,
				".wem" or ".bnk" or ".wav" or ".ogg" => AssetKinds.Audio,
				".bk2" or ".usm" or ".webm" or ".mp4" => AssetKinds.Video,
				".xml" or ".json" or ".ini" or ".cfg" or ".txt" or ".lua" or ".dcb" or ".entxml" => AssetKinds.Data,
				_ => AssetKinds.None,
			};
		}

		/// <summary>
		/// The kinds of asset anywhere in a folder (the game database's folders hold data)
		/// </summary>
		public static AssetKinds Of(VfsFolder folder) => folder switch
		{
			P4kFolder p4k => Index(p4k.Archive).TryGetValue(p4k.Directory, out var kinds) ? kinds : AssetKinds.None,
			OverlayFolder overlay => (overlay.Primary is { } primary ? Of(primary) : AssetKinds.None) | (overlay.Secondary is { } secondary ? Of(secondary) : AssetKinds.None),
			_ => folder.HasFolders || folder.FileCount > 0 ? AssetKinds.Data : AssetKinds.None,
		};

		private static Dictionary<P4kDirectory, AssetKinds> Index(P4kArchive archive)
		{
			lock (Archives)
			{
				if (Archives.TryGetValue(archive, out var index)) return index;

				index = new Dictionary<P4kDirectory, AssetKinds>(ReferenceEqualityComparer.Instance);
				Walk(archive, archive.Root, index);
				Archives.Add(archive, index);
				return index;
			}
		}

		private static AssetKinds Walk(P4kArchive archive, P4kDirectory directory, Dictionary<P4kDirectory, AssetKinds> index)
		{
			var kinds = AssetKinds.None;
			foreach (var file in directory.FileIndexes) kinds |= Of(archive.GetNameBytes(file));
			foreach (var child in directory.Directories) kinds |= Walk(archive, child, index);

			index[directory] = kinds;
			return kinds;
		}
	}
}
