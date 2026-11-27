using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Runtime.Caching;
using System.Threading;

namespace unp4k.fs
{
	/// <summary>
	/// Content generation, caching and prefetching shared by the Dokan and FUSE front ends.
	/// </summary>
	internal partial class VirtualFileSystem : IDisposable
	{
		private readonly VirtualNode _rootNode;
		private readonly String _sourcePath;
		private readonly VirtualFileNode[] _generatedFiles;
		private readonly ConcurrentDictionary<VirtualFileNode, Lazy<Byte[]>> _inflight = new();
		private readonly ConcurrentDictionary<VirtualFileNode, Byte> _queued = new();
		private readonly BlockingCollection<VirtualFileNode> _prefetchQueue = new();
		private readonly CancellationTokenSource _shutdown = new();
		private readonly List<Thread> _workers = new();
		private readonly Timer _saveTimer;

		private MemoryCache _contentCache;
		private SizeCache _sizeCache;
		private Int32 _epoch;
		private Int32 _indexCursor;
		private Int32 _indexFailures;
		private Boolean _backgroundIndexing;
		private Int32 _disposed;

		public VirtualFileSystem(VirtualNode rootNode, String sourcePath = null)
		{
			this._rootNode = rootNode;
			this._sourcePath = sourcePath;
			this._generatedFiles = EnumerateFiles(rootNode).Where(f => f.IsGenerated).ToArray();
			this._contentCache = CreateContentCache();
			this._sizeCache = this.OpenSizeCache();
			this.ApplySizeCache();
			this._saveTimer = new Timer(_ => this._sizeCache.Save(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
		}

		/// <summary>Number of generated files, and how many of them have a known length.</summary>
		public (Int32 Known, Int32 Total) IndexProgress => (this._generatedFiles.Count(f => f.Length.HasValue), this._generatedFiles.Length);

		/// <summary>
		/// Starts the prefetch workers. <paramref name="workers"/> should match the number of readers the content
		/// generators can use concurrently. With <paramref name="backgroundIndexing"/>, one worker computes the
		/// length of every generated file while idle, so later listings (and later mounts) are instant.
		/// </summary>
		public void Start(Int32 workers, Boolean backgroundIndexing)
		{
			if (this._workers.Count > 0) throw new InvalidOperationException("Already started");

			this._backgroundIndexing = backgroundIndexing;

			for (var i = 0; i < Math.Max(1, workers); i++)
			{
				var isIndexer = i == 0;
				var thread = new Thread(() => this.WorkerLoop(isIndexer))
				{
					IsBackground = true,
					Name = $"Prefetch {i}",
					Priority = ThreadPriority.BelowNormal,
				};
				this._workers.Add(thread);
				thread.Start();
			}
		}

		/// <summary>Queues the generated files in a directory, which a file browser is about to stat.</summary>
		public void Prefetch(VirtualDirectoryNode directory)
		{
			if (this._workers.Count == 0) return;

			foreach (var child in directory.Children.Values)
			{
				if (child is VirtualFileNode { IsGenerated: true, Length: null } file && this._queued.TryAdd(file, 0))
				{
					this._prefetchQueue.Add(file);
				}
			}
		}

		internal Int64 GetLength(VirtualFileNode fileNode) => this.EnsureLength(fileNode, keepContent: true);

		private Int64 EnsureLength(VirtualFileNode fileNode, Boolean keepContent)
		{
			var length = fileNode.Length;
			if (length.HasValue) return length.Value;

			// Served as-is: the archive already knows the size (checking costs a header read, not a conversion)
			if (fileNode.IsPassthrough)
			{
				fileNode.Length = fileNode.RawLength;
				return fileNode.RawLength;
			}

			return this.Generate(fileNode, keepContent).Length;
		}

		/// <summary>
		/// Reads file content at an offset. Unconverted files stream from the archive through the handle, so large
		/// files are never loaded whole; converted files are generated once and served from the content cache.
		/// </summary>
		internal Int32 Read(VirtualFileNode fileNode, FileHandle handle, Int64 offset, Span<Byte> buffer)
		{
			if (offset < 0) return 0;

			if (!fileNode.IsPassthrough)
			{
				var content = this.GetCachedContent(fileNode);
				if (offset >= content.Length) return 0;

				var count = (Int32)Math.Min(content.Length - offset, buffer.Length);
				content.AsSpan((Int32)offset, count).CopyTo(buffer);
				return count;
			}

			return handle.Read(offset, buffer);
		}

		internal Byte[] GetCachedContent(VirtualFileNode fileNode)
		{
			if (this._contentCache.Get(fileNode.Path) is Byte[] content) return content;

			return this.Generate(fileNode, keepContent: true);
		}

		/// <summary>
		/// Drops all generated content and lengths, e.g. after DataForge output settings change.
		/// </summary>
		public void ClearCache()
		{
			Interlocked.Increment(ref this._epoch);

			this._sizeCache.Save();
			this._sizeCache = this.OpenSizeCache();

			foreach (var file in this._generatedFiles) file.Length = null;
			this.ApplySizeCache();

			Interlocked.Exchange(ref this._contentCache, CreateContentCache()).Dispose();
			Interlocked.Exchange(ref this._indexFailures, 0);
			Interlocked.Exchange(ref this._indexCursor, 0);
		}

		private Byte[] Generate(VirtualFileNode fileNode, Boolean keepContent)
		{
			var epoch = Volatile.Read(ref this._epoch);

			// Only one thread generates a given file; concurrent requests wait for that result
			var lazy = this._inflight.GetOrAdd(fileNode, static node => new Lazy<Byte[]>(
				() => node.GetContent() ?? Array.Empty<Byte>(),
				LazyThreadSafetyMode.ExecutionAndPublication));

			Byte[] content;

			try
			{
				using (Fuse.FuseStats.Track(Fuse.FuseStats.Op.Generate))
				{
					content = lazy.Value;
				}
			}
			finally
			{
				this._inflight.TryRemove(new KeyValuePair<VirtualFileNode, Lazy<Byte[]>>(fileNode, lazy));
			}

			// Results produced under old settings are returned to the caller but not remembered
			if (epoch == Volatile.Read(ref this._epoch))
			{
				fileNode.Length = content.Length;

				// Only converted lengths are persisted; unconverted files take their length from the archive
				if (fileNode.IsGenerated && !fileNode.IsPassthrough) this._sizeCache.Set(fileNode.Path, content.Length);

				if (keepContent)
				{
					this._contentCache.Set(fileNode.Path, content, new CacheItemPolicy { SlidingExpiration = TimeSpan.FromSeconds(30) });
				}
			}

			return content;
		}

		private void WorkerLoop(Boolean isIndexer)
		{
			var token = this._shutdown.Token;

			try
			{
				while (!token.IsCancellationRequested)
				{
					if (this._prefetchQueue.TryTake(out var file, isIndexer ? 50 : Timeout.Infinite, token))
					{
						this._queued.TryRemove(file, out _);

						// Directory prefetch: the content is likely to be read next, so keep it
						if (!file.Length.HasValue) this.TryEnsureLength(file, keepContent: true);
					}
					else if (isIndexer && this._backgroundIndexing)
					{
						var index = Interlocked.Increment(ref this._indexCursor) - 1;

						if (index >= this._generatedFiles.Length)
						{
							if (Volatile.Read(ref this._indexFailures) == 0) this._sizeCache.Complete = true;
							this._sizeCache.Save();
							token.WaitHandle.WaitOne(TimeSpan.FromSeconds(1));
							Interlocked.Exchange(ref this._indexCursor, this._generatedFiles.Length);
							continue;
						}

						var next = this._generatedFiles[index];
						if (!next.Length.HasValue && !this.TryEnsureLength(next, keepContent: false)) Interlocked.Increment(ref this._indexFailures);
					}
				}
			}
			catch (OperationCanceledException) { }
		}

		private Boolean TryEnsureLength(VirtualFileNode file, Boolean keepContent)
		{
			try
			{
				this.EnsureLength(file, keepContent);
				return true;
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine($"Unable to generate {file.Path}: {ex.Message}");
				return false;
			}
		}

		private SizeCache OpenSizeCache() => this._sourcePath == null ? SizeCache.InMemory() : SizeCache.Open(this._sourcePath);

		private void ApplySizeCache()
		{
			var complete = this._sizeCache.Complete;

			foreach (var file in this._generatedFiles)
			{
				if (this._sizeCache.TryGet(file.Path, out var length))
				{
					file.Length = length;
				}
				else if (complete && file.NeedsConversion != null)
				{
					// A complete index only stores converted files, so this one is served as-is
					file.MarkPassthrough();
					file.Length = file.RawLength;
				}
			}
		}

		private static MemoryCache CreateContentCache() => new MemoryCache("unp4k-content", new NameValueCollection
		{
			["cacheMemoryLimitMegabytes"] = "512",
			["pollingInterval"] = "00:00:10",
		});

		private static IEnumerable<VirtualFileNode> EnumerateFiles(VirtualNode root)
		{
			var stack = new Stack<VirtualNode>();
			stack.Push(root);

			while (stack.Count > 0)
			{
				switch (stack.Pop())
				{
					case VirtualFileNode file:
						yield return file;
						break;
					case VirtualDirectoryNode directory:
						foreach (var child in directory.Children.Values) stack.Push(child);
						break;
				}
			}
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref this._disposed, 1) != 0) return;

			this._shutdown.Cancel();
			foreach (var worker in this._workers) worker.Join(TimeSpan.FromSeconds(5));

			this._saveTimer.Dispose();
			this._sizeCache.Save();
			this._contentCache.Dispose();
		}
	}
}
