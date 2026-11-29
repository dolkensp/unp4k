using System.Globalization;
using System.Xml.Linq;
using unforge;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

public sealed class DataForgeWriterTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-dcb-").FullName;
	private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

	// The reader formats numbers in the current culture: read them the same everywhere
	public DataForgeWriterTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

	public void Dispose()
	{
		CultureInfo.CurrentCulture = this._culture;
		Directory.Delete(this._directory, recursive: true);
	}

	/// <summary>
	/// The committed fixture is what the writer makes (UNP4K_UPDATE_FIXTURES=1 writes it afresh)
	/// </summary>
	[Fact]
	public void TheFixtureIsCurrent()
	{
		var built = DcbFixture.Build();
		if (Environment.GetEnvironmentVariable("UNP4K_UPDATE_FIXTURES") == "1") File.WriteAllBytes(DcbFixture.SourcePath(), built);

		Assert.Equal(built, File.ReadAllBytes(DcbFixture.FixturePath));
	}

	private XElement Record(String path, String? database = null)
	{
		var root = DataForgeFolder.OpenFile(database ?? DcbFixture.FixturePath);
		try
		{
			var file = (DataForgeRecordFile)root.ResolveAsync(path).Result!;
			return XElement.Parse(System.Text.Encoding.UTF8.GetString(file.ReadAllBytes()));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void ReadsTheRecordsIdentity()
	{
		var record = this.Record(DcbFixture.EverythingPath);

		Assert.Equal("Everything", record.Name.LocalName);
		Assert.Equal("Everything", (String?)record.Attribute("__type"));
		Assert.Equal(DcbFixture.EverythingId.ToString(), (String?)record.Attribute("__ref"));
		Assert.Equal(DcbFixture.EverythingPath, (String?)record.Attribute("__path"));
		Assert.Equal("Engineering", (String?)record.Attribute("__team"));
	}

	[Theory]
	[InlineData("BaseFlag", "1")]
	[InlineData("Bool", "1")]
	[InlineData("Int8", "-8")]
	[InlineData("Int16", "-1600")]
	[InlineData("Int32", "-320000")]
	[InlineData("Int64", "-6400000000")]
	[InlineData("UInt8", "200")]
	[InlineData("UInt16", "60000")]
	[InlineData("UInt32", "4000000000")]
	[InlineData("UInt64", "18000000000000000000")]
	[InlineData("Single", "1.5")]
	[InlineData("Double", "2.25")]
	[InlineData("Guid", "01234567-89ab-cdef-0123-456789abcdef")]
	[InlineData("String", "hello")]
	[InlineData("Locale", "@item_name")]
	[InlineData("Size", "Large")]
	[InlineData("Reference", "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")]
	public void ReadsEachValue(String property, String expected) => Assert.Equal(expected, (String?)this.Record(DcbFixture.EverythingPath).Attribute(property));

	[Theory]
	[InlineData("Bools", "Bool", "1", "0")]
	[InlineData("Int8s", "Int8", "-1", "1")]
	[InlineData("Int16s", "Int16", "-2", "2")]
	[InlineData("Int32s", "Int32", "-3", "3")]
	[InlineData("Int64s", "Int64", "-4", "4")]
	[InlineData("UInt8s", "UInt8", "5", "250")]
	[InlineData("UInt16s", "UInt16", "6", "65000")]
	[InlineData("UInt32s", "UInt32", "7", "4000000001")]
	[InlineData("UInt64s", "UInt64", "8", "18000000000000000001")]
	[InlineData("Singles", "Single", "0.25", "-2.5")]
	[InlineData("Doubles", "Double", "0.125", "-4.5")]
	[InlineData("Guids", "Guid", "01234567-89ab-cdef-0123-456789abcdef", "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")]
	[InlineData("Strings", "String", "alpha", "beta")]
	[InlineData("Locales", "LocID", "@first", "@second")]
	[InlineData("Sizes", "Enum", "Small", "Medium")]
	public void ReadsEachArray(String property, String element, params String[] expected)
	{
		var array = this.Record(DcbFixture.EverythingPath).Element(property);
		Assert.NotNull(array);
		Assert.All(array!.Elements(), e => Assert.Equal(element, e.Name.LocalName));
		Assert.Equal(expected, array.Elements().Select(e => (String?)e.Attribute("value")));
	}

	[Fact]
	public void ReadsReferencesAndPointers()
	{
		var record = this.Record(DcbFixture.EverythingPath);

		// An array of references names its records (references are followed one level only)
		Assert.Equal(DcbFixture.TargetId.ToString(), (String?)record.Element("References")!.Element("Reference")!.Attribute("value"));

		// A strong pointer owns its target: written in place
		Assert.Equal("owned", (String?)record.Element("Owned")!.Element("Part")!.Attribute("Label"));
		Assert.Equal(new[] { "owns-a", "owns-b" }, record.Element("Owns")!.Elements("Part").Select(e => (String?)e.Attribute("Label")));

		// A weak pointer links to its target (in an array, written once in place)
		Assert.Equal("Part[0004]", (String?)record.Element("Linked")!.Attribute("value"));
		Assert.Equal("link", (String?)record.Element("Links")!.Element("Part")!.Attribute("Label"));

		// Inline classes, single and as an array
		Assert.Equal("inline", (String?)record.Element("Inline")!.Attribute("Label"));
		Assert.Equal(new[] { "first", "second" }, record.Element("Parts")!.Elements("Part").Select(e => (String?)e.Attribute("Label")));

		// Empty strings and null pointers are left out
		Assert.Null(record.Attribute("Unset"));
		Assert.Null(record.Element("Nowhere"));
	}

	/// <summary>
	/// A weak pointer: its target's struct and place, and its name where it has one (here StateName);
	/// a target with no name field has none
	/// </summary>
	[Fact]
	public void NamesWeakPointerTargets()
	{
		var record = this.Record(DcbFixture.EverythingPath);

		var state = record.Element("DefaultState")!;
		Assert.Equal("State[0001]", (String?)state.Attribute("value"));
		Assert.Equal("Open", (String?)state.Attribute("friendlyValue"));

		Assert.Null(record.Element("Linked")!.Attribute("friendlyValue"));
	}

	/// <summary>
	/// With paths on, a weak pointer names its target by the place that owns it
	/// </summary>
	[Fact]
	public void NamesWeakPointerTargetsByTheirOwnersPath()
	{
		var paths = DataForge.WeakPointerPaths;
		DataForge.WeakPointerPaths = true;
		try
		{
			var record = this.Record(DcbFixture.EverythingPath);
			var state = record.Element("DefaultState")!;
			Assert.Equal("Everything.States[1]", (String?)state.Attribute("value"));
			Assert.Equal("Open", (String?)state.Attribute("friendlyValue"));

			// Nothing owns this one: its struct and place
			Assert.Equal("Part[0004]", (String?)record.Element("Linked")!.Attribute("value"));
		}
		finally
		{
			DataForge.WeakPointerPaths = paths;
		}
	}

	/// <summary>
	/// A pointer's instance index is 32 bits: a pool can hold more than 65,536 instances (the game's
	/// largest hold hundreds of thousands), and text is UTF-8
	/// </summary>
	[Fact]
	public void PointsPastTheFirst65536InstancesAndReadsUtf8()
	{
		var dcb = new DataForgeWriter();
		var tick = dcb.AddStruct("Tick").Property("Label", EDataType.varString);
		var holder = dcb.AddStruct("Holder").Property("Text", EDataType.varString)
			.Pointer("Owned", tick).Pointer("Owns", tick, array: true).Pointer("Linked", tick, strong: false);

		const Int32 count = 70_000;
		var ticks = new DataForgeInstance[count];
		for (var i = 0; i < count; i++) ticks[i] = dcb.NewInstance(tick).Set("Label", i % 1000 == 0 || i >= count - 3 ? $"tick {i}" : "");

		var root = dcb.NewInstance(holder).Set("Text", "Überraschung · naïve · ✓")
			.Set("Owned", ticks[count - 1]).Set("Owns", new[] { ticks[count - 2], ticks[3000] }).Set("Linked", ticks[count - 3]);
		const String path = "libs/foundry/records/test/big.xml";
		dcb.AddRecord("Big", path, root, new Guid("00000000-0000-0000-0000-0000000000b1"));

		var file = Path.Combine(this._directory, "big.dcb");
		File.WriteAllBytes(file, dcb.ToArray());

		var record = this.Record(path, file);
		Assert.Equal("Überraschung · naïve · ✓", (String?)record.Attribute("Text"));
		Assert.Equal($"tick {count - 1}", (String?)record.Element("Owned")!.Element("Tick")!.Attribute("Label"));
		Assert.Equal(new[] { $"tick {count - 2}", "tick 3000" }, record.Element("Owns")!.Elements("Tick").Select(e => (String?)e.Attribute("Label")));
		Assert.Equal($"Tick[{count - 3:X4}]", (String?)record.Element("Linked")!.Attribute("value"));
	}

	/// <summary>
	/// A strong pointer to a subtype of what it declares says both
	/// </summary>
	[Fact]
	public void MarksPointersToSubtypes()
	{
		var light = this.Record(DcbFixture.EverythingPath).Element("Component")!.Element("LightComponent")!;
		Assert.Equal("3", (String?)light.Attribute("Brightness"));
		Assert.Equal("Component", (String?)light.Attribute("__type"));
		Assert.Equal("LightComponent", (String?)light.Attribute("__polymorphicType"));

		// The same type as declared: no marks
		Assert.Null(this.Record(DcbFixture.EverythingPath).Element("Owned")!.Element("Part")!.Attribute("__type"));
	}

	[Fact]
	public void ReadsSharedPathsAndEmptyRecords()
	{
		var shared = this.Record(DcbFixture.SharedPath);
		Assert.Equal(DataForge.SharedPathRootName, shared.Name.LocalName);
		Assert.Equal(new[] { "one", "two" }, shared.Elements().Select(e => (String?)e.Attribute("Label")));

		// A record with no properties is still there, by its identity
		var empty = this.Record(DcbFixture.EmptyPath);
		Assert.Equal("Empty", empty.Name.LocalName);
		Assert.Equal("Nothing", (String?)empty.Attribute("__type"));
	}

	[Fact]
	public void BrowsesTheFixture()
	{
		var root = DataForgeFolder.OpenFile(DcbFixture.FixturePath);
		try
		{
			var folder = (VfsFolder)root.ResolveAsync(DcbFixture.Root).Result!;
			Assert.Equal(new[] { "empty.xml", "everything.xml", "shared.xml", "target.xml" }, folder.Files.Select(f => f.Name).OrderBy(n => n));
			Assert.Equal(2, ((DataForgeRecordFile)root.ResolveAsync(DcbFixture.SharedPath).Result!).RecordCount);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	/// <summary>
	/// Compressed inside a .p4k (as Data/Game2.dcb is), the database opens in place and reads the same
	/// </summary>
	[Fact]
	public void OpensCompressedInsideAnArchive()
	{
		var path = Path.Combine(this._directory, "Data.p4k");
		new P4kBuilder().Add("Data/Game2.dcb", File.ReadAllBytes(DcbFixture.FixturePath), P4kArchive.MethodZstd).Write(path);

		var loose = DataForgeFolder.OpenFile(DcbFixture.FixturePath);
		var root = P4kFolder.OpenFile(path);
		try
		{
			var inside = (VfsFile)root.ResolveAsync("Data/Game2.dcb/" + DcbFixture.EverythingPath).Result!;
			var expected = (VfsFile)loose.ResolveAsync(DcbFixture.EverythingPath).Result!;
			Assert.Equal(expected.ReadAllBytes(), inside.ReadAllBytes());
		}
		finally
		{
			VfsOpen.Close(root);
			VfsOpen.Close(loose);
		}
	}
}
