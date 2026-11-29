using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Threading;
using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

/// <summary>
/// The folder tree (the "P4K Explorer" pane)
/// </summary>
public partial class ExplorerView : UserControl
{
	private MainWindowViewModel? _viewModel;

	public ExplorerView()
	{
		this.InitializeComponent();
		this.FolderTree.ContextRequested += this.OnContextRequested;

		// Double-clicking a file brings the preview forward with it
		this.FolderTree.DoubleTapped += (_, e) =>
		{
			if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is FolderNodeViewModel { File: not null }) MainWindow.Current?.RevealPreview();
		};

		// Typing a name selects it (among the rows shown)
		var typeAhead = new TypeAhead();
		this.FolderTree.TextInput += (_, e) =>
		{
			if (this._viewModel == null || String.IsNullOrWhiteSpace(e.Text) || e.Text.Any(Char.IsControl)) return;

			var rows = this._viewModel.Tree.Rows;
			var current = this._viewModel.SelectedNode is { } node ? rows.IndexOf(node) : -1;
			var index = typeAhead.Find(e.Text, rows.Select(r => r.Name).ToList(), current);
			if (index < 0) return;

			e.Handled = true;
			this._viewModel.SelectedNode = rows[index];
		};

		// Left/Right collapse and expand the selected folder, as in a tree view
		this.FolderTree.KeyDown += (_, e) =>
		{
			if (this._viewModel?.SelectedNode is not { } node) return;

			switch (e.Key)
			{
				case Key.Right when node.HasChildren && !node.IsExpanded:
					node.IsExpanded = true;
					e.Handled = true;
					break;

				case Key.Left when node.IsExpanded:
					node.IsExpanded = false;
					e.Handled = true;
					break;

				case Key.Left when node.Parent != null:
					this._viewModel.SelectedNode = node.Parent;
					e.Handled = true;
					break;
			}
		};
	}

	private void OnContextRequested(Object? sender, ContextRequestedEventArgs e)
	{
		if (MainWindow.Current is not { } window) return;
		if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not FolderNodeViewModel node) return;

		window.ContextMenuForNode(node).Open(this.FolderTree);
		e.Handled = true;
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
		// Scrolling forces a layout pass; do it after the navigation so it isn't paid twice
		if (e.PropertyName == nameof(MainWindowViewModel.SelectedNode) && this._viewModel!.SelectedNode is { } node)
		{
			Dispatcher.UIThread.Post(() => this.FolderTree.ScrollIntoView(node), DispatcherPriority.Background);
		}
	}
}
