using Avalonia.Controls;
using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

/// <summary>
/// Chooses how to export models: the format, what goes in and how (see <see cref="ExportDialogViewModel"/>)
/// </summary>
public partial class ExportDialog : Window
{
	public ExportDialog()
	{
		this.InitializeComponent();

		this.ExportButton.Click += (_, _) => this.Close((this.DataContext as ExportDialogViewModel)?.Options);
		this.CancelButton.Click += (_, _) => this.Close(null);
	}

	/// <summary>
	/// Asks how to export; the options chosen, or null if cancelled
	/// </summary>
	public static Task<ExportOptions?> AskAsync(Window owner, ExportDialogViewModel model) =>
		new ExportDialog { DataContext = model }.ShowDialog<ExportOptions?>(owner);
}
