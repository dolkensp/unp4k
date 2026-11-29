using System.Diagnostics;
using System.Runtime.InteropServices;

namespace unp4k.gui.Views;

/// <summary>
/// Plays a WAV with the operating system's own player, so no audio library is needed: afplay on
/// macOS, PlaySound (winmm) on Windows, paplay or aplay on Linux. One sound at a time.
/// </summary>
public static partial class AudioPlayer
{
	private static Process? _process;
	private static String? _file;

	/// <summary>
	/// Whether a sound is (still) playing
	/// </summary>
	public static Boolean IsPlaying => OperatingSystem.IsWindows() ? _windowsPlaying != null && _windowsPlaying.Elapsed < _windowsLength : _process is { HasExited: false };

	private static Stopwatch? _windowsPlaying;
	private static TimeSpan _windowsLength;

	private static readonly Lock Gate = new();
	private static Int32 _generation;

	/// <summary>
	/// A ticket for the next sound: a Play with an older one (overtaken by a Stop or another Play
	/// while its WAV was prepared) does nothing
	/// </summary>
	public static Int32 NextGeneration() => Interlocked.Increment(ref _generation);

	public static void Play(Byte[] wav, TimeSpan length, Int32? generation = null)
	{
		lock (Gate)
		{
			if (generation is { } ticket && ticket != Volatile.Read(ref _generation)) return;
			PlayLocked(wav, length);
		}
	}

	private static void PlayLocked(Byte[] wav, TimeSpan length)
	{
		StopLocked();

		var file = _file = Path.Combine(Path.GetTempPath(), $"unp4k-preview-{Environment.ProcessId}.wav");
		File.WriteAllBytes(file, wav);

		if (OperatingSystem.IsWindows())
		{
			const UInt32 SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_FILENAME = 0x00020000;
			if (!PlaySound(file, IntPtr.Zero, SND_ASYNC | SND_NODEFAULT | SND_FILENAME)) throw new InvalidOperationException("Windows could not play the sound");
			_windowsPlaying = Stopwatch.StartNew();
			_windowsLength = length;
			return;
		}

		var player = OperatingSystem.IsMacOS() ? "afplay" : FindOnPath("paplay") ?? FindOnPath("aplay") ?? throw new InvalidOperationException("No audio player found (install pulseaudio-utils or alsa-utils)");
		_process = Process.Start(new ProcessStartInfo(player, $"\"{file}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true });
	}

	public static void Stop()
	{
		Interlocked.Increment(ref _generation);
		lock (Gate) StopLocked();
	}

	private static void StopLocked()
	{
		if (OperatingSystem.IsWindows())
		{
			if (_windowsPlaying != null) PlaySound(null, IntPtr.Zero, 0);
			_windowsPlaying = null;
		}

		try
		{
			if (_process is { HasExited: false }) _process.Kill();
		}
		catch (InvalidOperationException)
		{
		}

		_process = null;
	}

	/// <summary>
	/// Removes the temporary file (on exit)
	/// </summary>
	public static void Cleanup()
	{
		Stop();
		try { if (_file != null) File.Delete(_file); } catch (IOException) { }
	}

	private static String? FindOnPath(String name) =>
		(Environment.GetEnvironmentVariable("PATH") ?? String.Empty).Split(Path.PathSeparator).Select(dir => Path.Combine(dir, name)).FirstOrDefault(File.Exists);

	[LibraryImport("winmm.dll", EntryPoint = "PlaySoundW", StringMarshalling = StringMarshalling.Utf16)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial Boolean PlaySound(String? sound, IntPtr module, UInt32 flags);
}
