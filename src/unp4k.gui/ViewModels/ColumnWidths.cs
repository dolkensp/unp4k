using CommunityToolkit.Mvvm.ComponentModel;

namespace unp4k.gui.ViewModels;

/// <summary>
/// File list column widths: dragged in the header, remembered in the settings
/// </summary>
public sealed partial class ColumnWidths : ObservableObject
{
	public const Double Minimum = 40;

	[ObservableProperty] private Double _name = 380;
	[ObservableProperty] private Double _location = 260;
	[ObservableProperty] private Double _size = 76;
	[ObservableProperty] private Double _packed = 76;
	[ObservableProperty] private Double _type = 120;
	[ObservableProperty] private Double _modified = 136;

	public AppSettings? Settings { get; set; }

	/// <summary>
	/// The location column's width as set (by default or by hand); search results show less of it
	/// when the list is narrow
	/// </summary>
	private Double _locationChosen = 260;

	/// <summary>
	/// Columns that can be hidden (header right-click); Name and Location always show
	/// </summary>
	[ObservableProperty] private Boolean _showSize = true;
	[ObservableProperty] private Boolean _showPacked = true;
	[ObservableProperty] private Boolean _showType = true;
	[ObservableProperty] private Boolean _showModified = true;

	public Boolean IsShown(String column) => column switch
	{
		"Size" => this.ShowSize,
		"Packed" => this.ShowPacked,
		"Type" => this.ShowType,
		"Modified" => this.ShowModified,
		_ => true,
	};

	public void SetShown(String column, Boolean shown)
	{
		switch (column)
		{
			case "Size": this.ShowSize = shown; break;
			case "Packed": this.ShowPacked = shown; break;
			case "Type": this.ShowType = shown; break;
			case "Modified": this.ShowModified = shown; break;
			default: return;
		}

		if (this.Settings is { } settings)
		{
			settings.HiddenColumns.Remove(column);
			if (!shown) settings.HiddenColumns.Add(column);
			settings.Save();
		}
	}

	/// <summary>
	/// Every column shown at its first width, the name filling the space again
	/// </summary>
	public void Reset()
	{
		var fresh = new ColumnWidths();
		foreach (var column in new[] { "Location", "Size", "Packed", "Type", "Modified" }) this.Set(column, fresh.Get(column));
		this.ShowSize = this.ShowPacked = this.ShowType = this.ShowModified = true;
		this.NameIsAuto = true;

		if (this.Settings is { } settings)
		{
			settings.ColumnWidths.Clear();
			settings.HiddenColumns.Clear();
			settings.Save();
		}
	}

	/// <summary>
	/// The name column fills the space the others leave, until it is resized by hand
	/// </summary>
	public Boolean NameIsAuto { get; private set; } = true;

	/// <summary>
	/// Fits the name column to the list's width (while it has not been resized by hand)
	/// </summary>
	public void FitName(Double listWidth, Boolean searchMode)
	{
		if (!this.NameIsAuto || listWidth <= 0) return;

		// Each column is its width plus a 7 px grip; then the list's padding and a vertical scrollbar
		const Double Grip = 7;
		var others = Grip
			+ (this.ShowSize ? this.Size + Grip : 0) + (this.ShowType ? this.Type + Grip : 0)
			+ (searchMode ? this.Location + Grip : (this.ShowPacked ? this.Packed + Grip : 0) + (this.ShowModified ? this.Modified + Grip : 0))
			+ 8 + 18;
		// Search results: the location gives way before the list has to scroll sideways, from its
		// chosen width each time (so it grows back when there is room)
		if (searchMode)
		{
			others += this._locationChosen - this.Location;
			this.Location = this._locationChosen;
		}

		var room = listWidth - others;
		if (searchMode && room < 200)
		{
			var give = Math.Min(this.Location - 120, 200 - room);
			if (give > 0) { this.Location -= give; room += give; }
		}

		this.Name = Math.Max(160, room);
	}

	public void Load(AppSettings settings)
	{
		this.Settings = null;
		foreach (var (column, width) in settings.ColumnWidths) this.Set(column, width);
		this.NameIsAuto = !settings.ColumnWidths.ContainsKey("Name");
		foreach (var column in settings.HiddenColumns) this.SetShown(column, false);
		this.Settings = settings;
	}

	public Double Get(String column) => column switch
	{
		"Name" => this.Name,
		"Location" => this.Location,
		"Size" => this.Size,
		"Packed" => this.Packed,
		"Type" => this.Type,
		"Modified" => this.Modified,
		_ => 100,
	};

	/// <summary>
	/// Sets a width by hand (a drag or double-click on its grip)
	/// </summary>
	public void Resize(String column, Double width)
	{
		if (column == "Name") this.NameIsAuto = false;
		this.Set(column, width);
	}

	public void Set(String column, Double width)
	{
		width = Math.Clamp(width, Minimum, 4000);
		switch (column)
		{
			case "Name": this.Name = width; break;
			case "Location": this.Location = this._locationChosen = width; break;
			case "Size": this.Size = width; break;
			case "Packed": this.Packed = width; break;
			case "Type": this.Type = width; break;
			case "Modified": this.Modified = width; break;
			default: return;
		}

		if (this.Settings is { } settings) settings.ColumnWidths[column] = width;
	}

	/// <summary>
	/// Remembers the widths (after a drag ends)
	/// </summary>
	public void Save() => this.Settings?.Save();
}
