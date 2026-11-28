using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

/// <summary>
/// The file list
/// </summary>
public partial class FilesView : UserControl
{
	private MainWindowViewModel? _viewModel;

	public FilesView()
	{
		this.InitializeComponent();

		this.FileList.DoubleTapped += async (_, e) =>
		{
			if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>() != null && this._viewModel?.SelectedItem is { } item)
			{
				await this._viewModel.OpenItemAsync(item);
			}
		};

		this.FileList.KeyDown += async (_, e) =>
		{
			if (this._viewModel == null) return;

			switch (e.Key)
			{
				case Key.Enter when this._viewModel.SelectedItem is { } item:
					e.Handled = true;
					await this._viewModel.OpenItemAsync(item);
					break;

				// Show or hide nested companion files
				case Key.Right when this._viewModel.SelectedItem is { HasCompanions: true, IsExpanded: false } parent:
					e.Handled = true;
					parent.IsExpanded = true;
					break;

				case Key.Left when this._viewModel.SelectedItem is { } selected && (selected.IsExpanded || selected.IsNested):
					e.Handled = true;
					if (selected.IsExpanded) selected.IsExpanded = false;
					else selected.NestedUnder!.IsExpanded = false;
					break;

				case Key.Back:
					e.Handled = true;
					if (this._viewModel.UpCommand.CanExecute(null)) this._viewModel.UpCommand.Execute(null);
					break;
			}
		};

		// The window extracts what is selected here
		this.FileList.SelectionChanged += (_, _) =>
		{
			if (this._viewModel != null) this._viewModel.SelectedItems = this.FileList.SelectedItems?.OfType<ItemViewModel>().ToList() ?? new List<ItemViewModel>();
		};
	}

	protected override void OnDataContextChanged(EventArgs e)
	{
		base.OnDataContextChanged(e);

		if (this._viewModel != null) this._viewModel.PropertyChanged -= this.OnViewModelChanged;
		this._viewModel = this.DataContext as MainWindowViewModel;
		if (this._viewModel != null) this._viewModel.PropertyChanged += this.OnViewModelChanged;
	}

	private void OnViewModelChanged(Object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(MainWindowViewModel.SelectedItem) && this._viewModel!.SelectedItem is { } item)
		{
			Dispatcher.UIThread.Post(() => this.FileList.ScrollIntoView(item), DispatcherPriority.Background);
		}
	}
}
