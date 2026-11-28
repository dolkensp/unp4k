using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using unp4k.gui.ViewModels;
using unp4k.gui.Views;

namespace unp4k.gui;

public partial class App : Application
{
	public override void Initialize() => AvaloniaXamlLoader.Load(this);

	public override void OnFrameworkInitializationCompleted()
	{
		if (this.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
		{
			// Closing the main window ends the app, even with a pane floating in its own window
			desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

			var viewModel = new MainWindowViewModel();
			viewModel.UseSettings(AppSettings.Load());

			// Anything that slips through on the UI thread is reported, not fatal
			Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
			{
				if (e.Exception is OperationCanceledException) { e.Handled = true; return; }

				Console.Error.WriteLine(e.Exception);
				viewModel.Notify($"Something went wrong: {e.Exception.Message}", isError: true, details: new[] { e.Exception.ToString() });
				e.Handled = true;
			};
			desktop.MainWindow = new MainWindow { DataContext = viewModel };
			desktop.Exit += (_, _) =>
			{
				viewModel.Dispose();
				Views.AudioPlayer.Cleanup();
			};

			// Open a file passed on the command line (or dropped on the executable); a path inside it
			// after that is opened too ("Data.p4k Data/Objects/.../ship.cga")
			var path = desktop.Args?.FirstOrDefault(File.Exists);
			if (path != null) _ = OpenAsync(viewModel, path, desktop.Args!.SkipWhile(a => a != path).Skip(1).FirstOrDefault());
		}

		base.OnFrameworkInitializationCompleted();
	}

	private static async Task OpenAsync(MainWindowViewModel viewModel, String path, String? inside)
	{
		await viewModel.OpenAsync(path);
		if (String.IsNullOrEmpty(inside)) return;

		viewModel.AddressText = inside;
		await viewModel.GoToAddressAsync();
	}
}
