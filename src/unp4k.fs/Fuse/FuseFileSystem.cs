using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace unp4k.fs.Fuse
{
	/// <summary>
	/// Exposes a <see cref="VirtualFileSystem"/> as a read-only FUSE mount (FUSE-T or macFUSE on macOS).
	/// </summary>
	internal sealed unsafe class FuseFileSystem : IDisposable
	{
		// libfuse callbacks are static (UnmanagedCallersOnly), so the active filesystem lives here.
		// Only one mount per process is supported. Callbacks run concurrently (fuse_loop_mt).
		private static VirtualFileSystem _vfs;
		private static UInt32 _uid;
		private static UInt32 _gid;
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<UInt64, FileHandle> _handles = new();
		private static Int64 _nextHandle;

		private readonly String _mountPoint;
		private readonly List<IntPtr> _allocations = new();
		private IntPtr _channel;
		private IntPtr _fuse;
		private FuseNative.Operations* _operations;
		private Thread _loopThread;
		private Int32 _disposed;

		public FuseFileSystem(VirtualFileSystem vfs, String mountPoint)
		{
			if (Interlocked.CompareExchange(ref _vfs, vfs, null) != null)
				throw new InvalidOperationException("Only one FUSE mount per process is supported");

			FuseNative.EnsureInitialized();

			this._mountPoint = mountPoint;

			_uid = FuseNative.GetUid();
			_gid = FuseNative.GetGid();

			try
			{
				this.Mount(vfs);
			}
			catch
			{
				this.Dispose();
				throw;
			}
		}

		private void Mount(VirtualFileSystem vfs)
		{
			var argv = new[]
			{
				"unp4k.fs",
				"-o", "rdonly",
				"-o", $"volname={vfs.VolumeLabel}",
				"-o", $"fsname={vfs.FileSystemName}",
			};

			var argvPtr = (IntPtr*)this.Alloc(sizeof(IntPtr) * (argv.Length + 1));
			for (var i = 0; i < argv.Length; i++)
			{
				var str = Marshal.StringToCoTaskMemUTF8(argv[i]);
				this._allocations.Add(str);
				argvPtr[i] = str;
			}
			argvPtr[argv.Length] = IntPtr.Zero;

			var args = (FuseNative.Args*)this.Alloc(sizeof(FuseNative.Args));
			args->argc = argv.Length;
			args->argv = (IntPtr)argvPtr;
			args->allocated = 0;

			this._operations = (FuseNative.Operations*)this.Alloc(sizeof(FuseNative.Operations));
			this._operations->getattr = &GetAttr;
			this._operations->open = &Open;
			this._operations->read = &Read;
			this._operations->release = &Release;
			this._operations->statfs = &StatFs;
			this._operations->opendir = &OpenDir;
			this._operations->readdir = &ReadDir;

			this._channel = FuseNative.Mount(this._mountPoint, args);
			if (this._channel == IntPtr.Zero)
				throw new InvalidOperationException($"fuse_mount failed for {this._mountPoint}");

			this._fuse = FuseNative.New(this._channel, args, this._operations, (UIntPtr)sizeof(FuseNative.Operations), IntPtr.Zero);
			if (this._fuse == IntPtr.Zero)
				throw new InvalidOperationException("fuse_new failed");

			var fuse = this._fuse;
			this._loopThread = new Thread(() => FuseNative.LoopMt(fuse))
			{
				IsBackground = true,
				Name = "FUSE loop",
			};
			this._loopThread.Start();
		}

		private IntPtr Alloc(Int32 size)
		{
			var ptr = (IntPtr)NativeMemory.AllocZeroed((UIntPtr)size);
			this._allocations.Add(ptr);
			return ptr;
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref this._disposed, 1) != 0) return;

			if (this._fuse != IntPtr.Zero) FuseNative.Exit(this._fuse);
			if (this._channel != IntPtr.Zero) FuseNative.Unmount(this._mountPoint, this._channel);

			this._loopThread?.Join(TimeSpan.FromSeconds(10));

			FuseStats.Print();

			if (this._fuse != IntPtr.Zero) FuseNative.Destroy(this._fuse);

			foreach (var ptr in this._allocations)
			{
				// Strings came from CoTaskMem, everything else from NativeMemory; on Unix both are malloc/free.
				NativeMemory.Free((void*)ptr);
			}
			this._allocations.Clear();

			Interlocked.Exchange(ref _vfs, null);
		}

		#region callbacks

		private static String GetPath(Byte* path) => Marshal.PtrToStringUTF8((IntPtr)path) ?? String.Empty;

		private static void FillTimes(FuseNative.Stat* st)
		{
			var ts = _vfs.Timestamp == DateTime.MinValue ? DateTimeOffset.UnixEpoch : new DateTimeOffset(DateTime.SpecifyKind(_vfs.Timestamp, DateTimeKind.Utc));
			var spec = new FuseNative.Timespec { tv_sec = ts.ToUnixTimeSeconds() };

			st->st_atimespec = spec;
			st->st_mtimespec = spec;
			st->st_ctimespec = spec;
			st->st_birthtimespec = spec;
		}

		[UnmanagedCallersOnly]
		private static Int32 GetAttr(Byte* pathPtr, FuseNative.Stat* st)
		{
			using var _ = FuseStats.Track(FuseStats.Op.GetAttr);
			try
			{
				*st = default;

				var path = GetPath(pathPtr).Trim('/');

				st->st_uid = _uid;
				st->st_gid = _gid;
				st->st_blksize = 4096;
				FillTimes(st);

				if (_vfs.GetDirectoryNode(path) != null)
				{
					st->st_mode = FuseNative.S_IFDIR | 0b101_101_101; // 0555
					st->st_nlink = 2;
					return 0;
				}

				var file = _vfs.GetFileNode(path);
				if (file == null) return -FuseNative.ENOENT;

				st->st_mode = FuseNative.S_IFREG | 0b100_100_100; // 0444
				st->st_nlink = 1;
				st->st_size = _vfs.GetLength(file);
				st->st_blocks = (st->st_size + 511) / 512;
				return 0;
			}
			catch (Exception ex)
			{
				LogError(nameof(GetAttr), ex, GetPath(pathPtr));
				return -FuseNative.EIO;
			}
		}

		[UnmanagedCallersOnly]
		private static Int32 Open(Byte* pathPtr, FuseNative.FileInfo* fi)
		{
			using var _ = FuseStats.Track(FuseStats.Op.Open);
			try
			{
				if ((fi->flags & FuseNative.O_ACCMODE) != 0) return -FuseNative.EROFS;

				var path = GetPath(pathPtr).Trim('/');
				var file = _vfs.GetFileNode(path);
				if (file != null)
				{
					var id = (UInt64)Interlocked.Increment(ref _nextHandle);
					_handles[id] = new FileHandle(file);
					fi->fh = id;
					return 0;
				}
				if (_vfs.GetDirectoryNode(path) != null) return -FuseNative.EISDIR;
				return -FuseNative.ENOENT;
			}
			catch (Exception ex)
			{
				LogError(nameof(Open), ex);
				return -FuseNative.EIO;
			}
		}

		[UnmanagedCallersOnly]
		private static Int32 Read(Byte* pathPtr, Byte* buffer, UIntPtr size, Int64 offset, FuseNative.FileInfo* fi)
		{
			using var _ = FuseStats.Track(FuseStats.Op.Read);
			try
			{
				var target = new Span<Byte>(buffer, (Int32)Math.Min((UInt64)size, Int32.MaxValue));

				if (fi != null && _handles.TryGetValue(fi->fh, out var handle))
				{
					return _vfs.Read(handle.Node, handle, offset, target);
				}

				// No handle from open(): read through a temporary one
				var file = _vfs.GetFileNode(GetPath(pathPtr).Trim('/'));
				if (file == null) return -FuseNative.ENOENT;

				using var temporary = new FileHandle(file);
				return _vfs.Read(file, temporary, offset, target);
			}
			catch (Exception ex)
			{
				LogError(nameof(Read), ex, GetPath(pathPtr));
				return -FuseNative.EIO;
			}
		}

		[UnmanagedCallersOnly]
		private static Int32 Release(Byte* pathPtr, FuseNative.FileInfo* fi)
		{
			if (fi != null && _handles.TryRemove(fi->fh, out var handle)) handle.Dispose();
			return 0;
		}

		[UnmanagedCallersOnly]
		private static Int32 OpenDir(Byte* pathPtr, FuseNative.FileInfo* fi)
		{
			using var _ = FuseStats.Track(FuseStats.Op.OpenDir);
			try
			{
				return _vfs.GetDirectoryNode(GetPath(pathPtr).Trim('/')) != null ? 0 : -FuseNative.ENOENT;
			}
			catch (Exception ex)
			{
				LogError(nameof(OpenDir), ex);
				return -FuseNative.EIO;
			}
		}

		[UnmanagedCallersOnly]
		private static Int32 ReadDir(Byte* pathPtr, IntPtr buf, delegate* unmanaged<IntPtr, Byte*, FuseNative.Stat*, Int64, Int32> filler, Int64 offset, FuseNative.FileInfo* fi)
		{
			using var _ = FuseStats.Track(FuseStats.Op.ReadDir);
			try
			{
				var directory = _vfs.GetDirectoryNode(GetPath(pathPtr).Trim('/'));
				if (directory == null) return -FuseNative.ENOENT;

				// A listing is usually followed by a stat of every entry, so start generating sizes now
				_vfs.Prefetch(directory);

				AddEntry(buf, filler, ".");
				AddEntry(buf, filler, "..");

				foreach (var name in directory.Children.Keys)
				{
					if (AddEntry(buf, filler, name) != 0) break; // buffer full
				}

				return 0;
			}
			catch (Exception ex)
			{
				LogError(nameof(ReadDir), ex);
				return -FuseNative.EIO;
			}
		}

		private static Int32 AddEntry(IntPtr buf, delegate* unmanaged<IntPtr, Byte*, FuseNative.Stat*, Int64, Int32> filler, String name)
		{
			var byteCount = Encoding.UTF8.GetByteCount(name);
			Span<Byte> bytes = byteCount < 512 ? stackalloc Byte[byteCount + 1] : new Byte[byteCount + 1];
			Encoding.UTF8.GetBytes(name, bytes);
			bytes[byteCount] = 0;

			fixed (Byte* namePtr = bytes)
			{
				return filler(buf, namePtr, null, 0);
			}
		}

		[UnmanagedCallersOnly]
		private static Int32 StatFs(Byte* pathPtr, FuseNative.StatVfs* st)
		{
			using var _ = FuseStats.Track(FuseStats.Op.StatFs);
			*st = default;

			const UInt32 blockSize = 4096;
			var blocks = (UInt64)Math.Max(0, _vfs.VolumeSize) / blockSize;

			st->f_bsize = blockSize;
			st->f_frsize = blockSize;
			st->f_blocks = (UInt32)Math.Min(blocks, UInt32.MaxValue);
			st->f_bfree = 0;
			st->f_bavail = 0;
			st->f_files = 0;
			st->f_ffree = 0;
			st->f_favail = 0;
			st->f_flag = FuseNative.ST_RDONLY | FuseNative.ST_NOSUID;
			st->f_namemax = 255;
			return 0;
		}

		private static void LogError(String operation, Exception ex, String path = null)
		{
			Console.Error.WriteLine($"[FUSE] {operation} failed for {path ?? "?"}: {ex}");
		}

		#endregion
	}
}
