using System.Runtime.CompilerServices;

namespace unp4k.archive.tests;

internal static class TestSetup
{
	/// <summary>
	/// Keep test caches out of the user's real cache folder
	/// </summary>
	[ModuleInitializer]
	internal static void Initialise() => DecodedCache.Directory = Path.Combine(Path.GetTempPath(), "unp4k-test-cache-" + Environment.ProcessId);
}
