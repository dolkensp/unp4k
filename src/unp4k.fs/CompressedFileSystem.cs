using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using unforge;
using unp4k.archive;

namespace unp4k.fs
{
	internal class CompressedFileSystem : VirtualDirectoryNode
	{
		private static readonly XmlWriterSettings _xmlSettings = new XmlWriterSettings
		{
			OmitXmlDeclaration = true,
			Encoding = new UTF8Encoding(false), // UTF-8, no BOM
			Indent = true,
			IndentChars = "  ",
			NewLineChars = "\r\n",
			NewLineHandling = NewLineHandling.Replace,
			ConformanceLevel = ConformanceLevel.Document,
			CheckCharacters = false
		};

		/// <param name="raw">Serve every entry exactly as stored: no CryXML conversion and no DataForge records</param>
		public static VirtualNode BuildFileTree(P4kArchive p4k, Boolean raw = false)
		{
			var root = new CompressedFileSystem { Path = String.Empty };

			for (var index = 0; index < p4k.Count; index++)
			{
				var entry = p4k.GetEntry(index);
				var name = p4k.GetName(index);
				var segments = name.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
				var currentNode = (VirtualDirectoryNode)root;

				for (int i = 0; i < segments.Length; i++)
				{
					var segment = segments[i];

					if (i == segments.Length - 1)
					{
						// DataForge files are expanded into their records, next to the .dcb itself
						if (!raw && System.IO.Path.GetExtension(segment).Equals(".dcb", StringComparison.InvariantCultureIgnoreCase))
						{
							MergeDataForge(p4k, entry, currentNode);
						}

						currentNode.Children[segment] = raw ? CreateRawFileNode(p4k, entry, name) : CreateFileNode(p4k, entry, name);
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

		/// <summary>
		/// Files starting with a CryXML header are served converted to text XML, everything else as-is. The header is
		/// only read when the file's size or content is first needed; until then its length is unknown.
		/// </summary>
		private static VirtualFileNode CreateFileNode(P4kArchive p4k, P4kEntry entry, String name)
		{
			return new VirtualFileNode
			{
				Path = name,
				IsGenerated = true,
				RawLength = entry.Size,
				NeedsConversion = () => IsCryXml(p4k, entry),
				OpenStream = () => p4k.Open(entry),
				GetContent = () => ConvertCryXml(p4k.ReadAllBytes(entry)),
			};
		}

		/// <summary>
		/// The entry as stored in the archive (decompressed and decrypted, but not converted)
		/// </summary>
		private static VirtualFileNode CreateRawFileNode(P4kArchive p4k, P4kEntry entry, String name)
		{
			return new VirtualFileNode
			{
				Path = name,
				Length = entry.Size,
				RawLength = entry.Size,
				OpenStream = () => p4k.Open(entry),
				GetContent = () => p4k.ReadAllBytes(entry),
			};
		}

		private static Boolean IsCryXml(P4kArchive p4k, P4kEntry entry)
		{
			if (entry.Size < 7) return false;

			using var stream = p4k.Open(entry);

			Span<Byte> header = stackalloc Byte[7];
			var read = 0;
			while (read < header.Length)
			{
				var count = stream.Read(header[read..]);
				if (count == 0) break;
				read += count;
			}

			return IsCryXmlHeader(header[..read]);
		}

		private static Boolean IsCryXmlHeader(ReadOnlySpan<Byte> header) => header.StartsWith("CryXml"u8) || header.StartsWith("CRY3SDK"u8);

		private static Byte[] ConvertCryXml(Byte[] raw)
		{
			if (!IsCryXmlHeader(raw.AsSpan(0, Math.Min(raw.Length, 7)))) return raw;

			try
			{
				using var input = new MemoryStream(raw, writable: false);
				var node = CryXmlSerializer.ReadStream(input, ByteOrderEnum.AutoDetect, writeLog: false);

				if (node == null) return raw;

				using var output = new MemoryStream();
				using (var writer = XmlWriter.Create(output, _xmlSettings))
				{
					node.WriteTo(writer);
				}

				return output.ToArray();
			}
			catch
			{
				return raw;
			}
		}

		/// <summary>
		/// Adds the records of an embedded DataForge file next to it. Record folders are merged into existing archive
		/// folders (e.g. Data/Libs), whichever order the archive lists them in.
		/// </summary>
		private static void MergeDataForge(P4kArchive p4k, P4kEntry entry, VirtualDirectoryNode target)
		{
			// Random access through the decoded cache: built once per .dcb version (keyed by its SHA-256),
			// so no full decoded copy is kept in memory or in a temporary file. Each pooled reader gets
			// its own stream over the shared chunk cache.
			Func<Stream> open;

			if (entry.Method == P4kArchive.MethodStored && !entry.IsEncrypted)
			{
				open = () => p4k.Open(entry);
			}
			else
			{
				var cache = DecodedCache.Open(p4k, entry.Index, out var built);
				p4k.Own(cache);
				if (built) Console.WriteLine($"Built the decoded cache for {p4k.GetName(entry.Index)} ({cache.Path})");
				open = cache.CreateStream;
			}

			var df = new DataForge(open());
			var readers = DataForgeFileSystem.CreateReaderPool(df, () => df.CreateReader(open()));
			var dfRoot = (VirtualDirectoryNode)DataForgeFileSystem.BuildFileTree(df, readers);

			Merge(dfRoot, target);
		}

		private static void Merge(VirtualDirectoryNode source, VirtualDirectoryNode target)
		{
			foreach (var (name, child) in source.Children)
			{
				if (child is VirtualDirectoryNode sourceDirectory && target.Children.TryGetValue(name, out var existing) && existing is VirtualDirectoryNode targetDirectory)
				{
					Merge(sourceDirectory, targetDirectory);
				}
				else
				{
					target.Children[name] = child;
				}
			}
		}
	}
}
