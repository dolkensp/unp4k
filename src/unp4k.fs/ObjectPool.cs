using System;
using System.Collections.Concurrent;
using System.Threading;

namespace unp4k.fs
{
	/// <summary>
	/// A bounded pool of expensive, non-thread-safe objects (e.g. DataForge readers), created on demand.
	/// </summary>
	internal sealed class ObjectPool<T> where T : class
	{
		private readonly ConcurrentBag<T> _items = new();
		private readonly SemaphoreSlim _available;
		private readonly Func<T> _factory;

		public ObjectPool(Int32 maxSize, Func<T> factory, T initial = null)
		{
			this.MaxSize = maxSize;
			this._available = new SemaphoreSlim(maxSize, maxSize);
			this._factory = factory;

			if (initial != null) this._items.Add(initial);
		}

		public Int32 MaxSize { get; }

		public T Rent()
		{
			this._available.Wait();

			try
			{
				return this._items.TryTake(out var item) ? item : this._factory();
			}
			catch
			{
				this._available.Release();
				throw;
			}
		}

		public void Return(T item)
		{
			this._items.Add(item);
			this._available.Release();
		}
	}
}
