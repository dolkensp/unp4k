using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using unp4k.archive;
using unp4k.archive.tests;
using unp4k.archive.Vfs;
using unp4k.gui;
using unp4k.gui.ViewModels;
using unp4k.gui.Views;

[assembly: AvaloniaTestApplication(typeof(unp4k.gui.tests.TestApp))]

namespace unp4k.gui.tests;

public static class TestApp
{
	/// <summary>
	/// Real Skia rendering only when screenshots are wanted; otherwise the no-op renderer, so
	/// timings measure the app rather than CPU rasterisation of every frame
	/// </summary>
	public static AppBuilder BuildAvaloniaApp()
	{
		var screenshots = Environment.GetEnvironmentVariable("UNP4K_SCREENSHOTS") != null;
		var builder = AppBuilder.Configure<App>().WithInterFont();

		return screenshots
			? builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
			: builder.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
	}
}

public sealed class MainWindowTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-gui-tests-").FullName;

	/// <summary>
	/// Screenshots go here when UNP4K_SCREENSHOTS is set, so the layout can be checked by eye
	/// </summary>
	private static readonly String? ScreenshotDirectory = Environment.GetEnvironmentVariable("UNP4K_SCREENSHOTS");

	public void Dispose()
	{
		try { Directory.Delete(this._directory, recursive: true); } catch (IOException) { }
	}

	private String BuildArchive()
	{
		var (header, levels) = Fixtures.Bc1Texture(256);
		var inner = new P4kBuilder().Add("objects/station/hangar.xml", "<Hangar size=\"large\" />", P4kArchive.MethodDeflate).ToArray();

		var builder = new P4kBuilder()
			.Add("Data/Scripts/Entities/Ships/Gladius.lua", "-- Aegis Gladius\nlocal speed = 220\nreturn { speed = speed }\n", P4kArchive.MethodZstd)
			.Add("Data/Scripts/Entities/Ships/Hornet.lua", "-- Anvil Hornet\n", P4kArchive.MethodDeflate, encrypt: true)
			.Add("Data/Libs/Config/ship_gladius.xml", Fixtures.CryXml(), P4kArchive.MethodZstd)
			.Add("Data/Textures/ships/gladius_diff.dds", header.Concat(levels.Skip(2).SelectMany(l => l)).ToArray(), P4kArchive.MethodZstd)
			.Add("Data/Textures/ships/gladius_diff.dds.1", levels[1], P4kArchive.MethodZstd)
			.Add("Data/Textures/ships/gladius_diff.dds.2", levels[0], P4kArchive.MethodZstd)
			.Add("Data/Objects/Ships/gladius.cgf", Enumerable.Range(0, 4000).Select(i => (Byte)(i * 7)).ToArray(), P4kArchive.MethodZstd)
			.Add("Data/ObjectContainers/station.socpak", inner);

		for (var i = 0; i < 300; i++) builder.Add($"Data/Objects/Props/prop_{i:D3}.cgf", new Byte[] { 1, 2, 3, (Byte)i });

		var path = Path.Combine(this._directory, "Data.p4k");
		builder.Write(path);
		return path;
	}

	/// <summary>
	/// Waits for UI work that comes back to the UI thread, running it meanwhile (blocking would deadlock)
	/// </summary>
	private static void Await(Task task) => WaitFor(() => task.IsCompleted, "the task");

	/// <summary>
	/// A named control anywhere in the window, including inside the dock panes' views
	/// </summary>
	private static T? Find<T>(Window window, String name) where T : Control =>
		window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

	private static void WaitFor(Func<Boolean> condition, String what, Int32 timeoutMs = 20000)
	{
		var stopwatch = Stopwatch.StartNew();

		while (!condition())
		{
			if (stopwatch.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"Timed out waiting for {what}");

			Dispatcher.UIThread.RunJobs();
			Thread.Sleep(10);
		}

		Dispatcher.UIThread.RunJobs();
	}

	private static void Screenshot(Window window, String name)
	{
		if (ScreenshotDirectory == null) return;

		Directory.CreateDirectory(ScreenshotDirectory);
		AvaloniaHeadlessPlatform.ForceRenderTimerTick();
		window.CaptureRenderedFrame()?.Save(Path.Combine(ScreenshotDirectory, name + ".png"));
	}

	private (MainWindow Window, MainWindowViewModel ViewModel) Open(String path)
	{
		var viewModel = new MainWindowViewModel();
		var window = new MainWindow { DataContext = viewModel, Width = 1400, Height = 820 };
		window.Show();

		_ = viewModel.OpenAsync(path);
		WaitFor(() => viewModel.Items.Count > 0, "the archive to open");

		return (window, viewModel);
	}

	[AvaloniaFact]
	public void ShowsStartPageBeforeAFileIsOpened()
	{
		var viewModel = new MainWindowViewModel();
		var window = new MainWindow { DataContext = viewModel, Width = 1100, Height = 700 };
		window.Show();
		Dispatcher.UIThread.RunJobs();

		Assert.False(viewModel.HasRoot);
		Screenshot(window, "0-start");
		window.Close();
		viewModel.Dispose();
	}

	[AvaloniaFact]
	public void SearchSyntaxFilterAndSettings()
	{
		var settingsPath = Path.Combine(Path.GetTempPath(), $"unp4k-settings-{Guid.NewGuid():N}.json");
		var archive = this.BuildArchive();
		var settings = AppSettings.Load(settingsPath);
		var viewModel = new MainWindowViewModel();
		viewModel.UseSettings(settings);
		var window = new MainWindow { DataContext = viewModel, Width = 1400, Height = 820 };
		window.Show();

		try
		{
			_ = viewModel.OpenAsync(archive);
			WaitFor(() => viewModel.Items.Count > 0, "the archive to open");

			// Opening remembers the file
			Assert.Equal(Path.GetFullPath(archive), viewModel.RecentFiles.Single());
			Assert.Equal(Path.GetFullPath(archive), AppSettings.Load(settingsPath).RecentFiles.Single());

			// ext: narrows by extension, words must all match
			viewModel.SearchText = "gladius ext:dds";
			WaitFor(() => viewModel.IsSearchMode && !viewModel.IsSearching && viewModel.Items.Count > 0, "search results");
			Assert.Equal("gladius_diff.dds", viewModel.Items.Single(i => !i.IsNested).Name);

			viewModel.SearchText = "type:model";
			WaitFor(() => viewModel.IsSearchMode && !viewModel.IsSearching && viewModel.Items.Any(i => i.Name == "gladius.cgf"), "model results");
			Assert.All(viewModel.Items.Where(i => !i.IsNested), i => Assert.True(MainWindowViewModel.IsModel(i.Node) || i.Name.EndsWith(".obj")));

			// Nothing found says so
			viewModel.SearchText = "no-such-file-anywhere";
			WaitFor(() => viewModel.EmptyText != null, "the empty message");
			Assert.Contains("No files match", viewModel.EmptyText);
			Screenshot(window, "search-empty");

			// Clearing goes back to the folder
			viewModel.ClearSearch();
			WaitFor(() => !viewModel.IsSearchMode && viewModel.Items.Count > 0, "the folder");

			// The filter narrows this folder by name
			var before = viewModel.Items.Count;
			viewModel.FilterText = viewModel.Items[0].Name;
			Assert.True(viewModel.Items.Count <= before);
			Assert.All(viewModel.Items.Where(i => !i.IsNested), i => Assert.Contains(viewModel.FilterText, i.Name, StringComparison.OrdinalIgnoreCase));
			viewModel.FilterText = "zzz-nothing";
			Assert.Empty(viewModel.Items);
			Assert.Contains("Nothing here matches", viewModel.EmptyText);
			viewModel.ClearFilterCommand.Execute(null);
			Assert.Equal(before, viewModel.Items.Count);

			// Column widths and the sort are remembered
			viewModel.Columns.Set("Type", 222);
			viewModel.Columns.Save();
			viewModel.SortCommand.Execute("Size");
			var reloaded = AppSettings.Load(settingsPath);
			Assert.Equal(222, reloaded.ColumnWidths["Type"]);
			Assert.Equal("Size", reloaded.SortColumn);

			// Preview choices are remembered
			viewModel.Preview.ViewMode = unp4k.archive.Models.ModelViewMode.Wireframe;
			viewModel.Preview.LoopAudio = true;
			reloaded = AppSettings.Load(settingsPath);
			Assert.Equal("Wireframe", reloaded.ViewMode);
			Assert.True(reloaded.LoopAudio);

			// A typed path that is not there stays in the box, marked
			viewModel.AddressText = "Data/Nope";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.AddressInvalid, "the path to be marked");
			Assert.Equal("Data/Nope", viewModel.AddressText);
			viewModel.RevertAddress();
			Assert.False(viewModel.AddressInvalid);

			// Path completion lists what is below the typed folder
			Assert.Contains(viewModel.CompleteAddress("Da"), p => p.EndsWith("Data/"));
			Screenshot(window, "after-settings");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
			File.Delete(settingsPath);
		}
	}

	[AvaloniaFact]
	public void GoesToAFileNamedInText()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			// As written in XML: relative to Data, either slash, with or without the extension
			Await(viewModel.GoToReferenceAsync("Objects\\Ships\\gladius"));
			WaitFor(() => viewModel.SelectedItem?.Name == "gladius.cgf", "the referenced file");
			Assert.Equal("Ships", viewModel.CurrentFolder!.Name);

			var found = false;
			var task = viewModel.GoToReferenceAsync("\"Libs/Config/ship_gladius.xml\"").ContinueWith(t => found = t.Result, TaskScheduler.FromCurrentSynchronizationContext());
			Await(task);
			Assert.True(found);
			WaitFor(() => viewModel.SelectedItem?.Name == "ship_gladius.xml", "the second file");

			var missing = viewModel.GoToReferenceAsync("Objects/nope.cgf");
			Await(missing);
			Assert.False(missing.Result);
			Assert.StartsWith("Not found", viewModel.StatusText);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void BackReturnsToSearchResultsAndSelection()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			viewModel.SearchText = "gladius";
			WaitFor(() => viewModel.IsSearchMode && !viewModel.IsSearching && viewModel.Items.Count > 0, "search results");

			// Open a result: its folder, with it selected
			var result = viewModel.Items.First(i => i.Name == "gladius.cgf");
			Await(viewModel.OpenItemAsync(result));
			WaitFor(() => !viewModel.IsSearchMode && viewModel.SelectedItem?.Name == "gladius.cgf", "the result in its folder");

			// Go somewhere else, then back twice: the folder with the file selected, then the search
			viewModel.UpCommand.Execute(null);
			WaitFor(() => viewModel.CurrentFolder!.Name == "Objects", "the parent folder");
			viewModel.BackCommand.Execute(null);
			WaitFor(() => viewModel.CurrentFolder!.Name == "Ships" && viewModel.SelectedItem?.Name == "gladius.cgf", "the folder with the file selected");
			viewModel.BackCommand.Execute(null);
			WaitFor(() => viewModel.IsSearchMode && viewModel.SearchText == "gladius" && viewModel.Items.Count > 0, "the search again");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void TypingANameSelectsIt()
	{
		var typeAhead = new TypeAhead();
		var names = new[] { "alpha", "beta", "bravo", "charlie" };
		Assert.Equal(1, typeAhead.Find("b", names, -1));
		Assert.Equal(2, typeAhead.Find("r", names, 1)); // "br"
		Assert.Equal(-1, new TypeAhead().Find("z", names, 0));

		// The same letter again steps through the names starting with it
		var stepping = new TypeAhead();
		Assert.Equal(1, stepping.Find("b", names, 0));
		Assert.Equal(2, stepping.Find("b", names, 1));
	}

	[AvaloniaFact]
	public void PanesHideAndShowInPlace()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			var factory = window.DockFactory!;
			T? View<T>() where T : Control { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); return window.GetVisualDescendants().OfType<T>().FirstOrDefault(); }

			var files = View<unp4k.gui.Views.FilesView>();
			Assert.NotNull(View<unp4k.gui.Views.PreviewView>());

			// Hidden and shown again; the file list is the same control throughout (not rebuilt)
			factory.TogglePane(explorer: false);
			Assert.False(factory.ShowPreview);
			Assert.Null(View<unp4k.gui.Views.PreviewView>());
			factory.TogglePane(explorer: false);
			Assert.True(factory.ShowPreview);
			Assert.NotNull(View<unp4k.gui.Views.PreviewView>());

			factory.TogglePane(explorer: true);
			Assert.Null(View<unp4k.gui.Views.ExplorerView>());
			factory.TogglePane(explorer: true);
			Assert.NotNull(View<unp4k.gui.Views.ExplorerView>());
			Assert.Same(files, View<unp4k.gui.Views.FilesView>());
			Screenshot(window, "20-panes-back");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void SortingAndFilteringKeepThePreview()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			viewModel.AddressText = "Data/Libs/Config/ship_gladius.xml";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Text, "the text preview");

			var loads = 0;
			viewModel.Preview.Loaded += (_, _) => loads++;
			var text = viewModel.Preview.Text;

			viewModel.SortCommand.Execute("Size");
			viewModel.FilterText = "glad";
			viewModel.FilterText = String.Empty;
			Dispatcher.UIThread.RunJobs();
			Thread.Sleep(300);
			Dispatcher.UIThread.RunJobs();

			Assert.Equal(0, loads);
			Assert.Same(text, viewModel.Preview.Text);
			Assert.Equal("ship_gladius.xml", viewModel.SelectedItem?.Name);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void TheLayoutIsRememberedAcrossLaunches()
	{
		var settingsPath = Path.Combine(Path.GetTempPath(), $"unp4k-layout-{Guid.NewGuid():N}.json");

		try
		{
			// First launch: hide the explorer, widen the preview, close
			var first = new MainWindowViewModel();
			first.UseSettings(AppSettings.Load(settingsPath));
			var window = new MainWindow { DataContext = first, Width = 1400, Height = 820 };
			window.Show();
			window.DockFactory!.TogglePane(explorer: true);
			window.Close();
			first.Dispose();

			var saved = AppSettings.Load(settingsPath);
			Assert.False(saved.ShowExplorer);

			// Next launch: still hidden
			var second = new MainWindowViewModel();
			second.UseSettings(saved);
			window = new MainWindow { DataContext = second, Width = 1400, Height = 820 };
			window.Show();
			Assert.False(window.DockFactory!.ShowExplorer);
			Assert.True(window.DockFactory.ShowPreview);
			window.Close();
			second.Dispose();
		}
		finally
		{
			File.Delete(settingsPath);
		}
	}

	[AvaloniaFact]
	public void SearchQueryParsing()
	{
		var query = SearchQuery.Parse("ship  ext:dds,png gladius");
		Assert.Equal(new[] { "ship", "gladius" }, query.Words);
		Assert.Equal(new[] { ".dds", ".png" }, query.Extensions);
		Assert.Equal("gladius", query.ArchiveQuery);

		query = SearchQuery.Parse("*.wem");
		Assert.Equal(new[] { ".wem" }, query.Extensions);
		Assert.Equal(".wem", query.ArchiveQuery);

		query = SearchQuery.Parse("type:audio");
		Assert.Contains(".bnk", query.Extensions);
		Assert.Equal(".", query.ArchiveQuery);
	}

	[AvaloniaFact]
	public void BrowsesPreviewsAndSearches()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			// Root listing and tree
			Assert.Equal("Data.p4k", viewModel.CurrentFolder!.Name);
			Assert.Equal("Data", Assert.Single(viewModel.Items).Name);
			Assert.Equal(new[] { "Data.p4k", "Data" }, viewModel.Tree.Rows.Select(r => r.Name));

			// Address bar navigation, with a CryXML file selected and converted in the preview
			viewModel.AddressText = "Data.p4k/Data/Libs/Config/ship_gladius.xml";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Text, "the XML preview");

			Assert.Equal("Config", viewModel.CurrentFolder!.Name);
			Assert.Equal("ship_gladius.xml", viewModel.SelectedItem!.Name);
			Assert.Contains("<Root version=\"1\">", viewModel.Preview.Text);
			Assert.True(viewModel.Preview.IsXml);
			Assert.Equal("Config", viewModel.SelectedNode!.Name);
			Screenshot(window, "1-xml-preview");

			// Split DDS texture
			viewModel.AddressText = "Data/Textures/ships/gladius_diff.dds";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Image, "the texture preview");
			Assert.Equal(256, viewModel.Preview.Image!.PixelSize.Width);
			Assert.Contains("split into 3 files", viewModel.Preview.Message);
			Screenshot(window, "2-dds-preview");

			// Binary file as hex
			viewModel.AddressText = "Data/Objects/Ships/gladius.cgf";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Hex, "the hex preview");
			Assert.Equal(250, viewModel.Preview.Hex!.Count);
			Screenshot(window, "3-hex-preview");

			// Back goes to the textures folder
			viewModel.BackCommand.Execute(null);
			WaitFor(() => viewModel.CurrentFolder!.Name == "ships" && viewModel.Items.Count == 1, "going back");

			// The split mips are nested under the texture, in numeric order, and shown when expanded
			var texture = viewModel.Items[0];
			Assert.Equal(new[] { "gladius_diff.dds.1", "gladius_diff.dds.2" }, texture.Companions!.Select(c => c.Name));
			texture.IsExpanded = true;
			Assert.Equal(new[] { "gladius_diff.dds", "gladius_diff.dds.1", "gladius_diff.dds.2" }, viewModel.Items.Select(i => i.Name));
			Assert.All(viewModel.Items.Skip(1), i => Assert.Same(texture, i.NestedUnder));
			Screenshot(window, "3b-nested");
			texture.IsExpanded = false;
			Assert.Single(viewModel.Items);

			// Search across the archive
			viewModel.SearchText = "gladius";
			WaitFor(() => viewModel.IsSearchMode, "search results");
			Assert.Equal(new[] { "Gladius.lua", "ship_gladius.xml", "gladius_diff.dds", "gladius.cgf" }.OrderBy(n => n), viewModel.Items.Select(i => i.Name).OrderBy(n => n));
			Assert.Equal(2, viewModel.Items.Single(i => i.Name == "gladius_diff.dds").Companions!.Count);
			Assert.True(Find<Button>(window, "LocationHeader")!.IsVisible);
			Assert.All(viewModel.Items, i => Assert.True(i.ShowLocation));

			// Sorting by size puts the largest last; again reverses
			viewModel.SortCommand.Execute("Size");
			Assert.Equal(viewModel.Items.Select(i => i.SizeKey).Order(), viewModel.Items.Select(i => i.SizeKey));
			viewModel.SortCommand.Execute("Size");
			Assert.Equal(viewModel.Items.Select(i => i.SizeKey).OrderDescending(), viewModel.Items.Select(i => i.SizeKey));
			Assert.Equal("Size ▼", viewModel.Headers.Size);
			viewModel.SortCommand.Execute("Name");
			Screenshot(window, "4-search");

			// Opening a result shows it in its folder
			var lua = viewModel.Items.Single(i => i.Name == "Gladius.lua");
			viewModel.OpenItemCommand.Execute(lua);
			WaitFor(() => !viewModel.IsSearchMode && viewModel.SelectedItem?.Name == "Gladius.lua", "the search result's folder");
			Assert.Equal("Ships", viewModel.CurrentFolder!.Name);
			Assert.Equal(String.Empty, viewModel.SearchText);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void OpensNestedArchiveAndShowsItInTheTree()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			viewModel.AddressText = "Data/ObjectContainers";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.CurrentFolder!.Name == "ObjectContainers" && viewModel.Items.Count == 1, "the folder listing");

			var socpak = viewModel.Items.Single();
			viewModel.SelectedItem = socpak;
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Info, "the container description");

			viewModel.OpenItemCommand.Execute(socpak);
			WaitFor(() => viewModel.CurrentFolder!.Name == "station.socpak", "the container to open");

			Assert.Same(socpak.Node, viewModel.CurrentFolder!.MountedFrom);
			Assert.Equal("station.socpak", viewModel.SelectedNode!.Name);
			Assert.Equal("ObjectContainers", viewModel.SelectedNode.Parent!.Name);

			viewModel.AddressText = "Data.p4k/Data/ObjectContainers/station.socpak/objects/station/hangar.xml";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Text, "the nested file preview");
			Assert.Equal("<Hangar size=\"large\" />", viewModel.Preview.Text);
			Screenshot(window, "5-nested-archive");

			// Up from inside the container goes back to the folder holding it, with it selected
			viewModel.AddressText = "Data/ObjectContainers/station.socpak";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.CurrentFolder!.Name == "station.socpak", "the container root");
			viewModel.UpCommand.Execute(null);
			WaitFor(() => viewModel.CurrentFolder!.Name == "ObjectContainers" && viewModel.SelectedItem != null, "going up");
			Assert.Equal("station.socpak", viewModel.SelectedItem!.Name);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void DecodeToggleShowsFilesAsStored()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			// Inside an opened container, switching decoding off steps back out to it
			viewModel.AddressText = "Data/ObjectContainers/station.socpak/objects";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.CurrentFolder!.Name == "objects", "the container contents");

			viewModel.DecodeContents = false;
			WaitFor(() => viewModel.CurrentFolder!.Name == "ObjectContainers" && viewModel.SelectedItem?.Name == "station.socpak", "stepping out of the container");
			Assert.Equal("SOCPAK file", viewModel.SelectedItem!.TypeText);

			// The container is now a plain file: opening it does nothing and it previews as hex
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Hex, "the raw container preview");
			viewModel.OpenItemCommand.Execute(viewModel.SelectedItem);
			Dispatcher.UIThread.RunJobs();
			Assert.Equal("ObjectContainers", viewModel.CurrentFolder!.Name);

			// The tree no longer lists containers (or what was opened inside them)
			Assert.DoesNotContain(viewModel.Tree.Rows, r => r.Name == "station.socpak" || r.Name == "objects");

			// CryXML previews as its raw bytes
			viewModel.AddressText = "Data/Libs/Config/ship_gladius.xml";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.SelectedItem?.Name == "ship_gladius.xml" && viewModel.Preview.Kind == PreviewKind.Hex, "the raw CryXML preview");
			Screenshot(window, "8-raw-mode");

			// Back on: converted again
			viewModel.DecodeContents = true;
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Text, "the converted preview");
			Assert.Contains("<Root version=\"1\">", viewModel.Preview.Text);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void TreeListsContainersAndOpensThemWhenExpanded()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			// Expand Data > ObjectContainers in the tree: the .socpak is listed without opening it
			var data = viewModel.Tree.Rows.Single(r => r.Name == "Data");
			data.IsExpanded = true;
			var containers = viewModel.Tree.Rows.Single(r => r.Name == "ObjectContainers");
			Assert.True(containers.HasChildren);
			containers.IsExpanded = true;

			var socpak = viewModel.Tree.Rows.Single(r => r.Name == "station.socpak");
			Assert.NotNull(socpak.Container);
			Assert.Null(socpak.Folder);
			Assert.False(socpak.Container!.IsMounted);
			Assert.True(socpak.HasChildren);

			// Expanding opens it in place and shows its folders
			socpak.IsExpanded = true;
			WaitFor(() => viewModel.Tree.Rows.Any(r => r.Name == "objects" && r.Parent == socpak), "the container to open in the tree");
			Assert.True(socpak.Container.IsMounted);
			Screenshot(window, "9-tree-containers");

			// Selecting it shows its contents in the list
			viewModel.SelectedNode = socpak;
			WaitFor(() => viewModel.CurrentFolder?.MountedFrom == socpak.Container, "navigating into the container");
			Assert.Same(socpak, viewModel.SelectedNode);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void SelectingAnUnopenedContainerInTheTreeOpensIt()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			viewModel.Tree.Rows.Single(r => r.Name == "Data").IsExpanded = true;
			viewModel.Tree.Rows.Single(r => r.Name == "ObjectContainers").IsExpanded = true;
			var socpak = viewModel.Tree.Rows.Single(r => r.Name == "station.socpak");

			viewModel.SelectedNode = socpak;
			WaitFor(() => viewModel.CurrentFolder?.Name == "station.socpak" && viewModel.Items.Any(i => i.Name == "objects"), "the container to open and list");
			Assert.Same(socpak, viewModel.SelectedNode);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void PreviewsAMaterialFileWithItsMaterials()
	{
		var path = Path.Combine(this._directory, "Models.p4k");
		IvoBuilder.CubeArchive().Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			viewModel.AddressText = "Data/Objects/test/cube.mtl";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Material, "the material preview");

			var cards = viewModel.Preview.Materials!;
			Assert.Equal(2, cards.Count);
			Assert.Contains("not drawn", cards[0].Shader);

			// The diffuse is found; the normal map is not in the archive
			Assert.Equal(new[] { "TexSlot1 · diffuse", "TexSlot2 · normal" }, cards[1].Textures.Select(t => t.Slot));
			Assert.Equal(new[] { "", "missing" }, cards[1].Textures.Select(t => t.Status));
			Assert.Contains("1 texture file not in the archive", viewModel.Preview.Message);

			// The XML is shown below the materials
			Assert.True(Find<Avalonia.Controls.ListBox>(window, "MaterialList")!.IsVisible);
			Assert.Contains("SubMaterials", Find<AvaloniaEdit.TextEditor>(window, "TextPreview")!.Text);

			// The tree lists files too, with companions (geometry, LODs) nested under their model;
			// selecting one there selects it in the list
			var folder = viewModel.Tree.Rows.Single(r => r.Name == "test");
			var cube = folder.Children.Single(c => c.Name == "cube.cgf");
			Assert.True(cube.IsLeaf);
			Assert.Equal(new[] { "cube.cgfm", "cube_lod1.cgf", "cube_lod1.cgfm" }, cube.Children.Select(c => c.Name));
			Assert.Contains(folder.Children, c => c.Name == "cube.mtl");
			folder.IsExpanded = true;
			cube.IsExpanded = true;
			viewModel.SelectedNode = cube.Children[1];
			WaitFor(() => viewModel.SelectedItem?.Name == "cube_lod1.cgf", "the LOD selected in the list");
			Assert.Same(cube.Children[1], viewModel.SelectedNode);

			// The list nests them the same way
			Assert.Equal(new[] { "cube.cgfm", "cube_lod1.cgf", "cube_lod1.cgfm" }, viewModel.SelectedItem!.NestedUnder!.Companions!.Select(c => c.Name));
			viewModel.AddressText = "Data/Objects/test/cube.mtl";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Material, "the material preview again");

			// The red texture shows on the ball
			var ball = viewModel.Preview.Materials![1].Ball;
			Assert.Equal(PreviewViewModel.MaterialBallSize * 2, ball.PixelSize.Width);
			Screenshot(window, "11-material-preview");

			// Dark mode switches the XML colours to the dark palette
			var editor = Find<AvaloniaEdit.TextEditor>(window, "TextPreview")!;
			Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
			try
			{
				Dispatcher.UIThread.RunJobs();
				Assert.Same(unp4k.gui.Views.XmlHighlighting.For(Avalonia.Styling.ThemeVariant.Dark), editor.SyntaxHighlighting);
				Screenshot(window, "11b-material-preview-dark");
			}
			finally
			{
				Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
				Dispatcher.UIThread.RunJobs();
			}

			Assert.Same(unp4k.gui.Views.XmlHighlighting.For(Avalonia.Styling.ThemeVariant.Light), editor.SyntaxHighlighting);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void TheTreeNarrowsToKindsOfAsset()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());

		try
		{
			String[] Shown()
			{
				// Everything open, so every row the filter lets through is listed
				for (var i = 0; i < viewModel.Tree.Rows.Count; i++)
				{
					if (viewModel.Tree.Rows[i] is { HasChildren: true, IsExpanded: false, Container: null } row) row.IsExpanded = true;
				}

				return viewModel.Tree.Rows.Select(r => r.Name).ToArray();
			}

			Assert.Contains("Scripts", Shown());

			// Models: their folders and object containers, not scripts or textures
			viewModel.TreeModels = true;
			WaitFor(() => viewModel.Tree.Kinds == AssetKinds.Models, "the tree to narrow");
			var models = Shown();
			Assert.Contains("gladius.cgf", models);
			Assert.Contains("prop_000.cgf", models);
			Assert.Contains("station.socpak", models);
			Assert.DoesNotContain("Scripts", models);
			Assert.DoesNotContain("Textures", models);
			Assert.DoesNotContain("ship_gladius.xml", models);

			// And textures: both kinds
			viewModel.TreeTextures = true;
			WaitFor(() => viewModel.Tree.Kinds == (AssetKinds.Models | AssetKinds.Textures), "the tree to widen");
			var both = Shown();
			Assert.Contains("gladius_diff.dds", both);
			Assert.Contains("gladius.cgf", both);
			Assert.DoesNotContain("Scripts", both);
			Dispatcher.UIThread.RunJobs();
			Screenshot(window, "14-tree-filter");

			// Cleared with one click
			viewModel.ClearTreeFilterCommand.Execute(null);
			WaitFor(() => viewModel.Tree.Kinds == AssetKinds.None, "the tree to show everything");
			Assert.Contains("Scripts", Shown());
		}
		finally
		{
			viewModel.TreeFilter = AssetKinds.None;
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// Started with the preview hidden, then shown: one tab, and one preview when its dock floats
	/// (it was listed in its dock while hidden, so showing it made a second tab)
	/// </summary>
	[AvaloniaFact]
	public void AHiddenPreviewShownAgainIsOnePane()
	{
		var path = Path.Combine(this._directory, "Models.p4k");
		IvoBuilder.CubeArchive().Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			var factory = new DockFactory(viewModel) { ShowPreview = false };
			var layout = factory.CreateLayout();
			factory.InitLayout(layout);
			window.Dock.Factory = factory;
			window.Dock.Layout = layout;
			Dispatcher.UIThread.RunJobs();

			factory.TogglePane(explorer: false);
			Dispatcher.UIThread.RunJobs();
			var dock = (Dock.Model.Core.IDock)factory.Preview!.Owner!;
			Assert.Single(dock.VisibleDockables!, d => d == factory.Preview);
			Assert.Single(window.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>());

			// The whole dock pulled out into a window: the preview once, there only
			factory.FloatDockable(dock);
			Dispatcher.UIThread.RunJobs();
			var host = (Window)Assert.Single(factory.HostWindows);
			Assert.Single(host.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>());
			Assert.Empty(window.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>());
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// Opening a file (double-click, Enter) brings the preview forward and gives it the keyboard:
	/// shown if hidden, and its window activated if it floats
	/// </summary>
	[AvaloniaFact]
	public void OpeningAFileRevealsThePreview()
	{
		var path = Path.Combine(this._directory, "Models.p4k");
		IvoBuilder.CubeArchive().Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			var factory = window.DockFactory!;
			factory.TogglePane(explorer: false);
			Dispatcher.UIThread.RunJobs();
			Assert.False(factory.ShowPreview);

			window.RevealPreview();
			Dispatcher.UIThread.RunJobs();
			Assert.True(factory.ShowPreview);
			var view = Assert.Single(window.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>());
			Assert.Same(view, unp4k.gui.Views.PreviewView.Current);
			WaitFor(() => view.IsKeyboardFocusWithin, "the preview to take the keyboard");

			// Floating: its window comes forward with it
			factory.FloatDockable(factory.Preview!);
			Dispatcher.UIThread.RunJobs();
			window.RevealPreview();
			Dispatcher.UIThread.RunJobs();
			var host = factory.PreviewHost()!;
			WaitFor(() => host.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>().SingleOrDefault()?.IsKeyboardFocusWithin == true, "the floating preview to take the keyboard");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void PreviewPaneFloatsInItsOwnWindowAndDocksBack()
	{
		var path = Path.Combine(this._directory, "Models.p4k");
		IvoBuilder.CubeArchive().Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			var factory = window.DockFactory!;
			factory.FloatDockable(factory.Preview!);
			Dispatcher.UIThread.RunJobs();

			// The preview now lives in a window of its own, and still previews
			var floating = Assert.Single(factory.HostWindows);
			Assert.Null(window.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>().FirstOrDefault());

			viewModel.AddressText = "Data/Objects/test/cube.mtl";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Material, "the material preview");

			var host = (Window)floating;
			Dispatcher.UIThread.RunJobs();
			Assert.NotNull(host.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>().FirstOrDefault());
			Assert.Contains("SubMaterials", host.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().First().Text);
			Screenshot(host, "13-floating-preview");

			// Always on top: the preview's window stays above others, the main window does not
			viewModel.Preview.ToggleAlwaysOnTopCommand.Execute(null);
			Dispatcher.UIThread.RunJobs();
			Assert.True(host.Topmost);
			Assert.False(window.Topmost);
			viewModel.Preview.ToggleAlwaysOnTopCommand.Execute(null);
			Dispatcher.UIThread.RunJobs();
			Assert.False(host.Topmost);

			// Reset Layout docks it again
			window.ResetLayout();
			Dispatcher.UIThread.RunJobs();
			Assert.Empty(window.DockFactory!.HostWindows);
			Assert.NotNull(window.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>().FirstOrDefault());

			// Turning Always on Top on while docked floats the preview out, on top
			viewModel.Preview.ToggleAlwaysOnTopCommand.Execute(null);
			Dispatcher.UIThread.RunJobs();
			Assert.True(window.DockFactory.IsPreviewFloating);
			Assert.True(window.DockFactory.PreviewHost()!.Topmost);

			// One preview, in its own window, not over where it was docked
			Assert.Null(window.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>().FirstOrDefault());
			Assert.Single(window.DockFactory.PreviewHost()!.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>());

			window.ResetLayout();
			Dispatcher.UIThread.RunJobs();
			Assert.False(viewModel.Preview.AlwaysOnTop);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// A model's geometry file (.cgfm) previews as the model it belongs to, not as hex
	/// </summary>
	[AvaloniaFact]
	public void AGeometryFilePreviewsAsItsModel()
	{
		var path = Path.Combine(this._directory, "Models.p4k");
		IvoBuilder.CubeArchive().Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			viewModel.AddressText = "Data/Objects/test/cube.cgfm";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind is PreviewKind.Model or PreviewKind.Hex, "the geometry preview");
			Assert.Equal(PreviewKind.Model, viewModel.Preview.Kind);
			Assert.Contains("The geometry of cube.cgf", viewModel.Preview.Message);
			Assert.Equal(24, viewModel.Preview.Model!.Mesh.Positions.Length);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void ExportsAModelForEachChoice()
	{
		var path = Path.Combine(this._directory, "Models.p4k");
		IvoBuilder.CubeArchive().Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			var cube = (VfsFile)viewModel.Root!.ResolveAsync("Data/Objects/test/cube.cgf").Result!;
			Assert.True(MainWindowViewModel.IsModel(cube));
			Assert.False(MainWindowViewModel.IsModel((VfsFile)viewModel.Root.ResolveAsync("Data/Objects/test/cube.mtl").Result!));

			var zip = Path.Combine(this._directory, "cube.zip");
			Await(viewModel.ExportModelAsync(cube, ModelExportKind.Zip, zip));
			Assert.Contains("Exported cube.cgf", viewModel.StatusText);
			Assert.True(new FileInfo(zip).Length > 0);

			var gltf = Path.Combine(this._directory, "cube.gltf");
			Await(viewModel.ExportModelAsync(cube, ModelExportKind.Unreal, gltf));
			Assert.Contains("1 textures", viewModel.StatusText);
			Assert.True(File.Exists(Path.Combine(this._directory, "cube_textures", "red_diff.png")));
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void PreviewsPlanetDataStarsSvgObjAndJson()
	{
		const Int32 side = 32;
		var grid = new Byte[side * side * 2];
		for (var i = 0; i < side * side; i++) System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(grid.AsSpan(i * 2), (UInt16)(i * 7));

		using var stars = new MemoryStream();
		var w = new BinaryWriter(stars);
		w.Write("STAR"u8); w.Write((UInt16)1); w.Write((UInt16)1); w.Write(1); w.Write(6f); w.Write(0f); w.Write(new Byte[] { 255, 255, 255, 255 });

		var svg = "<svg xmlns='http://www.w3.org/2000/svg' width='120' height='60'><rect width='120' height='60' fill='#3080ff'/></svg>";
		var obj = "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";
		var json = "{\"providerSuperGUIDString\":\"abc\",\"values\":[1,2,3]}";

		var path = Path.Combine(this._directory, "Quick.p4k");
		new P4kBuilder()
			.Add("Data/Textures/planets/x/x_displ.r16", grid)
			.Add("Data/Libs/Sky/stars.dat", stars.ToArray())
			.Add("Data/UI/logo.svg", svg)
			.Add("Data/Objects/Holo/ship.obj", obj)
			.Add("Data/Libs/harvestabledepletion/x.dpl", json)
			.Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			// The title changes as loading starts; wait for the loaded preview's own message too
			void Show(String file, PreviewKind kind, String message = "")
			{
				viewModel.AddressText = file;
				viewModel.GoToAddressCommand.Execute(null);
				WaitFor(() => viewModel.Preview.Kind == kind && viewModel.Preview.Title == Path.GetFileName(file) && viewModel.Preview.Message.Contains(message), file);
			}

			Show("Data/Textures/planets/x/x_displ.r16", PreviewKind.Image, "height map");
			Assert.Contains("16-bit height map, 32×32", viewModel.Preview.Message);

			Show("Data/Libs/Sky/stars.dat", PreviewKind.Image, "star");
			Assert.Contains("1 star (", viewModel.Preview.Message);
			Assert.Equal(2048, viewModel.Preview.Image!.PixelSize.Width);
			Screenshot(window, "16-stars");

			Show("Data/UI/logo.svg", PreviewKind.Image, "SVG");
			Assert.Contains("SVG, 120×60", viewModel.Preview.Message);

			Show("Data/Objects/Holo/ship.obj", PreviewKind.Model, "triangles");
			Assert.Equal(1, viewModel.Preview.Model!.TriangleCount);

			Show("Data/Libs/harvestabledepletion/x.dpl", PreviewKind.Text, "JSON");
			Assert.True(viewModel.Preview.IsJson);
			Assert.Contains("\n  \"values\": [", viewModel.Preview.Text);

			// A font, if the system has one to borrow
			var font = new[] { "/System/Library/Fonts/Supplemental/Arial.ttf", "C:/Windows/Fonts/arial.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }.FirstOrDefault(File.Exists);
			if (font != null)
			{
				var (png, about) = unp4k.gui.Views.ImageRendering.FontSample(File.ReadAllBytes(font));
				Assert.True(png.Length > 1000);
				Assert.Contains("glyphs", about);
			}
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void PreviewsScaleformWithItsImages()
	{
		var path = Path.Combine(this._directory, "Ui.p4k");
		IvoBuilder.CubeArchive().Add("Data/Objects/test/screens/menu.gfx", FlashBuilder.Gfx("../textures/red_diff")).Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			viewModel.AddressText = "Data/Objects/test/screens/menu.gfx";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Flash, "the Flash preview");

			// The report, and both images: the embedded one first, then the external texture
			Assert.Contains("Scaleform file (GFX, version 10)", viewModel.Preview.Text);
			Assert.Contains("→ Data/Objects/test/textures/red_diff.dds", viewModel.Preview.Text);
			Assert.Equal(2, viewModel.Preview.FlashImages.Count);
			WaitFor(() => viewModel.Preview.FlashBitmap != null, "the embedded image");
			Assert.Equal(2, viewModel.Preview.FlashBitmap!.PixelSize.Width);

			viewModel.Preview.SelectedFlashImage = viewModel.Preview.FlashImages[1];
			WaitFor(() => viewModel.Preview.FlashBitmap?.PixelSize.Width == 64, "the external texture");
			Assert.Contains("red_diff.dds", viewModel.Preview.FlashImageNote);
			Screenshot(window, "15-scaleform");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void PreviewsSoundsAndSoundbanks()
	{
		var path = Path.Combine(this._directory, "Sounds.p4k");
		var media = AudioBuilder.PcmWem(frames: 4800, channels: 1);
		new P4kBuilder()
			.Add("Data/Sounds/wwise/Media/111.wem", AudioBuilder.PcmWem())
			.Add("Data/Sounds/wwise/Bank.bnk", AudioBuilder.Bank(media, id: 222))
			.Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			// A sound: described, its waveform drawn (no playing in tests)
			viewModel.AddressText = "Data/Sounds/wwise/Media/111.wem";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Audio, "the audio preview");

			Assert.Contains("PCM · 2 channels · 48,000 Hz", viewModel.Preview.AudioDescription);
			Assert.Equal(4800, viewModel.Preview.AudioClip!.Frames);
			Assert.False(viewModel.Preview.CanSaveOgg);
			Assert.False(viewModel.Preview.HasBankMedia);
			Assert.True(Find<unp4k.gui.Views.WaveformView>(window, "Waveform")!.IsEffectivelyVisible);
			Screenshot(window, "14-audio");

			// A soundbank: its embedded sounds to pick from
			viewModel.AddressText = "Data/Sounds/wwise/Bank.bnk";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.HasBankMedia, "the soundbank");

			Assert.Equal(222u, Assert.Single(viewModel.Preview.BankMedia).Media.Id);
			Assert.Contains("1 embedded sound", viewModel.Preview.AudioDescription);
			Assert.Equal(1, viewModel.Preview.AudioClip!.Channels);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void PreviewsA3DModelWithItsTexture()
	{
		var path = Path.Combine(this._directory, "Models.p4k");
		IvoBuilder.CubeArchive().Write(path);
		var (window, viewModel) = this.Open(path);

		try
		{
			viewModel.AddressText = "Data/Objects/test/cube.cgf";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Model, "the model preview");

			Assert.Equal(12, viewModel.Preview.Model!.TriangleCount);
			Assert.Contains("12 triangles", viewModel.Preview.Message);
			var preview = Find<unp4k.gui.Views.ModelPreview>(window, "ModelPreview")!;
			Assert.True(preview.IsEffectivelyVisible);
			Assert.Equal("CGF file", viewModel.SelectedItem!.TypeText);

			// Headless has no OpenGL: the CPU renderer (View > Renderer > CPU)
			viewModel.Preview.SetRendererCommand.Execute("CPU");
			Assert.False(preview.IsGpu);
			Assert.Equal("CPU", preview.Renderer);

			static void Settle() { var stopwatch = Stopwatch.StartNew(); while (stopwatch.ElapsedMilliseconds < 500) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); } }

			// Let the background render land, then capture it; then each view mode
			Settle();
			Screenshot(window, "10-model-preview");

			// Auto-orbit turns the camera until the view is dragged; zooming keeps it turning
			var yaw = preview.Camera.Yaw;
			viewModel.Preview.ToggleAutoOrbitCommand.Execute(null);
			Assert.True(preview.AutoOrbit);
			for (var frame = 0; frame < 20; frame++) { Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); Thread.Sleep(16); }
			Assert.NotEqual(yaw, preview.Camera.Yaw);

			var bounds = preview.Bounds;
			var centre = preview.TranslatePoint(new Point(bounds.Width / 2, bounds.Height / 2), window)!.Value;
			window.MouseWheel(centre, new Vector(0, 1));
			Dispatcher.UIThread.RunJobs();
			Assert.True(viewModel.Preview.AutoOrbit);

			window.MouseDown(centre, Avalonia.Input.MouseButton.Left);
			window.MouseUp(centre, Avalonia.Input.MouseButton.Left);
			Dispatcher.UIThread.RunJobs();
			Assert.False(viewModel.Preview.AutoOrbit);
			yaw = preview.Camera.Yaw;
			for (var frame = 0; frame < 5; frame++) { Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
			Assert.Equal(yaw, preview.Camera.Yaw);

			viewModel.Preview.SetViewModeCommand.Execute("Solid");
			Assert.True(viewModel.Preview.IsSolid);
			Assert.Equal(unp4k.archive.Models.ModelViewMode.Solid, preview.Mode);
			Settle();
			Screenshot(window, "10b-model-solid");

			viewModel.Preview.SetViewModeCommand.Execute("Wireframe");
			Assert.Equal(unp4k.archive.Models.ModelViewMode.Wireframe, preview.Mode);
			Settle();
			Screenshot(window, "10c-model-wireframe");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	[AvaloniaFact]
	public void ExtractsSelection()
	{
		var (window, viewModel) = this.Open(this.BuildArchive());
		var target = Path.Combine(this._directory, "out");

		try
		{
			viewModel.AddressText = "Data/Scripts/Entities";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.CurrentFolder!.Name == "Entities" && viewModel.Items.Count == 1, "the folder listing");

			var task = viewModel.ExtractCommand.ExecuteAsync(new ExtractRequest(viewModel.Items, target));
			WaitFor(() => task.IsCompleted, "extraction");

			Assert.StartsWith("Exported to", viewModel.StatusText);
			Assert.Equal("-- Anvil Hornet\n", File.ReadAllText(Path.Combine(target, "Ships", "Hornet.lua")));
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// A game database opens and its records preview as XML (the fixture: always; every DataForge type)
	/// </summary>
	[AvaloniaFact]
	public void BrowsesAGameDatabase()
	{
		var culture = System.Globalization.CultureInfo.CurrentCulture;
		System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
		var (window, viewModel) = this.Open(DcbFixture.FixturePath);

		try
		{
			// Several records at one path: wrapped in one Records element
			viewModel.AddressText = DcbFixture.SharedPath;
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Text && viewModel.Preview.Text?.Contains("SharedOne") == true, "the shared records' preview");
			Assert.StartsWith("<Records __path=", viewModel.Preview.Text);

			// A record with every type, in the tree under its folders
			viewModel.AddressText = DcbFixture.EverythingPath;
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Text?.Contains("__type=\"Everything\"") == true, "the record's preview");
			Assert.Contains("String=\"hello\"", viewModel.Preview.Text);
			Assert.Contains("<Owned>", viewModel.Preview.Text);
			Assert.Contains("test", viewModel.Tree.Rows.Select(r => r.Name));
			Screenshot(window, "6-dataforge");
		}
		finally
		{
			System.Globalization.CultureInfo.CurrentCulture = culture;
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// The real game database opens and a record previews (UNP4K_GAME_DCB, or Game2.dcb beside UNP4K_LARGE_ARCHIVE)
	/// </summary>
	[AvaloniaFact]
	public void BrowsesTheGamesDatabase()
	{
		var dcb = GameData.Dcb;
		if (dcb == null) Assert.Skip(GameData.DcbSkip);

		var (window, viewModel) = this.Open(dcb);

		try
		{
			viewModel.AddressText = "libs/foundry/records/tagdatabase/tagdatabase.tagdatabase.xml";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Text, "the record preview", 60000);

			Assert.StartsWith("<Records __path=", viewModel.Preview.Text);
			Screenshot(window, "6b-game-database");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// The Paint picker lists a ship's liveries and reloads the model with one (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[AvaloniaFact]
	public void PicksALiveryForAShip()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var (window, viewModel) = this.Open(path);

		try
		{
			viewModel.AddressText = "Data/Objects/Spaceships/Ships/ANVL/Arrow/ANVL_Arrow.cga";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Model, "the model preview", timeoutMs: 60000);
			WaitFor(() => viewModel.Preview.HasVariants, "the liveries", timeoutMs: 60000);

			Assert.True(Find<ComboBox>(window, "VariantPicker")!.IsEffectivelyVisible);
			var black = viewModel.Preview.Variants.Single(v => v.Name == "anvl_arrow_fleet_black");
			viewModel.Preview.SelectedVariant = black;
			WaitFor(() => viewModel.Preview.Model?.Variant == black, "the livery to load", timeoutMs: 60000);

			Assert.EndsWith("anvl_arrow_fleet_black.xml", viewModel.Preview.Model!.Palette!.RecordPath);
			Screenshot(window, "12-livery");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// Include Default Loadout fits a ship's items in the preview (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[AvaloniaFact]
	public void FitsAShipsDefaultLoadout()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var (window, viewModel) = this.Open(path);

		try
		{
			viewModel.AddressText = "Data/Objects/Spaceships/Ships/AEGS/Gladius/AEGS_Gladius.cga";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.Kind == PreviewKind.Model && viewModel.Preview.Model != null, "the model", timeoutMs: 60000);
			var bare = viewModel.Preview.Model!;
			Assert.Empty(bare.Attachments);

			viewModel.Preview.IncludeLoadout = true;
			WaitFor(() => viewModel.Preview.Model is { Attachments.Count: > 40 }, "the loadout", timeoutMs: 120000);
			Assert.Contains(viewModel.Preview.Model!.Attachments, a => a.Entry.Port.Equals("hardpoint_seat_pilot", StringComparison.OrdinalIgnoreCase));
			Assert.True(viewModel.Preview.Model.TriangleCount > bare.TriangleCount);
			Assert.False(viewModel.Preview.IsReloading);
			Screenshot(window, "19-loadout");
		}
		finally
		{
			viewModel.Preview.IncludeLoadout = false;
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// The Loadout picker lists the ship records using a model, named as the game names them, and
	/// fits the one chosen (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[AvaloniaFact]
	public void PicksALoadoutLikeAPaint()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var (window, viewModel) = this.Open(path);

		try
		{
			var preview = viewModel.Preview;
			preview.IncludeLoadout = false;
			viewModel.AddressText = "Data/Objects/Spaceships/Ships/ANVL/Arrow/ANVL_Arrow.cga";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => preview.HasLoadouts && preview.HasVariants, "the loadouts and paints", timeoutMs: 120000);

			Assert.Equal("None (the model only)", preview.Loadouts[0].Label);
			Assert.Same(preview.Loadouts[0], preview.SelectedLoadout);
			Assert.Contains(preview.Loadouts, l => l.Label.StartsWith("Anvil Arrow") && l.Choice!.RecordName == "anvl_arrow");
			Assert.True(Find<ComboBox>(window, "LoadoutPicker")!.IsEffectivelyVisible);

			// A variant's loadout: fitted, and the toggle follows
			var blacjac = preview.Loadouts.First(l => l.Choice?.RecordName == "anvl_arrow_pu_ai_sec_blacjac");
			preview.SelectedLoadout = blacjac;
			Assert.True(preview.IncludeLoadout);
			WaitFor(() => !preview.IsReloading && preview.Model is { Attachments.Count: > 10 }, "the Blacjac loadout", timeoutMs: 120000);
			Assert.Equal("libs/foundry/records/entities/spaceships/anvl_arrow_pu_ai_sec_blacjac.xml", preview.Model!.Loadout!.EntityPath, ignoreCase: true);

			// It comes with its own paint (which can still be changed)
			WaitFor(() => preview.HasVariants, "the paints", timeoutMs: 60000);
			Assert.Equal("libs/foundry/records/entities/spaceships/anvl_arrow_pu_ai_sec_blacjac.xml", preview.SelectedVariant!.Entity, ignoreCase: true);
			Assert.Same(preview.SelectedVariant, preview.Model!.Variant);

			// The ship's own loadout: its default paint
			preview.SelectedLoadout = preview.Loadouts.First(l => l.Choice?.RecordName == "anvl_arrow");
			Assert.Same(preview.Variants[0], preview.SelectedVariant);
			WaitFor(() => !preview.IsReloading && preview.Model!.Loadout?.EntityPath.EndsWith("/anvl_arrow.xml", StringComparison.OrdinalIgnoreCase) == true, "the Arrow's own loadout", timeoutMs: 120000);

			// None: the hull alone
			preview.SelectedLoadout = preview.Loadouts[0];
			Assert.False(preview.IncludeLoadout);
			WaitFor(() => !preview.IsReloading && preview.Model is { Attachments.Count: 0 }, "the hull alone", timeoutMs: 120000);
		}
		finally
		{
			viewModel.Preview.IncludeLoadout = false;
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// A ship with its loadout plays its moving parts: the landing gear retracts on every leg
	/// (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[AvaloniaFact]
	public void RetractsAShipsLandingGear()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var (window, viewModel) = this.Open(path);

		try
		{
			viewModel.Preview.IncludeLoadout = true;
			viewModel.AddressText = "Data/Objects/Spaceships/Ships/AEGS/Gladius/AEGS_Gladius.cga";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.HasAnimation, "the moving parts", timeoutMs: 120000);

			var preview = viewModel.Preview;
			Assert.False(preview.IsAnimationFile);
			var retract = preview.Clips.First(c => c.Label.StartsWith("Clip: landing gear retract"));
			Assert.Contains("4 parts", retract.Label);
			preview.SelectedClip = retract;

			// The end of the clip: the gear is up, so the vertices differ from the model as loaded
			var loaded = preview.Model!;
			preview.AnimationFrame = preview.AnimationEnd;
			WaitFor(() => !ReferenceEquals(preview.Model, loaded), "the gear to move", timeoutMs: 30000);
			Assert.Same(loaded.Materials, preview.Model!.Materials);
			Assert.NotEqual(loaded.Mesh.Positions, preview.Model.Mesh.Positions);

			// Halfway up, on its own
			var half = preview.AnimationEnd / 2;
			var before = preview.Model;
			preview.AnimationFrame = half;
			WaitFor(() => !ReferenceEquals(preview.Model, before), "the gear halfway", timeoutMs: 30000);
			var halfway = preview.Model!.Mesh.Positions;

			// Composed with the gear coming down after it: halfway through the first, the second
			// (not started yet) does not hold the gear where it starts
			preview.ShowComposer = true;
			Assert.True(preview.IsComposing);
			var deploy = preview.Clips.First(c => c.Label.StartsWith("Clip: landing gear") && c != retract && (c.Label.Contains("deploy") || c.Label.Contains("extend")));
			preview.Compose(deploy, retract.Seconds, 0);
			before = preview.Model;
			preview.AnimationFrame = 0;
			WaitFor(() => !ReferenceEquals(preview.Model, before), "the composition to pose", timeoutMs: 30000);
			before = preview.Model;
			preview.AnimationFrame = half;
			WaitFor(() => !ReferenceEquals(preview.Model, before), "the composition halfway", timeoutMs: 30000);
			Assert.Equal(halfway, preview.Model!.Mesh.Positions);
			Dispatcher.UIThread.RunJobs();
			Screenshot(window, "19-composer");

			// The composition exports as one animation, its length the timeline's, its sound beside it
			Assert.True(preview.CanExportComposition);
			var composed = Path.Combine(this._directory, "composition.glb");
			var exporting = viewModel.ExportModelAsync(preview.ModelFile!, ModelExportKind.Blender, composed, preview.CompositionForExport());
			WaitFor(() => exporting.IsCompleted, "the composition to export", timeoutMs: 300000);
			Assert.Contains("1 animation", viewModel.StatusText);
			var glb = File.ReadAllBytes(composed);
			var json = System.Text.Json.JsonDocument.Parse(glb.AsMemory(20, BitConverter.ToInt32(glb, 12))).RootElement;
			var exported = Assert.Single(json.GetProperty("animations").EnumerateArray());
			Assert.Equal("Composition", exported.GetProperty("name").GetString());
			var input = json.GetProperty("accessors")[exported.GetProperty("samplers")[0].GetProperty("input").GetInt32()];
			Assert.Equal(retract.Seconds + deploy.Seconds, input.GetProperty("max")[0].GetDouble(), 1);
			// Sound only where the timeline has cues (the bare clips here have none; the actions do)
			Assert.Equal(preview.CueMarkers.Count > 0, File.Exists(Path.Combine(this._directory, "composition - Composition.wav")));

			// Another paint reloads the ship: the composition, and the time, stay
			Assert.True(preview.Variants.Count > 1);
			{
				var placements = preview.Composition.Select(p => (p.Choice.Label, p.Start)).ToList();
				var clips = preview.Clips;
				preview.SelectedVariant = preview.Variants.First(v => v != preview.SelectedVariant);
				WaitFor(() => !ReferenceEquals(preview.Clips, clips) && preview.Clips.Count > 0, "the ship to reload with the new paint", timeoutMs: 120000);
				Assert.True(preview.IsComposing);
				Assert.Equal(placements, preview.Composition.Select(p => (p.Choice.Label, p.Start)));
				Assert.Equal(half, preview.AnimationFrame, 3);
			}

			// Closing the composer only hides it: the composition plays on, where it was
			var arranged = preview.Composition.ToList();
			preview.ShowComposer = false;
			Assert.True(preview.IsComposing);
			Assert.Equal(arranged, preview.Composition);
			Assert.Equal(half, preview.AnimationFrame, 3);

			// Choosing a clip then plays that clip; the composition is kept, and back on opening it
			preview.SelectedClip = deploy;
			Assert.False(preview.IsComposing);
			Assert.Equal(arranged, preview.Composition);
			preview.ShowComposer = true;
			Assert.True(preview.IsComposing);
			Assert.Equal(arranged, preview.Composition);

			// The paint reloaded the ship, making its clips anew
			retract = preview.Clips.Single(c => c.Action == retract.Action && c.Fragment == null);
			deploy = preview.Clips.Single(c => c.Action == deploy.Action && c.Fragment == null);

			// The clip menu offers the composition while it has clips; choosing it plays it again
			preview.ShowComposer = false;
			preview.MenuSelection = deploy;
			Assert.False(preview.IsComposing);
			var entry = Assert.IsType<PreviewViewModel.CompositionEntry>(preview.ClipMenu[0]);
			Assert.Equal("Composition (2 clips)", entry.Label);
			preview.MenuSelection = entry;
			Assert.True(preview.IsComposing);
			Assert.Same(preview.ClipMenu[0], preview.MenuSelection);
			Dispatcher.UIThread.RunJobs();
			var menu = window.GetVisualDescendants().OfType<ComboBox>().Single(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Animation");
			Assert.Equal("Composition (2 clips)", menu.SelectedItem?.ToString());
			Screenshot(window, "19b-composition-collapsed");

			// Add chains after the composition; Layer goes on a free lane at the playhead
			preview.ShowComposer = true;
			var end = preview.Composition.Max(p => p.End);
			preview.AddAfter(new[] { retract, deploy });
			Assert.Equal(4, preview.Composition.Count);
			Assert.Equal(end, preview.Composition[2].Start, 3);
			Assert.Equal(end + retract.Seconds, preview.Composition[3].Start, 3);
			Assert.All(preview.Composition.Skip(2), p => Assert.Equal(0, p.Lane));
			preview.AnimationFrame = 1;
			preview.LayerAtPlayhead(new[] { deploy });
			Assert.Equal(1, preview.Composition[4].Lane);
			Assert.Equal(2, preview.PaletteItems.Single(i => i.Choice == retract).Count);
			Dispatcher.UIThread.RunJobs();
			Screenshot(window, "19c-composer-expanded");

			// Undo goes back a step at a time; redo forward
			preview.UndoComposition();
			Assert.Equal(4, preview.Composition.Count);
			preview.UndoComposition();
			Assert.Equal(arranged.Select(p => (p.Choice, p.Start)), preview.Composition.Select(p => (p.Choice, p.Start)));
			preview.RedoComposition();
			Assert.Equal(4, preview.Composition.Count);

			// Cleared, then closed: back to the clip chosen
			preview.ClearCompositionCommand.Execute(null);
			Assert.Empty(preview.Composition);
			preview.ShowComposer = false;
			Assert.False(preview.IsComposing);
			Assert.IsType<PreviewViewModel.ClipChoice>(preview.ClipMenu[0]);
		}
		finally
		{
			viewModel.Preview.ShowComposer = false;
			viewModel.Preview.IsComposing = false;
			viewModel.Preview.IncludeLoadout = false;
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// An animation plays on a character using its skeleton (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[AvaloniaFact]
	public void PlaysAnAnimationOnACharacter()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var (window, viewModel) = this.Open(path);

		try
		{
			viewModel.AddressText = "Data/Animations/Characters/Human/female_v2/ai/wkr/ai_wkr_stand_ntrl_gladius_wingtip_left_mtool_inspect_01.caf";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.Preview.HasAnimation, "the animation", timeoutMs: 120000);

			var preview = viewModel.Preview;
			Assert.Equal(PreviewKind.Model, preview.Kind);
			Assert.True(preview.IsAnimating);
			Assert.NotNull(preview.Model!.Rig);

			// Scrubbing pauses and shows that frame: the vertices move, the rest is shared
			var first = preview.Model;
			preview.AnimationFrame = (preview.AnimationStart + preview.AnimationEnd) / 2;
			Assert.False(preview.IsAnimating);
			WaitFor(() => !ReferenceEquals(preview.Model, first), "the frame to be posed", timeoutMs: 20000);
			Assert.Same(first.Materials, preview.Model!.Materials);
			Assert.NotEqual(first.Mesh.Positions, preview.Model.Mesh.Positions);
			Assert.Contains("frame", preview.AnimationTime);
			Screenshot(window, "18-animation");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// Blending the game database into Data shows its records in Data's folders, badged
	/// (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[AvaloniaFact]
	public void BlendsTheGameDatabaseIntoData()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var (window, viewModel) = this.Open(path);

		try
		{
			viewModel.BlendDatabase = true;
			WaitFor(() => viewModel.Overlay != null && !viewModel.IsBusy, "the database to blend in", timeoutMs: 120000);

			viewModel.AddressText = "Data/Libs/Foundry/Records/entities/spaceships";
			viewModel.GoToAddressCommand.Execute(null);
			WaitFor(() => viewModel.CurrentFolder?.Name == "spaceships" && viewModel.Items.Count > 10, "the blended folder", timeoutMs: 60000);

			Assert.IsType<OverlayFolder>(viewModel.CurrentFolder);
			Assert.Contains(viewModel.Items, i => i.Name == "anvl_arrow.xml" && i.IsDatabase);
			Assert.Equal("Data.p4k/Data/Libs/Foundry/Records/entities/spaceships", viewModel.CurrentFolder!.FullPath);

			// Libs holds archive folders and database folders together
			var libs = viewModel.Overlay!.FindFolder("Data")!.FindFolder("Libs")!;
			Assert.Contains(libs.Folders, f => f.Name.Equals("Config", StringComparison.OrdinalIgnoreCase));
			Assert.Contains(libs.Folders, f => f.Name.Equals("Foundry", StringComparison.OrdinalIgnoreCase));
			Screenshot(window, "17-blended-database");

			// Off again: back to the archive's own folders
			viewModel.BlendDatabase = false;
			WaitFor(() => viewModel.Overlay == null && viewModel.CurrentFolder is not OverlayFolder, "the archive view");
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}

	/// <summary>
	/// Times the UI against a large archive given in UNP4K_LARGE_ARCHIVE (skipped otherwise)
	/// </summary>
	[AvaloniaFact]
	public void LargeArchiveStaysResponsive()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a large .p4k to run");

		var output = TestContext.Current.TestOutputHelper!;
		var stopwatch = Stopwatch.StartNew();
		var (window, viewModel) = this.Open(path);
		output.WriteLine($"open until listed: {stopwatch.ElapsedMilliseconds} ms ({viewModel.StatusText})");

		try
		{
			// Walk down the first folder at each level, as a user clicking through would
			var depth = 0;
			while (viewModel.Items.FirstOrDefault(i => i.IsFolder) is { } folder)
			{
				stopwatch.Restart();
				viewModel.OpenItemCommand.Execute(folder);
				WaitFor(() => viewModel.CurrentFolder == folder.Node && viewModel.Items.Count > 0 && viewModel.Items[0].Node.Parent == folder.Node, "a folder listing");
				output.WriteLine($"open {folder.Name}: {stopwatch.ElapsedMilliseconds} ms, {viewModel.Items.Count} items");
				depth++;
			}

			stopwatch.Restart();
			viewModel.SearchText = "lod3";
			WaitFor(() => viewModel.IsSearchMode, "search results", 60000);
			output.WriteLine($"search incl. 250 ms debounce: {stopwatch.ElapsedMilliseconds} ms, {viewModel.StatusText}");

			GC.Collect();
			GC.WaitForPendingFinalizers();
			using var process = Process.GetCurrentProcess();
			output.WriteLine($"managed heap {GC.GetTotalMemory(true) / 1048576} MB, working set {process.WorkingSet64 / 1048576} MB");
			Screenshot(window, "7-large-archive");

			Assert.True(depth > 0);
		}
		finally
		{
			window.Close();
			viewModel.Dispose();
		}
	}
}

public sealed class FileNestingTests
{
	[Theory]
	[InlineData("ship.cgfm", "ship.cgf")]
	[InlineData("ANVL_Arrow.cgam", "ANVL_Arrow.cga")]
	[InlineData("body.skinm", "body.skin")]
	[InlineData("head.chrm", "head.chr")]
	[InlineData("hull_diff.dds.1", "hull_diff.dds")]
	[InlineData("hull_diff.dds.10", "hull_diff.dds")]
	[InlineData("hull_ddna.dds.a", "hull_ddna.dds")]
	[InlineData("hull_ddna.dds.3a", "hull_ddna.dds")]
	[InlineData("ANVL_Arrow_lod1.cga", "ANVL_Arrow.cga")]
	[InlineData("body_LOD3.skin", "body.skin")]
	[InlineData("ship_lod2.cgfm", "ship_lod2.cgf")]
	[InlineData("hull_diff.dds", null)]
	[InlineData("ship.cgf", null)]
	[InlineData("notes.dds.txt", null)]
	public void FindsTheParentFile(String name, String? parent) => Assert.Equal(parent, FileNesting.ParentName(name));

	[Fact]
	public void SortsNumbersNaturally()
	{
		var names = new[] { "x.dds.10", "x.dds.2", "x_lod10.cgf", "x_lod2.cgf", "x.cgfm", "x_lod2.cgfm" }.ToList();
		names.Sort(FileNesting.NaturalCompare);
		Assert.Equal(new[] { "x.cgfm", "x.dds.2", "x.dds.10", "x_lod2.cgf", "x_lod2.cgfm", "x_lod10.cgf" }, names);
	}
}
