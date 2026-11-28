using ICSharpCode.SharpZipLib.Zip;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using unforge;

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
		public static VirtualNode BuildFileTree(ZipFile p4k, Boolean raw = false)
		{
			var root = new CompressedFileSystem { Path = String.Empty };

			foreach (ZipEntry entry in p4k)
			{
				var segments = entry.Name.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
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

						currentNode.Children[segment] = raw ? CreateRawFileNode(p4k, entry) : CreateFileNode(p4k, entry);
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
		private static VirtualFileNode CreateFileNode(ZipFile p4k, ZipEntry entry)
		{
			return new VirtualFileNode
			{
				Path = entry.Name,
				IsGenerated = true,
				RawLength = entry.Size,
				NeedsConversion = () => IsCryXml(p4k, entry),
				OpenStream = () => p4k.GetInputStream(entry),
				GetContent = () => ConvertCryXml(ReadAll(p4k, entry)),
			};
		}

		/// <summary>
		/// The entry as stored in the archive (decompressed and decrypted, but not converted)
		/// </summary>
		private static VirtualFileNode CreateRawFileNode(ZipFile p4k, ZipEntry entry)
		{
			return new VirtualFileNode
			{
				Path = entry.Name,
				Length = entry.Size,
				RawLength = entry.Size,
				OpenStream = () => p4k.GetInputStream(entry),
				GetContent = () => ReadAll(p4k, entry),
			};
		}

		private static Boolean IsCryXml(ZipFile p4k, ZipEntry entry)
		{
			if (entry.Size < 7) return false;

			using var stream = p4k.GetInputStream(entry);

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

		private static Byte[] ReadAll(ZipFile p4k, ZipEntry entry)
		{
			using var stream = p4k.GetInputStream(entry);
			using var ms = new MemoryStream(entry.Size > 0 && entry.Size < Int32.MaxValue ? (Int32)entry.Size : 0);

			stream.CopyTo(ms);

			return ms.ToArray();
		}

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
		private static void MergeDataForge(ZipFile p4k, ZipEntry entry, VirtualDirectoryNode target)
		{
			// The buffer must outlive this method: records are generated from it on demand
			var bufferedStream = new MemoryStream(entry.Size > 0 && entry.Size < Int32.MaxValue ? (Int32)entry.Size : 0);
			using (var s = p4k.GetInputStream(entry))
			{
				s.CopyTo(bufferedStream);
			}

			var buffer = bufferedStream.GetBuffer();
			var length = (Int32)bufferedStream.Length;

			var df = new DataForge(bufferedStream);
			var readers = DataForgeFileSystem.CreateReaderPool(df, () => df.CreateReader(new MemoryStream(buffer, 0, length, writable: false)));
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
