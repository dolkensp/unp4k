using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace unp4k.fs.Fuse
{
	/// <summary>
	/// Minimal P/Invoke surface for the libfuse 2.9 high-level API: FUSE-T or macFUSE on macOS,
	/// libfuse 2 (libfuse.so.2) on Linux. <c>struct stat</c> and <c>struct statvfs</c> differ by
	/// platform (macOS; Linux x64; Linux ARM64), so callbacks fill them through
	/// <see cref="FillStat"/> and <see cref="FillStatVfs"/>.
	/// </summary>
	internal static unsafe class FuseNative
	{
		internal const String LibraryName = "fuse";

		private static readonly String[] LinuxCandidates =
		[
			"libfuse.so.2",
			"/usr/lib/x86_64-linux-gnu/libfuse.so.2",
			"/lib/x86_64-linux-gnu/libfuse.so.2",
			"/usr/lib/aarch64-linux-gnu/libfuse.so.2",
			"/lib/aarch64-linux-gnu/libfuse.so.2",
			"/usr/lib64/libfuse.so.2",
			"/usr/lib/libfuse.so.2",
		];

		private static String[] Candidates => OperatingSystem.IsLinux() ? LinuxCandidates : MacCandidates;

		/// <summary>
		/// How to get a FUSE library on this platform
		/// </summary>
		internal static String InstallHint => OperatingSystem.IsLinux()
			? "Install libfuse 2 (Debian/Ubuntu: sudo apt install fuse libfuse2; Fedora: sudo dnf install fuse fuse-libs; Arch: sudo pacman -S fuse2)."
			: "Install FUSE-T (brew install macos-fuse-t/homebrew-cask/fuse-t) or macFUSE.";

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

			foreach (var candidate in Candidates)
			{
				if (NativeLibrary.TryLoad(candidate, out var handle)) return handle;
			}

			throw new DllNotFoundException($"Unable to locate a FUSE library. {InstallHint}");
		}

		internal static Boolean IsAvailable()
		{
			foreach (var candidate in Candidates)
			{
				if (NativeLibrary.TryLoad(candidate, out var handle))
				{
					NativeLibrary.Free(handle);
					return true;
				}
			}

			return false;
		}

		#region errno (the same values on Darwin and Linux)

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

		/// <summary>Linux x64 <c>struct stat</c> (glibc).</summary>
		[StructLayout(LayoutKind.Explicit, Size = 144)]
		internal struct LinuxStatX64
		{
			[FieldOffset(0)] public UInt64 st_dev;
			[FieldOffset(8)] public UInt64 st_ino;
			[FieldOffset(16)] public UInt64 st_nlink;
			[FieldOffset(24)] public UInt32 st_mode;
			[FieldOffset(28)] public UInt32 st_uid;
			[FieldOffset(32)] public UInt32 st_gid;
			[FieldOffset(40)] public UInt64 st_rdev;
			[FieldOffset(48)] public Int64 st_size;
			[FieldOffset(56)] public Int64 st_blksize;
			[FieldOffset(64)] public Int64 st_blocks;
			[FieldOffset(72)] public Timespec st_atim;
			[FieldOffset(88)] public Timespec st_mtim;
			[FieldOffset(104)] public Timespec st_ctim;
		}

		/// <summary>Linux ARM64 <c>struct stat</c> (the generic layout: glibc and musl).</summary>
		[StructLayout(LayoutKind.Explicit, Size = 128)]
		internal struct LinuxStatArm64
		{
			[FieldOffset(0)] public UInt64 st_dev;
			[FieldOffset(8)] public UInt64 st_ino;
			[FieldOffset(16)] public UInt32 st_mode;
			[FieldOffset(20)] public UInt32 st_nlink;
			[FieldOffset(24)] public UInt32 st_uid;
			[FieldOffset(28)] public UInt32 st_gid;
			[FieldOffset(32)] public UInt64 st_rdev;
			[FieldOffset(48)] public Int64 st_size;
			[FieldOffset(56)] public Int32 st_blksize;
			[FieldOffset(64)] public Int64 st_blocks;
			[FieldOffset(72)] public Timespec st_atim;
			[FieldOffset(88)] public Timespec st_mtim;
			[FieldOffset(104)] public Timespec st_ctim;
		}

		/// <summary>Linux 64-bit <c>struct statvfs</c> (glibc; the same on x64 and ARM64).</summary>
		[StructLayout(LayoutKind.Explicit, Size = 112)]
		internal struct LinuxStatVfs
		{
			[FieldOffset(0)] public UInt64 f_bsize;
			[FieldOffset(8)] public UInt64 f_frsize;
			[FieldOffset(16)] public UInt64 f_blocks;
			[FieldOffset(24)] public UInt64 f_bfree;
			[FieldOffset(32)] public UInt64 f_bavail;
			[FieldOffset(40)] public UInt64 f_files;
			[FieldOffset(48)] public UInt64 f_ffree;
			[FieldOffset(56)] public UInt64 f_favail;
			[FieldOffset(64)] public UInt64 f_fsid;
			[FieldOffset(72)] public UInt64 f_flag;
			[FieldOffset(80)] public UInt64 f_namemax;
		}

		/// <summary>
		/// Fills a <c>struct stat</c> in this platform's layout
		/// </summary>
		internal static void FillStat(void* st, Boolean directory, Int64 size, UInt32 uid, UInt32 gid, Int64 seconds)
		{
			var mode = (UInt32)(directory ? S_IFDIR | 0b101_101_101 : S_IFREG | 0b100_100_100); // 0555 / 0444
			var nlink = directory ? 2u : 1u;
			var blocks = (size + 511) / 512;
			var time = new Timespec { tv_sec = seconds };

			if (OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
			{
				var s = (LinuxStatArm64*)st;
				*s = default;
				s->st_mode = mode; s->st_nlink = nlink; s->st_uid = uid; s->st_gid = gid;
				s->st_size = size; s->st_blksize = 4096; s->st_blocks = blocks;
				s->st_atim = s->st_mtim = s->st_ctim = time;
			}
			else if (OperatingSystem.IsLinux())
			{
				var s = (LinuxStatX64*)st;
				*s = default;
				s->st_mode = mode; s->st_nlink = nlink; s->st_uid = uid; s->st_gid = gid;
				s->st_size = size; s->st_blksize = 4096; s->st_blocks = blocks;
				s->st_atim = s->st_mtim = s->st_ctim = time;
			}
			else
			{
				var s = (Stat*)st;
				*s = default;
				s->st_mode = (UInt16)mode; s->st_nlink = (UInt16)nlink; s->st_uid = uid; s->st_gid = gid;
				s->st_size = size; s->st_blksize = 4096; s->st_blocks = blocks;
				s->st_atimespec = s->st_mtimespec = s->st_ctimespec = s->st_birthtimespec = time;
			}
		}

		/// <summary>
		/// Fills a read-only <c>struct statvfs</c> in this platform's layout
		/// </summary>
		internal static void FillStatVfs(void* st, UInt64 blockSize, UInt64 blocks)
		{
			if (OperatingSystem.IsLinux())
			{
				var s = (LinuxStatVfs*)st;
				*s = default;
				s->f_bsize = s->f_frsize = blockSize;
				s->f_blocks = blocks;
				s->f_flag = ST_RDONLY | ST_NOSUID;
				s->f_namemax = 255;
			}
			else
			{
				var s = (StatVfs*)st;
				*s = default;
				s->f_bsize = s->f_frsize = blockSize;
				s->f_blocks = (UInt32)Math.Min(blocks, UInt32.MaxValue);
				s->f_flag = ST_RDONLY | ST_NOSUID;
				s->f_namemax = 255;
			}
		}

		/// <summary><c>struct fuse_file_info</c> (libfuse 2.9: the same on macOS and Linux).</summary>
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
		/// <c>struct fuse_operations</c> (libfuse 2.9). Linux's ends at <c>fallocate</c>; the __APPLE__
		/// variant goes on (see <see cref="OperationsSize"/>). Unused entries stay null.
		/// </summary>
		[StructLayout(LayoutKind.Sequential)]
		internal struct Operations
		{
			public delegate* unmanaged<Byte*, void*, Int32> getattr;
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
			public delegate* unmanaged<Byte*, void*, Int32> statfs;
			public IntPtr flush;
			public delegate* unmanaged<Byte*, FileInfo*, Int32> release;
			public IntPtr fsync;
			public IntPtr setxattr;
			public IntPtr getxattr;
			public IntPtr listxattr;
			public IntPtr removexattr;
			public delegate* unmanaged<Byte*, FileInfo*, Int32> opendir;
			public delegate* unmanaged<Byte*, IntPtr, delegate* unmanaged<IntPtr, Byte*, void*, Int64, Int32>, Int64, FileInfo*, Int32> readdir;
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

		/// <summary>
		/// The size of <c>struct fuse_operations</c> as this platform's libfuse has it
		/// </summary>
		internal static UIntPtr OperationsSize => OperatingSystem.IsLinux()
			? (UIntPtr)(Marshal.OffsetOf<Operations>(nameof(Operations.reserved00)).ToInt64())
			: (UIntPtr)sizeof(Operations);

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

		/// <summary>
		/// Parses a command line (program, mount point, options), mounts, and makes the filesystem
		/// (Linux: libfuse's own argument handling, rather than fuse_mount and fuse_new)
		/// </summary>
		[DllImport(LibraryName, EntryPoint = "fuse_setup")]
		internal static extern IntPtr Setup(Int32 argc, IntPtr* argv, Operations* op, UIntPtr opSize, IntPtr* mountpoint, Int32* multithreaded, IntPtr userData);

		[DllImport(LibraryName, EntryPoint = "fuse_get_session")]
		internal static extern IntPtr GetSession(IntPtr fuse);

		[DllImport(LibraryName, EntryPoint = "fuse_session_next_chan")]
		internal static extern IntPtr SessionNextChannel(IntPtr session, IntPtr channel);

		/// <summary>
		/// Takes away the signal handlers fuse_setup puts in (they would stop the loop on Ctrl+C but
		/// leave the mount behind: the program's own handlers unmount instead)
		/// </summary>
		[DllImport(LibraryName, EntryPoint = "fuse_remove_signal_handlers")]
		internal static extern void RemoveSignalHandlers(IntPtr session);

		[DllImport("libc", EntryPoint = "free")]
		internal static extern void Free(IntPtr pointer);

		[DllImport(LibraryName, EntryPoint = "fuse_destroy")]
		internal static extern void Destroy(IntPtr fuse);

		[DllImport("libc", EntryPoint = "getuid")]
		internal static extern UInt32 GetUid();

		[DllImport("libc", EntryPoint = "getgid")]
		internal static extern UInt32 GetGid();

		#endregion
	}
}
