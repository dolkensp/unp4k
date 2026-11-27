using Avalonia;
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
			var viewModel = new MainWindowViewModel();
			desktop.MainWindow = new MainWindow { DataContext = viewModel };
			desktop.Exit += (_, _) => viewModel.Dispose();

			// Open a file passed on the command line (or dropped on the executable)
			var path = desktop.Args?.FirstOrDefault(File.Exists);
			if (path != null) _ = viewModel.OpenAsync(path);
		}

		base.OnFrameworkInitializationCompleted();
	}
}
