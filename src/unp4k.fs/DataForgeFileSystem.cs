using System;
using System.Linq;
using System.IO;
using unforge;

namespace unp4k.fs
{
	internal class DataForgeFileSystem : VirtualDirectoryNode
	{
		public static VirtualNode BuildFileTree(DataForge dataForge)
		{
			var root = new DataForgeFileSystem { Path = String.Empty };
			var paths = dataForge.PathToRecordMap.Keys;

			foreach (var path in paths)
			{
				var segments = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
				var currentNode = (VirtualDirectoryNode)root;

				for (int i = 0; i < segments.Length; i++)
				{
					var segment = segments[i];
					if (i == segments.Length - 1)
					{
						// It's a file
						currentNode.Children[segment] = new VirtualFileNode
						{
							Path = path,

							GetContent = () =>
							{
								using (var ms = new MemoryStream())
								{
									dataForge.WriteRecordsByPath(path, ms);

									return ms.ToArray();
								}
							}
						};
					}
					else
					{
						// It's a directory
						if (!currentNode.Children.TryGetValue(segment, out var nextNode))
						{
							nextNode = new VirtualDirectoryNode
							{
								Path = String.Join('/', segments.Take(i + 1))
							};
							currentNode.Children[segment] = nextNode;
						}
						currentNode = (VirtualDirectoryNode)nextNode;
					}
				}
			}
			return root;
		}
	}
}
