using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.archive
{
	public sealed record ExtractProgress(Int32 FilesDone, Int32 FilesTotal, Int64 BytesWritten, String? CurrentFile, Int32 Errors);

	public sealed class ExtractOptions
	{
		/// <summary>
		/// Write CryXML files as readable XML
		/// </summary>
		public Boolean ConvertCryXml { get; init; } = true;

		/// <summary>
		/// Files are read concurrently from the memory map; DataForge records are generated one at a time
		/// </summary>
		public Int32 MaxParallelism { get; init; } = Math.Max(1, Environment.ProcessorCount);
	}

	public static class Extractor
	{
		/// <summary>
		/// Extracts files and folders to <paramref name="targetDirectory"/>. A selected folder is
		/// created inside the target with its contents, as when copying in a file manager.
		/// </summary>
		/// <returns>Paths that failed, with the reason</returns>
		public static async Task<IReadOnlyList<(String Path, String Error)>> ExtractAsync(IEnumerable<VfsNode> nodes, String targetDirectory, ExtractOptions? options = null, IProgress<ExtractProgress>? progress = null, CancellationToken cancellationToken = default)
		{
			options ??= new ExtractOptions();

			// Work out every file and where it goes first, so progress has a total
			var work = new List<(VfsFile File, String Target)>();

			foreach (var node in nodes)
			{
				var target = Path.Combine(targetDirectory, SafeName(node.Name));

				switch (node)
				{
					case VfsFile file: work.Add((file, target)); break;
					case VfsFolder folder: Collect(folder, target, work, cancellationToken); break;
				}
			}

			var errors = new List<(String, String)>();
			var done = 0;
			var bytes = 0L;

			var parallel = new ParallelOptions { MaxDegreeOfParallelism = options.MaxParallelism, CancellationToken = cancellationToken };

			await Parallel.ForEachAsync(work, parallel, (item, token) =>
			{
				try
				{
					Directory.CreateDirectory(Path.GetDirectoryName(item.Target)!);
					var written = Write(item.File, item.Target, options, token);
					Interlocked.Add(ref bytes, written);
				}
				catch (OperationCanceledException)
				{
					throw;
				}
				catch (Exception ex)
				{
					lock (errors) errors.Add((item.File.FullPath, ex.Message));
				}

				var count = Interlocked.Increment(ref done);
				progress?.Report(new ExtractProgress(count, work.Count, Interlocked.Read(ref bytes), item.File.FullPath, errors.Count));

				return ValueTask.CompletedTask;
			}).ConfigureAwait(false);

			return errors;
		}

		private static void Collect(VfsFolder folder, String target, List<(VfsFile, String)> work, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();

			foreach (var file in folder.Files) work.Add((file, Path.Combine(target, SafeName(file.Name))));
			foreach (var child in folder.Folders) Collect(child, Path.Combine(target, SafeName(child.Name)), work, cancellationToken);
		}

		private static Int64 Write(VfsFile file, String target, ExtractOptions options, CancellationToken cancellationToken)
		{
			using var source = file.Open();

			// Peek at the start so only CryXML files are buffered for conversion; everything else streams
			var head = new Byte[16];
			var headLength = source.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);

			if (options.ConvertCryXml && !file.IsRaw && file is not DataForgeRecordFile && ContentInspector.Detect(file.Name, head.AsSpan(0, headLength)) == ContentKind.CryXml)
			{
				using var buffer = new MemoryStream();
				buffer.Write(head, 0, headLength);
				source.CopyTo(buffer);

				var bytes = ContentInspector.ConvertCryXml(buffer.ToArray());
				File.WriteAllBytes(target, bytes);
				return bytes.Length;
			}

			using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
			output.Write(head, 0, headLength);
			source.CopyToAsync(output, 1 << 16, cancellationToken).GetAwaiter().GetResult();
			return output.Length;
		}

		/// <summary>
		/// Strips characters that are not allowed in file names on the current platform
		/// </summary>
		private static String SafeName(String name)
		{
			var invalid = Path.GetInvalidFileNameChars();
			return name.IndexOfAny(invalid) < 0 ? name : new String(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
		}
	}
}
