using System;
using System.Linq;
using System.IO;
using unforge;

namespace unp4k.fs
{
	internal class DataForgeFileSystem : VirtualDirectoryNode
	{
		/// <summary>Background workers generating DataForge records in parallel.</summary>
		public static Int32 PrefetchWorkers { get; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

		/// <summary>
		/// A pool with a reader per prefetch worker, plus headroom so on-demand reads don't queue behind prefetching.
		/// Extra readers come from <see cref="DataForge.CreateReader()"/>, which shares the parsed tables.
		/// </summary>
		public static ObjectPool<DataForge> CreateReaderPool(DataForge primary, Func<DataForge> factory) =>
			new ObjectPool<DataForge>(PrefetchWorkers + 2, factory, primary);

		/// <summary>
		/// Builds the record tree. Content is generated with readers rented from <paramref name="readers"/>,
		/// since a DataForge reader can only produce one record at a time.
		/// </summary>
		public static VirtualNode BuildFileTree(DataForge dataForge, ObjectPool<DataForge> readers)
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
							IsGenerated = true,

							GetContent = () =>
							{
								var reader = readers.Rent();

								try
								{
									using (var ms = new MemoryStream())
									{
										reader.WriteRecordsByPath(path, ms);

										return ms.ToArray();
									}
								}
								finally
								{
									readers.Return(reader);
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
