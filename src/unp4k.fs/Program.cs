using DokanNet;
using DokanNet.Logging;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using unforge;
using unp4k.archive;
using unp4k.fs.Fuse;

namespace unp4k.fs
{
	internal class Program
	{
		static void Main(string[] args)
		{
			// --raw serves files exactly as stored (no CryXML conversion, no DataForge records)
			var raw = args.Any(a => a.Equals("--raw", StringComparison.OrdinalIgnoreCase));
			args = args.Where(a => !a.Equals("--raw", StringComparison.OrdinalIgnoreCase)).ToArray();

			// Debugging convenience
			if (args.Length == 0) args = [@"Data.p4k"];

			var filePath = args.FirstOrDefault();
			var cleanupWorkspaceDirectory = false;
			var workspaceDirectory = Path.GetFullPath(args.Skip(1).FirstOrDefault(Path.Combine(Path.ChangeExtension(filePath, "unp4k"))), Environment.CurrentDirectory);

			if (!File.Exists(filePath)) throw new FileNotFoundException($"Unable to find file at path {filePath}");

			try
			{
				Console.WriteLine($"Creating virtual filesystem from {filePath}...");

				using var vfs = GetFileSystem(filePath, raw);

				if (Path.GetFullPath(workspaceDirectory) == Path.GetPathRoot(workspaceDirectory))
				{
					if (DriveInfo.GetDrives().Where(d => d.Name == Path.GetPathRoot(workspaceDirectory)).Any())
						throw new InvalidOperationException("Refusing to mount to root of existing drive");
				}
				else if (Directory.Exists(workspaceDirectory))
				{
					try
					{
						if (Directory.GetFileSystemEntries(workspaceDirectory).Length > 0)
						{
							throw new Exception($"Refusing to mount to non-empty directory {workspaceDirectory}");
						}
					}
					catch (IOException)
					{
						cleanupWorkspaceDirectory = true;
						Directory.Delete(workspaceDirectory);
						Directory.CreateDirectory(workspaceDirectory);
					}
				}
				else
				{
					cleanupWorkspaceDirectory = true;
					Directory.CreateDirectory(workspaceDirectory);
				}

				if (String.IsNullOrWhiteSpace(workspaceDirectory)) throw new Exception("Unable to resolve workspace");

				Console.WriteLine($"File system created. Mounting filesystem to {workspaceDirectory}...");
				Console.WriteLine();

				using var mount = MountFileSystem(vfs, workspaceDirectory);

				vfs.Start(DataForgeFileSystem.PrefetchWorkers, backgroundIndexing: true);

				// Unmount before the process dies (Ctrl-C, terminal closed, kill), otherwise the mount point is left stale.
				// The process then terminates as it normally would for that signal.
				void Shutdown(PosixSignalContext context)
				{
					mount.Dispose();
					vfs.Dispose();
					if (cleanupWorkspaceDirectory) TryDeleteDirectory(workspaceDirectory);
				}

				using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, Shutdown);
				using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Shutdown);
				using var sighup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Shutdown);
				using var sigquit = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, Shutdown);

				// No keyboard (a service, a container, a background job): stay mounted until a signal
				if (Console.IsInputRedirected)
				{
					Console.WriteLine($"unp4k Filesystem mounted at {workspaceDirectory}. Stop it (Ctrl+C, or kill {Environment.ProcessId}) to unmount.");
					Thread.Sleep(Timeout.Infinite);
				}

				{
					// TODO: Put a menu system here for unmounting, remounting, etc.

					var loop = true;

					do
					{
						var blank = new string(' ', Console.WindowWidth);
						Console.CursorVisible = false;

						Console.SetCursorPosition(0, 0);
						Console.WriteLine("unp4k Filesystem mounted. Press the corresponding key to adjust settings, or Q / ESC to quit:");
						Console.Write(blank);
						Console.WriteLine($"1: Adjust Max Reference Depth ({DataForge.MaxReferenceDepth})");
						Console.WriteLine($"2: Adjust Max Pointer Depth   ({DataForge.MaxPointerDepth})");
						Console.WriteLine($"3: Adjust Max Nodes           ({DataForge.MaxNodes})");
						Console.Write(blank);
						var (known, total) = vfs.IndexProgress;
						Console.WriteLine(total == 0 ? "" : $"Record sizes indexed: {known:N0} / {total:N0} (press any other key to refresh)");
						Console.Write(blank);
						Console.WriteLine("Q / ESC: Quit");
						var position = Console.GetCursorPosition();
						Console.Write(blank);
						Console.Write(blank);
						Console.Write(blank);
						Console.Write(blank);
						Console.Write(blank);
						Console.Write(blank);
						Console.Write(blank);
						Console.SetCursorPosition(position.Left, position.Top);
						Console.CursorVisible = false;

						var key = Console.ReadKey();

						switch (key.Key)
						{
							case ConsoleKey.D1:
							case ConsoleKey.NumPad1:
								Console.WriteLine();
								Console.WriteLine("Max Reference Depth controls how deep nested references will be followed when reading data.");
								Console.WriteLine("Increasing this may result in longer read times and higher memory usage.");
								Console.WriteLine("The default is 1, but higher numbers may be useful if you often need to trace referenced data.");
								Console.WriteLine();
								Console.Write($"Enter new Max Reference Depth (Min: 1, Current: {DataForge.MaxReferenceDepth}, Max: 1000): ");
								if (Int32.TryParse(Console.ReadLine(), out var newRefDepth) && newRefDepth >= 1 && newRefDepth <= 1000)
								{
									DataForge.MaxReferenceDepth = newRefDepth;

									vfs.ClearCache();
								}
								break;
								case ConsoleKey.D2:
								case ConsoleKey.NumPad2:
								Console.WriteLine();
								Console.WriteLine("WARNING: Max Pointer Depth is a safety mechanism to control how deep recursive structures should go.");
								Console.WriteLine("         Increasing this should have no impact, but acts as a safety against data corruption.");
								Console.WriteLine();
								Console.Write($"Enter new Max Pointer Depth (Min: 10, Current: {DataForge.MaxPointerDepth}, Max: 1000):");
								if (Int32.TryParse(Console.ReadLine(), out var newPtrDepth) && newPtrDepth >= 10 && newPtrDepth <= 1000)
								{
									DataForge.MaxPointerDepth = newPtrDepth;

									vfs.ClearCache();
								}
								break;
								case ConsoleKey.D3:
								case ConsoleKey.NumPad3:
								Console.WriteLine();
								Console.WriteLine("WARNING: Max Nodes is a safety mechanism only, and should be large enough to fit all nodes in a file.");
								Console.WriteLine("         Only adjust this if you encounter errors in the XML output.");
								Console.WriteLine();
								Console.Write($"Enter new Max Nodes (Min: 1000, Current: {DataForge.MaxNodes}, Max: 1000000):");
								if (Int32.TryParse(Console.ReadLine(), out var newMaxNodes) && newMaxNodes >= 1000 && newMaxNodes <= 1000000)
								{
									DataForge.MaxNodes = newMaxNodes;

									vfs.ClearCache();
								}
								break;
							case ConsoleKey.Escape:
							case ConsoleKey.Q:
								loop = false;
								break;
						}
					} while (loop);
				}
			}
			finally
			{
				if (cleanupWorkspaceDirectory) TryDeleteDirectory(workspaceDirectory);
			}
		}

		private static void TryDeleteDirectory(String path)
		{
			try
			{
				if (Directory.Exists(path)) Directory.Delete(path);
			}
			catch (IOException ex)
			{
				Console.Error.WriteLine($"Unable to remove mount point {path}: {ex.Message}");
			}
		}

		private static IDisposable MountFileSystem(VirtualFileSystem vfs, String mountPoint)
		{
			if (OperatingSystem.IsWindows()) return MountDokan(vfs, mountPoint);

			if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
			{
				if (!FuseNative.IsAvailable())
					throw new PlatformNotSupportedException($"No FUSE library found. {FuseNative.InstallHint}");

				return new FuseFileSystem(vfs, mountPoint);
			}

			throw new PlatformNotSupportedException("unp4k.fs supports Windows (Dokan), macOS (FUSE-T / macFUSE) and Linux (libfuse 2)");
		}

		private static IDisposable MountDokan(VirtualFileSystem vfs, String mountPoint)
		{
			var dokanLogger = new ConsoleLogger("[Dokan] ");
			var dokan = new Dokan(dokanLogger);

			var dokanInstance = new DokanInstanceBuilder(dokan)
				.ConfigureOptions(options =>
				{
					options.Options = DokanOptions.WriteProtection; // DokanOptions.DebugMode | DokanOptions.StderrOutput;
					options.MountPoint = mountPoint;
				})
				.Build(vfs);

			return new DisposableGroup(dokanInstance, dokan, dokanLogger);
		}

		private sealed class DisposableGroup(params IDisposable[] items) : IDisposable
		{
			private Int32 _disposed;

			public void Dispose()
			{
				if (Interlocked.Exchange(ref this._disposed, 1) != 0) return;

				foreach (var item in items) item.Dispose();
			}
		}

		private static VirtualFileSystem GetFileSystem(string filePath, Boolean raw)
		{
			if (Path.GetExtension(filePath).Equals(".p4k", StringComparison.OrdinalIgnoreCase))
			{
				// Memory-mapped; one 8-byte index entry per file (see unp4k.archive)
				var p4k = P4kArchive.Open(filePath);

				var rootNode = CompressedFileSystem.BuildFileTree(p4k, raw);

				if (raw) Console.WriteLine("Raw mode: files are served exactly as stored (no CryXML conversion, no DataForge records).");

				// Raw files have their stored sizes, so there is nothing to cache
				return new VirtualFileSystem(rootNode, raw ? null : filePath)
				{
					VolumeLabel = "Star Citizen",
					FileSystemName = "P4K Compressed Archive",
					Timestamp = File.GetLastWriteTimeUtc(filePath),
					VolumeSize = new FileInfo(filePath).Length,
				};
			}

			if (Path.GetExtension(filePath).Equals(".dcb", StringComparison.OrdinalIgnoreCase))
			{
				if (raw) Console.WriteLine("--raw has no effect on a .dcb: its records only exist as converted XML.");

				Console.WriteLine($"Loading DataForge file from {filePath}...");

				var df = DataForge.Open(filePath);

				Console.WriteLine("DataForge file loaded. Creating virtual filesystem...");

				var readers = DataForgeFileSystem.CreateReaderPool(df, df.CreateReader);
				var rootNode = DataForgeFileSystem.BuildFileTree(df, readers);

				return new VirtualFileSystem(rootNode, filePath)
				{
					VolumeLabel = "Star Citizen",
					FileSystemName = $"DataForge {df.FileVersion}",
					Timestamp = File.GetLastWriteTimeUtc(filePath),
					VolumeSize = df.Length,
				};
			}

			throw new NotImplementedException("Unsupported file type for mounting");
		}
	}
}
