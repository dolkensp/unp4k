using System;
using System.IO;

namespace unp4k.fs
{
	/// <summary>
	/// Per-open-file state for streaming an unconverted file out of a forward-only decompression stream.
	/// File browsers and the NFS client behind FUSE-T issue several reads at once and out of order, so the most
	/// recently decompressed data is kept in a window. Reads that land in the window, or ahead of it, never
	/// restart decompression; only a read before the window does.
	/// </summary>
	internal sealed class FileHandle : IDisposable
	{
		private const Int32 WindowSize = 16 * 1024 * 1024;

		private Stream _stream;
		private Byte[] _window;
		private Int64 _windowStart;   // file offset of _window[0]
		private Int32 _windowLength;  // valid bytes in _window; the stream is positioned at _windowStart + _windowLength

		public FileHandle(VirtualFileNode node) => this.Node = node;

		public VirtualFileNode Node { get; }

		public Int32 Read(Int64 offset, Span<Byte> buffer)
		{
			var length = this.Node.RawLength;
			if (offset < 0 || offset >= length) return 0;

			var count = (Int32)Math.Min(buffer.Length, length - offset);

			lock (this)
			{
				if (this._stream == null || offset < this._windowStart)
				{
					this.Restart();
				}

				this.Fill(offset + count);

				var available = (Int32)Math.Max(0, Math.Min(count, this._windowStart + this._windowLength - offset));
				if (available > 0) this._window.AsSpan((Int32)(offset - this._windowStart), available).CopyTo(buffer);
				return available;
			}
		}

		/// <summary>Decompresses forward until the window reaches <paramref name="end"/>, sliding it as it fills.</summary>
		private void Fill(Int64 end)
		{
			while (this._windowStart + this._windowLength < end)
			{
				if (this._windowLength == this._window.Length)
				{
					// Keep the newest half: concurrent reads trail just behind the furthest one
					var keep = this._window.Length / 2;
					Buffer.BlockCopy(this._window, this._windowLength - keep, this._window, 0, keep);
					this._windowStart += this._windowLength - keep;
					this._windowLength = keep;
				}

				var read = this._stream.Read(this._window, this._windowLength, this._window.Length - this._windowLength);
				if (read == 0) return;

				this._windowLength += read;
			}
		}

		private void Restart()
		{
			this._stream?.Dispose();
			this._stream = this.Node.OpenStream();
			this._window ??= new Byte[(Int32)Math.Min(WindowSize, Math.Max(4096, this.Node.RawLength))];
			this._windowStart = 0;
			this._windowLength = 0;
		}

		public void Dispose()
		{
			lock (this)
			{
				this._stream?.Dispose();
				this._stream = null;
				this._window = null;
			}
		}
	}
}
