using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace unp4k.archive
{
	/// <summary>
	/// A read-only block of memory, usually a memory-mapped file or a slice of one. Reads go straight
	/// to the mapped pages: nothing is copied and the OS pages data in and out as needed.
	/// </summary>
	public sealed unsafe class MemoryRegion : IDisposable
	{
		private readonly Byte* _pointer;
		private readonly IDisposable? _owner;
		private Int32 _disposed;

		public Int64 Length { get; }

		private MemoryRegion(Byte* pointer, Int64 length, IDisposable? owner)
		{
			this._pointer = pointer;
			this.Length = length;
			this._owner = owner;
		}

		/// <summary>
		/// Anonymous memory (no file): pageable, outside the .NET heap, and returned to the OS as
		/// soon as the region is disposed. <paramref name="fill"/> writes the contents.
		/// </summary>
		public static MemoryRegion CreateAnonymous(Int64 length, Action<IntPtr, Int64> fill)
		{
			if (length == 0) return new MemoryRegion(null, 0, null);

			var file = MemoryMappedFile.CreateNew(null, length, MemoryMappedFileAccess.ReadWrite);

			try
			{
				var view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.ReadWrite);
				Byte* pointer = null;
				view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
				pointer += view.PointerOffset;

				var region = new MemoryRegion(pointer, length, new MappedFileOwner(file, view, null));

				try
				{
					fill((IntPtr)pointer, length);
				}
				catch
				{
					region.Dispose();
					throw;
				}

				return region;
			}
			catch
			{
				file.Dispose();
				throw;
			}
		}

		/// <summary>
		/// Creates a file of <paramref name="length"/> bytes by filling a writable mapping of it (no
		/// intermediate buffer). The caller renames or deletes the file afterwards.
		/// </summary>
		public static void WriteFile(String path, Int64 length, Action<IntPtr, Int64> fill)
		{
			using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
			stream.SetLength(length);
			if (length == 0) return;

			using var file = MemoryMappedFile.CreateFromFile(stream, null, length, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: true);
			using var view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.ReadWrite);

			Byte* pointer = null;
			view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);

			try
			{
				fill((IntPtr)(pointer + view.PointerOffset), length);
				view.Flush();
			}
			finally
			{
				view.SafeMemoryMappedViewHandle.ReleasePointer();
			}
		}

		/// <summary>
		/// Maps a file read-only. The view uses the exact file length: a whole-file (0) view is
		/// rounded up to the page size on some platforms.
		/// </summary>
		/// <param name="deleteOnDispose">Delete the file once it is unmapped (for temporary files).
		/// On Unix it is unlinked straight away; the mapping keeps the data alive.</param>
		public static MemoryRegion MapFile(String path, Boolean deleteOnDispose = false)
		{
			var length = new FileInfo(path).Length;

			if (length == 0)
			{
				if (deleteOnDispose) TryDelete(path);
				return new MemoryRegion(null, 0, null);
			}

			var file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);

			try
			{
				var view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
				Byte* pointer = null;
				view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
				pointer += view.PointerOffset;

				var deletePath = deleteOnDispose ? path : null;

				if (deletePath != null && !OperatingSystem.IsWindows() && TryDelete(deletePath)) deletePath = null;

				return new MemoryRegion(pointer, length, new MappedFileOwner(file, view, deletePath));
			}
			catch
			{
				file.Dispose();
				throw;
			}
		}

		internal static Boolean TryDelete(String path)
		{
			try
			{
				File.Delete(path);
				return true;
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				return false;
			}
		}

		/// <summary>
		/// A sub-range of this region. The slice does not own the memory; keep the parent alive.
		/// </summary>
		public MemoryRegion Slice(Int64 offset, Int64 length)
		{
			this.Check(offset, length);
			return new MemoryRegion(this._pointer + offset, length, null);
		}

		public ReadOnlySpan<Byte> Span(Int64 offset, Int32 length)
		{
			this.Check(offset, length);
			return new ReadOnlySpan<Byte>(this._pointer + offset, length);
		}

		public UInt16 UInt16(Int64 offset) => BinaryPrimitives.ReadUInt16LittleEndian(this.Span(offset, 2));
		public UInt32 UInt32(Int64 offset) => BinaryPrimitives.ReadUInt32LittleEndian(this.Span(offset, 4));
		public UInt64 UInt64(Int64 offset) => BinaryPrimitives.ReadUInt64LittleEndian(this.Span(offset, 8));

		/// <summary>
		/// A seekable stream over part of the region, without copying.
		/// </summary>
		public Stream OpenStream(Int64 offset, Int64 length)
		{
			this.Check(offset, length);
			return new UnmanagedMemoryStream(this._pointer + offset, length, length, FileAccess.Read);
		}

		private void Check(Int64 offset, Int64 length)
		{
			if (Volatile.Read(ref this._disposed) != 0) throw new ObjectDisposedException(nameof(MemoryRegion));
			if (offset < 0 || length < 0 || offset > this.Length - length) throw new ArgumentOutOfRangeException(nameof(offset), $"Range {offset}+{length} is outside the region (length {this.Length})");
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref this._disposed, 1) == 0) this._owner?.Dispose();
		}

		private sealed class MappedFileOwner : IDisposable
		{
			private readonly MemoryMappedFile _file;
			private readonly MemoryMappedViewAccessor _view;
			private readonly String? _deletePath;

			public MappedFileOwner(MemoryMappedFile file, MemoryMappedViewAccessor view, String? deletePath)
			{
				this._file = file;
				this._view = view;
				this._deletePath = deletePath;
			}

			public void Dispose()
			{
				this._view.SafeMemoryMappedViewHandle.ReleasePointer();
				this._view.Dispose();
				this._file.Dispose();

				if (this._deletePath != null) TryDelete(this._deletePath);
			}
		}
	}
}
