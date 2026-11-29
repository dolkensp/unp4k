using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using unp4k.archive.Vfs;
using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

/// <summary>
/// The file list
/// </summary>
public partial class FilesView : UserControl
{
	private MainWindowViewModel? _viewModel;
	private ScrollViewer? _listScroll;

	/// <summary>
	/// The file list on screen (the window's menu focuses its filter)
	/// </summary>
	public static FilesView? Current { get; private set; }

	public FilesView()
	{
		this.InitializeComponent();
		Current = this;

		this.FileList.DoubleTapped += async (_, e) =>
		{
			if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>() != null && this._viewModel?.SelectedItem is { } item)
			{
				await this.OpenAsync(item);
			}
		};

		this.FileList.KeyDown += async (_, e) =>
		{
			if (this._viewModel == null) return;

			switch (e.Key)
			{
				case Key.Enter when this._viewModel.SelectedItem is { } item:
					e.Handled = true;
					await this.OpenAsync(item);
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

				// Space plays or pauses what the preview shows (a sound, an animation)
				case Key.Space when this._viewModel.Preview is { Kind: PreviewKind.Audio } audio:
					e.Handled = true;
					audio.PlayPause();
					break;

				case Key.Space when this._viewModel.Preview is { HasAnimation: true } animation:
					e.Handled = true;
					animation.PlayPauseAnimation();
					break;

				case Key.Back:
					e.Handled = true;
					if (this._viewModel.UpCommand.CanExecute(null)) this._viewModel.UpCommand.Execute(null);
					break;

				case Key.Escape when this._viewModel.IsSearchMode:
					e.Handled = true;
					this._viewModel.ClearSearch();
					break;

				case Key.Escape when this._viewModel.FilterText.Length > 0:
					e.Handled = true;
					this._viewModel.FilterText = String.Empty;
					break;
			}
		};

		// Typing a name selects it
		var typeAhead = new TypeAhead();
		this.FileList.TextInput += (_, e) =>
		{
			if (this._viewModel == null || String.IsNullOrWhiteSpace(e.Text) || e.Text.Any(Char.IsControl)) return;

			var items = this._viewModel.Items;
			var current = this._viewModel.SelectedItem is { } selected ? items.ToList().IndexOf(selected) : -1;
			var index = typeAhead.Find(e.Text, items.Select(i => i.Name).ToList(), current);
			if (index < 0) return;

			e.Handled = true;
			this.FileList.SelectedItem = items[index];
			this.FileList.ScrollIntoView(index);
		};

		this.FilterBox.AddHandler(KeyDownEvent, (_, e) =>
		{
			if (this._viewModel == null) return;

			if (e.Key == Key.Escape)
			{
				e.Handled = true;
				this._viewModel.FilterText = String.Empty;
				this.FocusList();
			}
			else if (e.Key is Key.Down or Key.Enter)
			{
				e.Handled = true;
				if (this._viewModel.SelectedItem == null && this._viewModel.Items.Count > 0) this._viewModel.SelectedItem = this._viewModel.Items[0];
				this.FocusList();
			}
		}, RoutingStrategies.Tunnel);

		// The window exports what is selected here
		this.FileList.SelectionChanged += (_, _) =>
		{
			this._viewModel?.UpdateSelection(this.FileList.SelectedItems?.OfType<ItemViewModel>().ToList() ?? new List<ItemViewModel>());
		};

		// Right-click: the menu for the row (and the rest of the selection if it is part of it)
		this.FileList.ContextRequested += (_, e) =>
		{
			if (this._viewModel == null || MainWindow.Current is not { } window) return;

			var row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as ItemViewModel;
			if (row == null) return;

			var selected = this.FileList.SelectedItems?.OfType<ItemViewModel>().ToList() ?? new List<ItemViewModel>();
			if (!selected.Contains(row))
			{
				this._viewModel.SelectedItem = row;
				selected = new List<ItemViewModel> { row };
			}

			window.ContextMenuFor(selected, this.FileList).Open(this.FileList);
			e.Handled = true;
		};

		// Header right-click: show or hide columns, or put them back as they were
		this.HeaderRow.ContextRequested += (_, e) =>
		{
			if (this._viewModel is not { } vm) return;

			var menu = new ContextMenu();
			foreach (var column in new[] { "Size", "Packed", "Type", "Modified" })
			{
				var item = new MenuItem { Header = column, ToggleType = MenuItemToggleType.CheckBox, IsChecked = vm.Columns.IsShown(column) };
				item.Click += (_, _) => { vm.Columns.SetShown(column, !vm.Columns.IsShown(column)); this.FitNameColumn(); };
				menu.Items.Add(item);
			}

			menu.Items.Add(new Separator());
			var reset = new MenuItem { Header = "Reset Columns" };
			reset.Click += (_, _) => { vm.Columns.Reset(); this.FitNameColumn(); };
			menu.Items.Add(reset);
			menu.Open(this.HeaderRow);
			e.Handled = true;
		};

