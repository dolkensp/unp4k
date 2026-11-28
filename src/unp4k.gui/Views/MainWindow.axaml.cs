using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

public partial class MainWindow : Window
{
	private static readonly FilePickerFileType[] FileTypes =
	{
		new("Star Citizen files") { Patterns = new[] { "*.p4k", "*.dcb", "*.pak", "*.zip", "*.socpak" } },
		new("All files") { Patterns = new[] { "*" } },
	};

	private MainWindowViewModel? _viewModel;

	public MainWindow()
	{
		this.InitializeComponent();

		this.StartOpenButton.Click += async (_, _) => await this.PickAndOpenAsync();
		this.ExtractButton.Click += async (_, _) => await this.PickAndExtractAsync();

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

		this.AddHandler(DragDrop.DropEvent, this.OnDrop);
		this.Checker.Background = CreateCheckerBrush();
		this.ActualThemeVariantChanged += (_, _) => this.Checker.Background = CreateCheckerBrush();
	}

	protected override void OnDataContextChanged(EventArgs e)
	{
		base.OnDataContextChanged(e);

		if (this._viewModel != null)
		{
			this._viewModel.PropertyChanged -= this.OnViewModelChanged;
			this._viewModel.Preview.PropertyChanged -= this.OnPreviewChanged;
		}

		this._viewModel = this.DataContext as MainWindowViewModel;

		if (this._viewModel != null)
		{
			this._viewModel.PropertyChanged += this.OnViewModelChanged;
			this._viewModel.Preview.PropertyChanged += this.OnPreviewChanged;
		}
	}

	private void OnViewModelChanged(Object? sender, PropertyChangedEventArgs e)
	{
		switch (e.PropertyName)
		{
			case nameof(MainWindowViewModel.SelectedItem):
				if (this._viewModel!.SelectedItem is { } item) Dispatcher.UIThread.Post(() => this.FileList.ScrollIntoView(item), DispatcherPriority.Background);
				break;

			case nameof(MainWindowViewModel.SelectedNode):
				// Scrolling forces a layout pass; do it after the navigation so it isn't paid twice
				if (this._viewModel!.SelectedNode is { } node) Dispatcher.UIThread.Post(() => this.FolderTree.ScrollIntoView(node), DispatcherPriority.Background);
				break;
		}
	}

	private void OnPreviewChanged(Object? sender, PropertyChangedEventArgs e)
	{
		var preview = this._viewModel!.Preview;

		switch (e.PropertyName)
		{
			case nameof(PreviewViewModel.Text):
				// The editor keeps the text in its own rope structure; set it directly rather than binding
				this.TextPreview.Document = new TextDocument(preview.Text ?? String.Empty);
				this.TextPreview.ScrollToHome();
				break;

			case nameof(PreviewViewModel.IsXml):
				this.ApplyHighlighting();
				break;

			case nameof(PreviewViewModel.Kind):
				// A material file splits the pane: materials above, XML below; plain text gets it all
				var material = preview.Kind == PreviewKind.Material;
				var rows = this.TextSplit.RowDefinitions;
				rows[0].Height = material ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
				rows[1].Height = new GridLength(material ? 5 : 0);
				rows[2].Height = new GridLength(material ? 2 : 1, GridUnitType.Star);
				break;
		}
	}

	/// <summary>
	/// XML colours for the current theme (light or dark)
	/// </summary>
	private void ApplyHighlighting()
	{
		// The theme is first set while the window is still being built
		if (this.TextPreview == null) return;

		this.TextPreview.SyntaxHighlighting = this._viewModel?.Preview.IsXml == true ? XmlHighlighting.For(this.ActualThemeVariant) : null;
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property == ActualThemeVariantProperty) this.ApplyHighlighting();
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled) return;

		var command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
		if (!command) return;

		switch (e.Key)
		{
			case Key.O:
				e.Handled = true;
				_ = this.PickAndOpenAsync();
				break;

			case Key.F:
				e.Handled = true;
				this.SearchBox.Focus();
				this.SearchBox.SelectAll();
				break;

			case Key.L:
				e.Handled = true;
				this.AddressBox.Focus();
				this.AddressBox.SelectAll();
				break;
		}
	}

	// Menu items (NativeMenu: the macOS menu bar, or the in-window menu elsewhere)
	private void OnOpenMenu(Object? sender, EventArgs e) => _ = this.PickAndOpenAsync();
	private void OnExtractMenu(Object? sender, EventArgs e) => _ = this.PickAndExtractAsync();
	private void OnQuitMenu(Object? sender, EventArgs e) => this.Close();

	private async Task PickAndOpenAsync()
	{
		var files = await this.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
		{
			Title = "Open a Star Citizen file",
			AllowMultiple = false,
			FileTypeFilter = FileTypes,
		});

		var path = files.FirstOrDefault()?.TryGetLocalPath();
		if (path != null && this._viewModel != null) await this._viewModel.OpenAsync(path);
	}

	private async Task PickAndExtractAsync()
	{
		if (this._viewModel == null) return;

		var items = this.FileList.SelectedItems?.OfType<ItemViewModel>().ToList() ?? new List<ItemViewModel>();
		var what = items.Count switch
		{
			0 => $"\"{this._viewModel.CurrentFolder?.Name}\"",
			1 => $"\"{items[0].Name}\"",
			_ => $"{items.Count:N0} items",
		};

		var folders = await this.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
		{
			Title = $"Extract {what} to…",
			AllowMultiple = false,
		});

		var target = folders.FirstOrDefault()?.TryGetLocalPath();
		if (target == null) return;

		var request = new ExtractRequest(items, target);
		if (this._viewModel.ExtractCommand.CanExecute(request)) await this._viewModel.ExtractCommand.ExecuteAsync(request);
	}

	private async void OnDrop(Object? sender, DragEventArgs e)
	{
		var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
		if (path != null && File.Exists(path) && this._viewModel != null) await this._viewModel.OpenAsync(path);
	}

	/// <summary>
	/// Checkerboard shown behind textures so transparency is visible
	/// </summary>
	private IBrush CreateCheckerBrush()
	{
		var a = this.FindResource("CheckerA") as IBrush ?? Brushes.White;
		var b = this.FindResource("CheckerB") as IBrush ?? Brushes.LightGray;

		var group = new DrawingGroup();
		group.Children.Add(new GeometryDrawing { Brush = a, Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)) });
		group.Children.Add(new GeometryDrawing { Brush = b, Geometry = new RectangleGeometry(new Rect(0, 0, 8, 8)) });
		group.Children.Add(new GeometryDrawing { Brush = b, Geometry = new RectangleGeometry(new Rect(8, 8, 8, 8)) });

		return new DrawingBrush(group)
		{
			TileMode = TileMode.Tile,
			DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute),
			SourceRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute),
		};
	}
}
