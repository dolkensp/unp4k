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
	[ObservableProperty] private Double _size = 80;
	[ObservableProperty] private Double _packed = 80;
	[ObservableProperty] private Double _type = 140;
	[ObservableProperty] private Double _modified = 150;

	public AppSettings? Settings { get; set; }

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

		var others = this.Size + this.Type + (searchMode ? this.Location : this.Packed + this.Modified) + 5 * 7 + 60;
		this.Name = Math.Max(220, listWidth - others);
	}

	public void Load(AppSettings settings)
	{
		this.Settings = null;
		foreach (var (column, width) in settings.ColumnWidths) this.Set(column, width);
		this.NameIsAuto = !settings.ColumnWidths.ContainsKey("Name");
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
			case "Location": this.Location = width; break;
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