		// Column grips: drag to resize
		foreach (var grip in this.GetLogicalDescendants().OfType<Thumb>())
		{
			grip.DragDelta += (_, e) =>
			{
				if (this._viewModel == null || grip.Tag is not String column) return;
				this._viewModel.Columns.Resize(column, this._viewModel.Columns.Get(column) + e.Vector.X);

				// Another column changed: the name column (while it fits itself) takes up the difference
				// (not while the location is dragged: it would give its room straight back)
				if (column is not ("Name" or "Location")) this.FitNameColumn();
			};
			grip.DragCompleted += (_, _) => this._viewModel?.Columns.Save();
			grip.DoubleTapped += (_, _) => this.FitColumn(grip.Tag as String);
		}

		// The name column takes the room the others leave
		this.FileList.PropertyChanged += (_, e) =>
		{
			if (e.Property == BoundsProperty) this.FitNameColumn();
		};

		// The header scrolls sideways with the list
		this.FileList.TemplateApplied += (_, _) => this.HookScroll();
		this.AttachedToVisualTree += (_, _) => this.HookScroll();
	}

	private void HookScroll()
	{
		var scroll = this.FileList.FindDescendantOfType<ScrollViewer>();
		if (scroll == null || scroll == this._listScroll) return;

		this._listScroll = scroll;
		scroll.ScrollChanged += (_, _) => this.HeaderScroll.Offset = new Vector(scroll.Offset.X, 0);
	}

	/// <summary>
	/// Double-clicking a grip fits the column to its longest text (of the rows listed)
	/// </summary>
	private void FitColumn(String? column)
	{
		if (this._viewModel == null || column == null) return;

		var texts = this._viewModel.Items.Take(5000).Select(i => column switch
		{
			"Name" => i.Name,
			"Location" => i.Location,
			"Size" => i.SizeText,
			"Packed" => i.PackedText,
			"Type" => i.TypeText,
			"Modified" => i.ModifiedText,
			_ => null,
		}).Where(t => t != null).ToList();
		if (texts.Count == 0) return;

		// Measured in the list's font (the longest few by length, to keep it quick)
		var typeface = new Avalonia.Media.Typeface(this.FontFamily);
		var widest = texts.OrderByDescending(t => t!.Length).Take(40)
			.Max(t => new Avalonia.Media.FormattedText(t!, System.Globalization.CultureInfo.CurrentCulture, Avalonia.Media.FlowDirection.LeftToRight, typeface, 13, null).Width);
		var extra = column == "Name" ? 80 : 24;
		this._viewModel.Columns.Resize(column, widest + extra);
		this._viewModel.Columns.Save();
	}

	private void FitNameColumn()
	{
		if (this._viewModel != null) this._viewModel.Columns.FitName(this.FileList.Bounds.Width - 8, this._viewModel.IsSearchMode);
	}

	public void FocusFilter()
	{
		if (this._viewModel is { IsSearchMode: true }) this._viewModel.ClearSearch();
		this.FilterBox.Focus();
		this.FilterBox.SelectAll();
	}

	public void FocusList()
	{
		if (this.FileList.ContainerFromItem(this.FileList.SelectedItem ?? new Object()) is Control row) row.Focus();
		else this.FileList.Focus();
	}

	/// <summary>
	/// Opens a folder or container; a file (outside search results) brings the preview forward and
	/// gives it the keyboard
	/// </summary>
	private async Task OpenAsync(ItemViewModel item)
	{
		var file = item.Node is VfsFile { IsContainer: false } plain && !this._viewModel!.IsSearchMode ? plain : null;
		await this._viewModel!.OpenItemAsync(item);
		if (file != null) MainWindow.Current?.RevealPreview();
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
		if (e.PropertyName == nameof(MainWindowViewModel.IsSearchMode)) this.FitNameColumn();

		if (e.PropertyName == nameof(MainWindowViewModel.SelectedItem) && this._viewModel!.SelectedItem is { } item)
		{
			Dispatcher.UIThread.Post(() => this.FileList.ScrollIntoView(item), DispatcherPriority.Background);
		}
	}
}
