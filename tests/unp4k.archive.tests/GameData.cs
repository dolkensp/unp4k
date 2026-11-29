namespace unp4k.archive.tests;

/// <summary>
/// The real game files some tests check against, wherever they are on this machine (never in the
/// repo: they are CIG's). Tests that need one skip without it.
/// </summary>
public static class GameData
{
	/// <summary>
	/// A Data.p4k: UNP4K_LARGE_ARCHIVE
	/// </summary>
	public static String? Archive => Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE") is { } path && File.Exists(path) ? path : null;

	/// <summary>
	/// A Game2.dcb: UNP4K_GAME_DCB, or the one beside UNP4K_LARGE_ARCHIVE (where the game keeps it)
	/// </summary>
	public static String? Dcb
	{
		get
		{
			if (Environment.GetEnvironmentVariable("UNP4K_GAME_DCB") is { } path && File.Exists(path)) return path;
			if (Archive is { } archive && Path.Combine(Path.GetDirectoryName(archive)!, "Game2.dcb") is var beside && File.Exists(beside)) return beside;
			return null;
		}
	}

	public const String DcbSkip = "Set UNP4K_GAME_DCB to a Game2.dcb (or UNP4K_LARGE_ARCHIVE to a Data.p4k with Game2.dcb beside it) to run";
}
