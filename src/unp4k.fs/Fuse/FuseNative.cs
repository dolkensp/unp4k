using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace unp4k.fs.Fuse
{
	/// <summary>
	/// Minimal P/Invoke surface for the libfuse 2.9 high-level API, as shipped by FUSE-T and macFUSE.
	/// Struct layouts match the macOS (LP64, __APPLE__) headers.
	/// </summary>
	internal static unsafe class FuseNative
	{
		internal const String LibraryName = "fuse";

		private static readonly String[] MacCandidates =
		[
			"/usr/local/lib/libfuse-t.dylib", // FUSE-T (kext-less, NFS backed)
			"libfuse-t.dylib",
			"/usr/local/lib/libfuse.2.dylib", // macFUSE
			"libfuse.2.dylib",
		];

		static FuseNative()
		{
			NativeLibrary.SetDllImportResolver(typeof(FuseNative).Assembly, Resolve);
		}

		/// <summary>Forces the static constructor (and thus the resolver registration) to run.</summary>
		internal static void EnsureInitialized() { }

		private static IntPtr Resolve(String libraryName, Assembly assembly, DllImportSearchPath? searchPath)
		{
			if (libraryName != LibraryName) return IntPtr.Zero;

			foreach (var candidate in MacCandidates)
			{
				if (NativeLibrary.TryLoad(candidate, out var handle)) return handle;
			}

			throw new DllNotFoundException(
				"Unable to locate a FUSE library. Install FUSE-T (brew install macos-fuse-t/homebrew-cask/fuse-t) or macFUSE.");
		}

		internal static Boolean IsAvailable()
		{
			foreach (var candidate in MacCandidates)
			{
				if (NativeLibrary.TryLoad(candidate, out var handle))
				{
					NativeLibrary.Free(handle);
					return true;
				}
			}

			return false;
		}

		#region errno (Darwin)

		internal const Int32 ENOENT = 2;
		internal const Int32 EIO = 5;
		internal const Int32 EACCES = 13;
		internal const Int32 ENOTDIR = 20;
		internal const Int32 EISDIR = 21;
		internal const Int32 EROFS = 30;

		#endregion

		#region mode / flags

		internal const UInt16 S_IFDIR = 0x4000;
		internal const UInt16 S_IFREG = 0x8000;
		internal const Int32 O_ACCMODE = 0x3;
		internal const UInt64 ST_RDONLY = 0x1;
		internal const UInt64 ST_NOSUID = 0x2;

		#endregion

		#region structs

		[StructLayout(LayoutKind.Sequential)]
		internal struct Timespec
		{
			public Int64 tv_sec;
			public Int64 tv_nsec;
		}

		/// <summary>Darwin <c>struct stat</c> (64-bit inode variant).</summary>
		[StructLayout(LayoutKind.Explicit, Size = 144)]
		internal struct Stat
		{
			[FieldOffset(0)] public Int32 st_dev;
			[FieldOffset(4)] public UInt16 st_mode;
			[FieldOffset(6)] public UInt16 st_nlink;
			[FieldOffset(8)] public UInt64 st_ino;
			[FieldOffset(16)] public UInt32 st_uid;
			[FieldOffset(20)] public UInt32 st_gid;
			[FieldOffset(24)] public Int32 st_rdev;
			[FieldOffset(32)] public Timespec st_atimespec;
			[FieldOffset(48)] public Timespec st_mtimespec;
			[FieldOffset(64)] public Timespec st_ctimespec;
			[FieldOffset(80)] public Timespec st_birthtimespec;
			[FieldOffset(96)] public Int64 st_size;
			[FieldOffset(104)] public Int64 st_blocks;
			[FieldOffset(112)] public Int32 st_blksize;
			[FieldOffset(116)] public UInt32 st_flags;
			[FieldOffset(120)] public UInt32 st_gen;
		}

		/// <summary>Darwin <c>struct statvfs</c> (fsblkcnt_t / fsfilcnt_t are 32-bit).</summary>
		[StructLayout(LayoutKind.Explicit, Size = 64)]
		internal struct StatVfs
		{
			[FieldOffset(0)] public UInt64 f_bsize;
			[FieldOffset(8)] public UInt64 f_frsize;
			[FieldOffset(16)] public UInt32 f_blocks;
			[FieldOffset(20)] public UInt32 f_bfree;
			[FieldOffset(24)] public UInt32 f_bavail;
			[FieldOffset(28)] public UInt32 f_files;
			[FieldOffset(32)] public UInt32 f_ffree;
			[FieldOffset(36)] public UInt32 f_favail;
			[FieldOffset(40)] public UInt64 f_fsid;
			[FieldOffset(48)] public UInt64 f_flag;
			[FieldOffset(56)] public UInt64 f_namemax;
		}

		/// <summary><c>struct fuse_file_info</c> (libfuse 2.9).</summary>
		[StructLayout(LayoutKind.Explicit, Size = 40)]
		internal struct FileInfo
		{
			[FieldOffset(0)] public Int32 flags;
			[FieldOffset(8)] public UInt64 fh_old;
			[FieldOffset(16)] public Int32 writepage;
			[FieldOffset(20)] public UInt32 bitfields; // direct_io:1, keep_cache:1, flush:1, nonseekable:1, ...
			[FieldOffset(24)] public UInt64 fh;
			[FieldOffset(32)] public UInt64 lock_owner;
		}

		[StructLayout(LayoutKind.Sequential)]
		internal struct Args
		{
			public Int32 argc;
			public IntPtr argv;
			public Int32 allocated;
		}

		/// <summary>
		/// <c>struct fuse_operations</c> (libfuse 2.9, __APPLE__ variant). Unused entries stay null.
		/// </summary>
		[StructLayout(LayoutKind.Sequential)]
		internal struct Operations
		{
			public delegate* unmanaged<Byte*, Stat*, Int32> getattr;
			public IntPtr readlink;
			public IntPtr getdir;
			public IntPtr mknod;
			public IntPtr mkdir;
			public IntPtr unlink;
			public IntPtr rmdir;
			public IntPtr symlink;
			public IntPtr rename;
			public IntPtr link;
			public IntPtr chmod;
			public IntPtr chown;
			public IntPtr truncate;
			public IntPtr utime;
			public delegate* unmanaged<Byte*, FileInfo*, Int32> open;
			public delegate* unmanaged<Byte*, Byte*, UIntPtr, Int64, FileInfo*, Int32> read;
			public IntPtr write;
			public delegate* unmanaged<Byte*, StatVfs*, Int32> statfs;
			public IntPtr flush;
			public delegate* unmanaged<Byte*, FileInfo*, Int32> release;
			public IntPtr fsync;
			public IntPtr setxattr;
			public IntPtr getxattr;
			public IntPtr listxattr;
			public IntPtr removexattr;
			public delegate* unmanaged<Byte*, FileInfo*, Int32> opendir;
			public delegate* unmanaged<Byte*, IntPtr, delegate* unmanaged<IntPtr, Byte*, Stat*, Int64, Int32>, Int64, FileInfo*, Int32> readdir;
			public IntPtr releasedir;
			public IntPtr fsyncdir;
			public IntPtr init;
			public IntPtr destroy;
			public IntPtr access;
			public IntPtr create;
			public IntPtr ftruncate;
			public IntPtr fgetattr;
			public IntPtr @lock;
			public IntPtr utimens;
			public IntPtr bmap;
			public UInt32 flags; // flag_nullpath_ok:1, flag_nopath:1, flag_utime_omit_ok:1, reserved:29
			public IntPtr ioctl;
			public IntPtr poll;
			public IntPtr write_buf;
			public IntPtr read_buf;
			public IntPtr flock;
			public IntPtr fallocate;
			public IntPtr reserved00;
			public IntPtr reserved01;
			public IntPtr renamex;
			public IntPtr statfs_x;
			public IntPtr setvolname;
			public IntPtr exchange;
			public IntPtr getxtimes;
			public IntPtr setbkuptime;
			public IntPtr setchgtime;
			public IntPtr setcrtime;
			public IntPtr chflags;
			public IntPtr setattr_x;
			public IntPtr fsetattr_x;
		}

		#endregion

		#region functions

		[DllImport(LibraryName, EntryPoint = "fuse_mount")]
		internal static extern IntPtr Mount([MarshalAs(UnmanagedType.LPUTF8Str)] String mountpoint, Args* args);

		[DllImport(LibraryName, EntryPoint = "fuse_new")]
		internal static extern IntPtr New(IntPtr channel, Args* args, Operations* op, UIntPtr opSize, IntPtr userData);

		[DllImport(LibraryName, EntryPoint = "fuse_loop")]
		internal static extern Int32 Loop(IntPtr fuse);

		[DllImport(LibraryName, EntryPoint = "fuse_loop_mt")]
		internal static extern Int32 LoopMt(IntPtr fuse);

		[DllImport(LibraryName, EntryPoint = "fuse_exit")]
		internal static extern void Exit(IntPtr fuse);

		[DllImport(LibraryName, EntryPoint = "fuse_unmount")]
		internal static extern void Unmount([MarshalAs(UnmanagedType.LPUTF8Str)] String mountpoint, IntPtr channel);

		[DllImport(LibraryName, EntryPoint = "fuse_destroy")]
		internal static extern void Destroy(IntPtr fuse);

		[DllImport("libc", EntryPoint = "getuid")]
		internal static extern UInt32 GetUid();

		[DllImport("libc", EntryPoint = "getgid")]
		internal static extern UInt32 GetGid();

		#endregion
	}
}
