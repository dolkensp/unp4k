using System.Text.Json;
using System.Text.Json.Serialization;

namespace unp4k.gui;

/// <summary>
/// What the app remembers between sessions: recent files, the window, the preview's choices and
/// the layout. Stored as JSON in the user's application data folder (UNP4K_SETTINGS overrides the
/// path).
/// </summary>
public sealed class AppSettings
{
	public const Int32 MaxRecentFiles = 10;

	public List<String> RecentFiles { get; set; } = new();
	public Double? WindowWidth { get; set; }
	public Double? WindowHeight { get; set; }
	public Int32? WindowX { get; set; }
	public Int32? WindowY { get; set; }
	public Boolean WindowMaximized { get; set; }
	public String? ViewMode { get; set; }
	public Boolean PreferGpu { get; set; } = true;
	public Boolean AutoOrbit { get; set; }
	public Boolean DecodeContents { get; set; } = true;
	public Boolean ShowMemory { get; set; }
	public Boolean IncludeLoadout { get; set; }
	public Boolean IncludeInteriors { get; set; }

	/// <summary>
	/// The 3D view lights ships with their interior lights (when the interior is shown)
	/// </summary>
	public Boolean ShowLights { get; set; } = true;

	/// <summary>
	/// How bright the 3D view draws interior lights (1: as authored)
	/// </summary>
	public Double LightBrightness { get; set; } = 1;

	/// <summary>
	/// glTF exports rig the model and include its animations (with their sounds beside it)
	/// </summary>
	public Boolean ExportAnimations { get; set; } = true;

	/// <summary>
	/// The export dialog's last choices: the format, interior lights, animation sounds, the mesh
	/// layout and the largest texture side
	/// </summary>
	public String? ExportFormat { get; set; }
	public Boolean ExportLights { get; set; } = true;
	public Boolean ExportSounds { get; set; } = true;
	public String? ExportLayout { get; set; }
	public Int32 ExportTextureSize { get; set; } = 4096;

	/// <summary>
	/// Blend the game database's records into Data (the game sees them as one file system)
	/// </summary>
	public Boolean BlendDatabase { get; set; }

	/// <summary>
	/// Weak pointers in game database records name their target by its owner's path
	/// </summary>
	public Boolean WeakPointerPaths { get; set; }

	/// <summary>
	/// The kinds of asset the folder tree is narrowed to (flags; 0: everything)
	/// </summary>
	public Int32 TreeFilter { get; set; }

	/// <summary>
	/// The one-time tip after the first file opened has been shown
	/// </summary>
	public Boolean SeenTip { get; set; }
	public Boolean AutoPlayAudio { get; set; }
	public Boolean LoopAudio { get; set; }
	public Boolean WordWrap { get; set; }
	public Boolean AnimationInPlace { get; set; } = true;

	/// <summary>
	/// The animation composer's height and its clip list's width, as last left (null: defaults)
	/// </summary>
	public Double? ComposerHeight { get; set; }
	public Double? ComposerListWidth { get; set; }
	public Boolean AnimationSound { get; set; } = true;
	public Double AnimationSpeed { get; set; } = 1.0;
	public String SortColumn { get; set; } = "Name";
	public Boolean SortAscending { get; set; } = true;
	public Boolean ShowExplorer { get; set; } = true;
	public Boolean ShowPreview { get; set; } = true;
	public Double? ExplorerProportion { get; set; }
	public Double? PreviewProportion { get; set; }
	public Dictionary<String, Double> ColumnWidths { get; set; } = new();
	public List<String> HiddenColumns { get; set; } = new();

	[JsonIgnore]
	public String? Path { get; private set; }

	public static String DefaultPath => Environment.GetEnvironmentVariable("UNP4K_SETTINGS") is { Length: > 0 } path
		? path
		: System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "unp4k", "settings.json");

	public static AppSettings Load(String? path = null)
	{
		path ??= DefaultPath;
		AppSettings? settings = null;

		try
		{
			if (File.Exists(path)) settings = JsonSerializer.Deserialize(File.ReadAllText(path), AppSettingsJson.Default.AppSettings);
		}
		catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
		{
			// A damaged or unreadable file starts afresh
		}

		settings ??= new AppSettings();
		settings.Path = path;
		settings.RecentFiles.RemoveAll(String.IsNullOrWhiteSpace);
		return settings;
	}

	public void Save()
	{
		if (this.Path == null) return;

		try
		{
			Directory.CreateDirectory(System.IO.Path.GetDirectoryName(this.Path)!);
			File.WriteAllText(this.Path, JsonSerializer.Serialize(this, AppSettingsJson.Default.AppSettings));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// Settings are a convenience: never fail because they can't be written
		}
	}

	/// <summary>
	/// Puts a file at the top of the recent list
	/// </summary>
	public void AddRecent(String path)
	{
		path = System.IO.Path.GetFullPath(path);
		this.RecentFiles.RemoveAll(p => String.Equals(p, path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
		this.RecentFiles.Insert(0, path);
		if (this.RecentFiles.Count > MaxRecentFiles) this.RecentFiles.RemoveRange(MaxRecentFiles, this.RecentFiles.Count - MaxRecentFiles);
	}

	/// <summary>
	/// Data.p4k in the usual Star Citizen install folders that exist on this machine
	/// </summary>
	public static IReadOnlyList<String> FindInstalls()
	{
		var roots = new List<String>();

		if (OperatingSystem.IsWindows())
		{
			foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
			{
				roots.Add(System.IO.Path.Combine(drive.RootDirectory.FullName, "Program Files", "Roberts Space Industries", "StarCitizen"));
				roots.Add(System.IO.Path.Combine(drive.RootDirectory.FullName, "Roberts Space Industries", "StarCitizen"));
				roots.Add(System.IO.Path.Combine(drive.RootDirectory.FullName, "StarCitizen"));
			}
		}
		else
		{
			var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			roots.Add(System.IO.Path.Combine(home, "Games", "star-citizen", "drive_c", "Program Files", "Roberts Space Industries", "StarCitizen"));
			roots.Add(System.IO.Path.Combine(home, ".wine", "drive_c", "Program Files", "Roberts Space Industries", "StarCitizen"));
		}

		var found = new List<String>();
		foreach (var root in roots)
		{
			try
			{
				if (!Directory.Exists(root)) continue;
				foreach (var channel in Directory.EnumerateDirectories(root))
				{
					var p4k = System.IO.Path.Combine(channel, "Data.p4k");
					if (File.Exists(p4k)) found.Add(p4k);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}

		return found;
	}
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJson : JsonSerializerContext
{
}
