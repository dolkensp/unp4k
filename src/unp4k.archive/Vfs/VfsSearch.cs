using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace unp4k.archive.Vfs
{
	public static class VfsSearch
	{
		/// <summary>
		/// Finds files whose path below <paramref name="root"/> contains <paramref name="query"/>
		/// (case-insensitive). Searches the archive index directly, plus any containers that are
		/// already mounted (it does not mount containers itself).
		/// </summary>
		public static IEnumerable<VfsFile> Search(VfsFolder root, String query, CancellationToken cancellationToken = default)
		{
			query = query.Trim();
			if (query.Length == 0) yield break;

			switch (root)
			{
				case P4kFolder p4k:
					foreach (var index in p4k.Archive.Search(query, cancellationToken))
					{
						yield return P4kFolder.ForDirectory(p4k.Archive.GetDirectory(index)).GetFile(index);
					}

					foreach (var mounted in MountedContainers(p4k.Archive.Root))
					{
						foreach (var file in Search(mounted, query, cancellationToken)) yield return file;
					}

					break;

				case DataForgeFolder dataForge:
					foreach (var path in dataForge.SearchPaths(query))
					{
						cancellationToken.ThrowIfCancellationRequested();

						var separator = path.LastIndexOfAny(new[] { '/', '\\' });
						var folder = separator < 0 ? dataForge : FindFolder(dataForge, path.Substring(0, separator));
						var file = folder?.FindFile(Path.GetFileName(path.Replace('\\', '/')));

						if (file != null) yield return file;
					}

					break;
			}
		}

		private static VfsFolder? FindFolder(VfsFolder root, String path)
		{
			var current = root;

			foreach (var segment in path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
			{
				current = current.FindFolder(segment);
				if (current == null) return null;
			}

			return current;
		}

		/// <summary>
		/// Containers below a directory that have been mounted, without building any file wrappers
		/// </summary>
		private static IEnumerable<VfsFolder> MountedContainers(P4kDirectory directory)
		{
			var stack = new Stack<P4kDirectory>();
			stack.Push(directory);

			while (stack.Count > 0)
			{
				var current = stack.Pop();

				// Only folders that have been shown can hold mounted files
				if (current.Tag is P4kFolder folder && folder.HasBuiltFiles)
				{
					foreach (var file in folder.Files)
					{
						if (file.IsMounted) yield return file.MountAsync().Result;
					}
				}

				foreach (var child in current.Directories) stack.Push(child);
			}
		}
	}

	public static class VfsOpen
	{
		/// <summary>
		/// Opens a file from disk as a root folder: a .dcb as DataForge records, anything else as an archive
		/// </summary>
		public static VfsFolder OpenFile(String path) => ContainerKinds.Get(path) == ContainerKind.DataForge
			? DataForgeFolder.OpenFile(path)
			: P4kFolder.OpenFile(path);

		/// <summary>
		/// The presentation settings for a root opened by <see cref="OpenFile"/> (a .dcb is always decoded)
		/// </summary>
		public static VfsOptions? GetOptions(VfsFolder root) => (root as P4kFolder)?.Archive.Options;

		/// <summary>
		/// Releases the files behind a root folder
		/// </summary>
		public static void Close(VfsFolder root)
		{
			switch (root)
			{
				case P4kFolder p4k: p4k.Archive.Dispose(); break;
				case DataForgeFolder dataForge: dataForge.DataForge.Dispose(); break;
			}
		}
	}
}
