using Avalonia;

namespace unp4k.gui;

internal static class Program
{
	[STAThread]
	public static void Main(String[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

	public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
		.UsePlatformDetect()
		// macOS: compose with OpenGL first so the GPU model view (an OpenGL control) can share its
		// frames; Avalonia 12 prefers Metal, which the OpenGL control cannot draw into
		.With(new AvaloniaNativePlatformOptions { RenderingMode = new[] { AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.Software } })
		.WithInterFont()
		.LogToTrace();
}
