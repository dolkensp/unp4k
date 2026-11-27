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

		internal Int64 GetLength(VirtualFileNode fileNode)
		{
			return fileNode.Length ?? this.Generate(fileNode, keepContent: true).Length;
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

				if (fileNode.IsGenerated) this._sizeCache.Set(fileNode.Path, content.Length);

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
						if (!file.Length.HasValue) this.TryGenerate(file, keepContent: true);
					}
					else if (isIndexer && this._backgroundIndexing)
					{
						var index = Interlocked.Increment(ref this._indexCursor) - 1;

						if (index >= this._generatedFiles.Length)
						{
							this._sizeCache.Save();
							token.WaitHandle.WaitOne(TimeSpan.FromSeconds(1));
							Interlocked.Exchange(ref this._indexCursor, this._generatedFiles.Length);
							continue;
						}

						var next = this._generatedFiles[index];
						if (!next.Length.HasValue) this.TryGenerate(next, keepContent: false);
					}
				}
			}
			catch (OperationCanceledException) { }
		}

		private void TryGenerate(VirtualFileNode file, Boolean keepContent)
		{
			try
			{
				this.Generate(file, keepContent);
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine($"Unable to generate {file.Path}: {ex.Message}");
			}
		}

		private SizeCache OpenSizeCache() => this._sourcePath == null ? SizeCache.InMemory() : SizeCache.Open(this._sourcePath);

		private void ApplySizeCache()
		{
			foreach (var file in this._generatedFiles)
			{
				if (this._sizeCache.TryGet(file.Path, out var length)) file.Length = length;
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
