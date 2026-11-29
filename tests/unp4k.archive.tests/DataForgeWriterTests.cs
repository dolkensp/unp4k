using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using unforge;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

/// <summary>
/// A small game database holding every kind of value DataForge has (each data type, single and as
/// arrays, inheritance, inline classes, references, strong and weak pointers, shared paths, empty
/// records), written by <see cref="DataForgeWriter"/> and read back as the explorer reads Game2.dcb
/// </summary>
public static class DcbFixture
{
	public const String Root = "libs/foundry/records/test";
	public const String EverythingPath = Root + "/everything.xml";
	public const String TargetPath = Root + "/target.xml";
	public const String SharedPath = Root + "/shared.xml";
	public const String EmptyPath = Root + "/empty.xml";

	public static readonly Guid EverythingId = new("11111111-2222-3333-4444-555555555555");
	public static readonly Guid TargetId = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
	public static readonly Guid GuidValue = new("01234567-89ab-cdef-0123-456789abcdef");

	/// <summary>
	/// The database, built the same every time (fixed ids)
	/// </summary>
	public static Byte[] Build()
	{
		var dcb = new DataForgeWriter();
		var size = dcb.AddEnum("Size", "Small", "Medium", "Large");

		var part = dcb.AddStruct("Part").Property("Label", EDataType.varString);
		var empty = dcb.AddStruct("Nothing");
		var baseType = dcb.AddStruct("Base").Property("BaseFlag", EDataType.varBoolean);

		// Every type, once as a value and once as an array
		var everything = dcb.AddStruct("Everything", baseType)
			.Property("Bool", EDataType.varBoolean).Property("Bools", EDataType.varBoolean, array: true)
			.Property("Int8", EDataType.varInt8).Property("Int8s", EDataType.varInt8, array: true)
			.Property("Int16", EDataType.varInt16).Property("Int16s", EDataType.varInt16, array: true)
			.Property("Int32", EDataType.varInt32).Property("Int32s", EDataType.varInt32, array: true)
			.Property("Int64", EDataType.varInt64).Property("Int64s", EDataType.varInt64, array: true)
			.Property("UInt8", EDataType.varUInt8).Property("UInt8s", EDataType.varUInt8, array: true)
			.Property("UInt16", EDataType.varUInt16).Property("UInt16s", EDataType.varUInt16, array: true)
			.Property("UInt32", EDataType.varUInt32).Property("UInt32s", EDataType.varUInt32, array: true)
			.Property("UInt64", EDataType.varUInt64).Property("UInt64s", EDataType.varUInt64, array: true)
			.Property("Single", EDataType.varSingle).Property("Singles", EDataType.varSingle, array: true)
			.Property("Double", EDataType.varDouble).Property("Doubles", EDataType.varDouble, array: true)
			.Property("Guid", EDataType.varGuid).Property("Guids", EDataType.varGuid, array: true)
			.Property("String", EDataType.varString).Property("Strings", EDataType.varString, array: true)
			.Property("Locale", EDataType.varLocale).Property("Locales", EDataType.varLocale, array: true)
			.Property("Size", size).Property("Sizes", size, array: true)
			.Property("Reference", EDataType.varReference).Property("References", EDataType.varReference, array: true)
			.Pointer("Owned", part).Pointer("Owns", part, array: true)
			.Pointer("Linked", part, strong: false).Pointer("Links", part, strong: false, array: true)
			.Property("Inline", part).Property("Parts", part, array: true)
			.Property("Unset", EDataType.varString).Pointer("Nowhere", part);

		var target = dcb.AddRecord("Target", TargetPath, dcb.NewInstance(part).Set("Label", "target"), TargetId, "Design");

		var root = dcb.NewInstance(everything)
			.Set("BaseFlag", true)
			.Set("Bool", true).Set("Bools", new[] { true, false })
			.Set("Int8", (SByte)(-8)).Set("Int8s", new SByte[] { -1, 1 })
			.Set("Int16", (Int16)(-1600)).Set("Int16s", new Int16[] { -2, 2 })
			.Set("Int32", -320000).Set("Int32s", new[] { -3, 3 })
			.Set("Int64", -6400000000L).Set("Int64s", new[] { -4L, 4L })
			.Set("UInt8", (Byte)200).Set("UInt8s", new Byte[] { 5, 250 })
			.Set("UInt16", (UInt16)60000).Set("UInt16s", new UInt16[] { 6, 65000 })
			.Set("UInt32", 4000000000u).Set("UInt32s", new[] { 7u, 4000000001u })
			.Set("UInt64", 18000000000000000000ul).Set("UInt64s", new[] { 8ul, 18000000000000000001ul })
			.Set("Single", 1.5f).Set("Singles", new[] { 0.25f, -2.5f })
			.Set("Double", 2.25).Set("Doubles", new[] { 0.125, -4.5 })
			.Set("Guid", GuidValue).Set("Guids", new[] { GuidValue, TargetId })
			.Set("String", "hello").Set("Strings", new[] { "alpha", "beta" })
			.Set("Locale", "@item_name").Set("Locales", new[] { "@first", "@second" })
			.Set("Size", "Large").Set("Sizes", new[] { "Small", "Medium" })
			.Set("Reference", target).Set("References", new[] { target })
			.Set("Owned", dcb.NewInstance(part).Set("Label", "owned"))
			.Set("Owns", new[] { dcb.NewInstance(part).Set("Label", "owns-a"), dcb.NewInstance(part).Set("Label", "owns-b") })
			.Set("Linked", dcb.NewInstance(part).Set("Label", "linked"))
			.Set("Links", new[] { dcb.NewInstance(part).Set("Label", "link") })
			.Set("Inline", new DataForgeInstance(part).Set("Label", "inline"))
			.Set("Parts", new[] { new DataForgeInstance(part).Set("Label", "first"), new DataForgeInstance(part).Set("Label", "second") });

		dcb.AddRecord("Everything", EverythingPath, root, EverythingId, "Engineering");

		// Two records at one path, and a record with nothing in it
		dcb.AddRecord("SharedOne", SharedPath, dcb.NewInstance(part).Set("Label", "one"), new Guid("00000000-0000-0000-0000-000000000001"));
		dcb.AddRecord("SharedTwo", SharedPath, dcb.NewInstance(part).Set("Label", "two"), new Guid("00000000-0000-0000-0000-000000000002"));
		dcb.AddRecord("Empty", EmptyPath, dcb.NewInstance(empty), new Guid("00000000-0000-0000-0000-000000000003"));

		return dcb.ToArray();
	}

	/// <summary>
	/// The committed copy (tests/unp4k.archive.tests/Fixtures/types.dcb), as the tests run it
	/// </summary>
	public static String FixturePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "types.dcb");

	public static String SourcePath([CallerFilePath] String path = "") => Path.Combine(Path.GetDirectoryName(path)!, "Fixtures", "types.dcb");
}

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

	private XElement Record(String path)
	{
		var root = DataForgeFolder.OpenFile(DcbFixture.FixturePath);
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

		// A weak pointer links to its target by struct and place (in an array, written once in place)
		Assert.Equal("Part[0004]", (String?)record.Element("Linked")!.Attribute("value"));
		Assert.Equal("link", (String?)record.Element("Links")!.Element("Part")!.Attribute("Label"));

		// Inline classes, single and as an array
		Assert.Equal("inline", (String?)record.Element("Inline")!.Attribute("Label"));
		Assert.Equal(new[] { "first", "second" }, record.Element("Parts")!.Elements("Part").Select(e => (String?)e.Attribute("Label")));

		// Empty strings and null pointers are left out
		Assert.Null(record.Attribute("Unset"));
		Assert.Null(record.Element("Nowhere"));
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
